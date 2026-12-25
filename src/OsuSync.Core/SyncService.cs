namespace OsuSync.Core;

/// <summary>
/// Background loop: polls a few file timestamps and the game processes every few seconds.
/// Syncs once things have been quiet for <see cref="Debounce"/>, when a game closes (flushing writes that waited for it), or on request.
/// Polling instead of FileSystemWatcher: change events are unreliable over ntfs-3g/FUSE, and this is only 6 stat calls.
/// </summary>
public sealed class SyncService : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(3), Debounce = TimeSpan.FromSeconds(10);
    /// <summary>Beatmap sets added in one pass from which the user is asked to keep the games closed until it ends.</summary>
    public const int LargeSync = 100;

    public event Action<SyncReport>? Synced;
    public event Action<string>? StatusChanged;
    /// <summary>True while syncing is stopped by an error; set before StatusChanged fires.</summary>
    public bool Stopped { get; private set; }
    /// <summary>Sets added so far in the running pass, for a progress bar; null when not adding sets.</summary>
    public (string What, int Done, int Total)? Progress { get; private set; }
    /// <summary>Fraction of the first-sync count done, while counting.</summary>
    public double? Counting { get; private set; }
    /// <summary>The last status reported, for a window opened after it was sent.</summary>
    public string? Status { get; private set; }

    void report(string s)
    {
        Status = s;
        StatusChanged?.Invoke(s);
    }

    public (bool Lazer, bool Stable) Games { get; private set; }
    public bool Busy => busy == 1;
    int busy;

    readonly Func<AppConfig> config;
    readonly Timer timer;
    string lastSeen = "", lastSynced = "";
    DateTime lastChange;
    bool requested = true; // sync once at startup

    public SyncService(Func<AppConfig> config)
    {
        this.config = config;
        timer = new Timer(_ => tick(), null, TimeSpan.Zero, Interval);
    }

    /// <summary>The user paused: no pass runs until <see cref="Resume"/>. Not kept over a restart.</summary>
    public bool Paused { get; private set; }
    /// <summary>A pass is running (not just a count or other exclusive work).</summary>
    public bool Syncing => pass != null;
    CancellationTokenSource? pass;

    static string pausedText => L.T("已暫停同步。按「繼續」會接著同步剩下的；重新啟動 osu-sync 也會自動繼續", "已暂停同步。按“继续”会接着同步剩下的；重新启动 osu-sync 也会自动继续", "Sync is paused. Press Resume to sync the rest; restarting osu-sync also resumes it");

    /// <summary>Stops the running pass after the item at hand.</summary>
    public void Pause()
    {
        if (pass is not { } running) return;
        Paused = true;
        running.Cancel();
        report(L.T("正在暫停：先完成手上這一項", "正在暂停：先完成手上这一项", "Pausing: finishing the current item"));
    }

    /// <summary>Syncs now, also when paused.</summary>
    public void Resume()
    {
        Paused = false;
        RequestSync();
    }

    public void RequestSync()
    {
        requested = true;
        timer.Change(TimeSpan.Zero, Interval); // now, not at the next interval: someone is watching
    }

    /// <summary>Runs work that writes sync state or game files (dedupe, restore) while no sync runs. False if a sync is in progress.</summary>
    public bool TryRunExclusive(Action action)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) == 1) return false;
        try { action(); }
        finally { busy = 0; }
        RequestSync();
        return true;
    }

    void tick()
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) == 1) return; // a sync can outlast the interval
        try { check(); }
        finally { busy = 0; }
    }

    void check()
    {
        var cfg = config();
        // Before the folders are set too: the window shows which games run, and starting one fills its folder in.
        var games = GameDetector.Detect(cfg.StableDir);
        bool gameClosed = (Games.Lazer && !games.Lazer) || (Games.Stable && !games.Stable);
        Games = games;
        if (!cfg.Ready)
        {
            // Only a confirmed setup that lost its folders is a stop worth a notification (e.g. a drive not mounted yet).
            if (cfg.Confirmed) stop(L.T("找不到 osu!lazer 或 osu!stable 的資料夾，已暫停同步。資料夾在外接硬碟上的話，接上後會自動繼續；否則請到「設定」重新指定。", "找不到 osu!lazer 或 osu!stable 的文件夹，已暂停同步。文件夹在外置硬盘上的话，接上后会自动继续；否则请到“设置”重新指定。", "Can't find the osu!lazer or osu!stable folder, sync is paused. If it's on an external drive, sync resumes once it's plugged in; otherwise pick the folders again in Settings."));
            else report(cfg.IsValid ? L.T("請先在「設定」確認 osu!lazer 和 osu!stable 的資料夾", "请先在“设置”确认 osu!lazer 和 osu!stable 的文件夹", "Please confirm the osu!lazer and osu!stable folders in Settings first") : L.T("找不到 osu!lazer 或 osu!stable 的資料，請在「設定」重新指定資料夾", "找不到 osu!lazer 或 osu!stable 的数据，请在“设置”重新指定文件夹", "Can't find osu!lazer or osu!stable data, please pick the folders again in Settings"));
            return;
        }

        var p = cfg.Paths;

        string sig = signature(p);
        if (sig != lastSeen)
        {
            lastSeen = sig;
            lastChange = DateTime.UtcNow;
        }

        if (awaitingFirstSync(p, sig, cfg.Sync)) return;
        if (Reviewing is { } items && FirstSync?.PairId != p.PairId) review(p, sig, items);

        if (Paused)
        {
            if (!Stopped && Status != pausedText) report(pausedText);
            return;
        }

        bool settled = sig != lastSynced && DateTime.UtcNow - lastChange >= Debounce;
        if (!(requested || gameClosed || settled)) return;

        requested = false;
        var running = pass = new CancellationTokenSource();
        report(L.T("同步中…", "同步中…", "Syncing…"));
        bool firstRun = !File.Exists(p.StatePath), warned = false;
        DateTime shown = default;
        void progress(string what, int done, int total)
        {
            if (running.IsCancellationRequested) return; // keep saying it is pausing
            bool large = total >= LargeSync;
            if (large && !warned)
            {
                warned = true;
                // The first sync's confirmation already said this.
                if (!firstRun) Notifier.Show(L.T($"正在同步大量圖譜（{total:N0} 個）。完成前請先不要開啟 osu!lazer 和 osu!stable，以確保資料完整。", $"正在同步大量谱面（{total:N0} 个）。完成前请先不要打开 osu!lazer 和 osu!stable，以确保数据完整。", $"Syncing a lot of maps ({total:N0}). Please don't open osu!lazer or osu!stable until it's done, so no data is lost."));
            }
            if (DateTime.UtcNow - shown < TimeSpan.FromSeconds(1) && done + 1 < total) return; // the tray tooltip goes over D-Bus
            shown = DateTime.UtcNow;
            Progress = (what, done + 1, total);
            report(L.T($"同步中：{what} {done + 1:N0} / {total:N0}", $"同步中：{what} {done + 1:N0} / {total:N0}", $"Syncing: {what} {done + 1:N0} / {total:N0}") + (large ? L.T("（完成前請先不要開啟 osu）", "（完成前请先不要打开 osu）", " (please don't open osu until it's done)") : ""));
        }
        try
        {
            Dictionary<string, bool> choices;
            lock (skinChoices) choices = new(skinChoices);
            var rep = new SyncEngine(p).Run(games.Lazer, games.Stable, progress, choices, cfg.Sync, running.Token);
            pass = null; // before the status below: the window reads it to pick its button
            lock (skinChoices)
            {
                foreach (string k in choices.Keys) skinChoices.Remove(k); // saved in the state now
                SkinConflicts = rep.SkinConflicts.Where(c => !skinChoices.ContainsKey(c.Folder)).ToList();
            }
            Progress = null;
            if (warned && !rep.Interrupted && !rep.Paused) Notifier.Show(L.T("大量同步已完成，現在可以開啟 osu 了。", "大量同步已完成，现在可以打开 osu 了。", "The big sync is done, you can open osu now.")); // an interrupted pass has its own notice
            // Our own writes shouldn't trigger another pass, but an interrupted one must get one even if the game closed before we saw it open.
            lastSynced = rep.Interrupted || rep.Paused ? "" : signature(p);
            lastSeen = lastSynced;
            // One notification (and one activity line) per new situation, not one per pass while it lasts.
            string notice = string.Join("\n", rep.Notices);
            if (notice.Length > 0 && notice == lastNotice) rep.Events.RemoveAll(rep.Notices.Contains);
            else if (notice.Length > 0) Notifier.Show(notice);
            lastNotice = notice;
            ActivityLog.Append(p.DataDir, rep.Events, rep.Log);
            Synced?.Invoke(rep);
            lastError = "";
            Stopped = false;
            report(Paused ? pausedText : status(rep));
        }
        catch (Exception e)
        {
            pass = null;
            failed(e, sig);
        }
        finally
        {
            // A pass loads a lot (realm, beatmaps); give it back while idling in the tray.
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
        }
    }

    string lastNotice = "", lastError = "";

    readonly Dictionary<string, bool> skinChoices = new();

    /// <summary>Skins that differed when first paired, from the last pass, without the ones the user has picked since.</summary>
    public IReadOnlyList<SkinConflict> SkinConflicts { get; private set; } = [];

    /// <summary>The user's picks (true: keep stable's version); applied by the next pass.</summary>
    public void ChooseSkins(IReadOnlyDictionary<string, bool> picks)
    {
        lock (skinChoices) foreach (var (k, v) in picks) skinChoices[k] = v;
        SkinConflicts = SkinConflicts.Where(c => !picks.ContainsKey(c.Folder)).ToList();
        RequestSync();
    }

    void failed(Exception e, string sig)
    {
        Progress = null;
        lastSynced = sig; // don't retry until something changes
        if (e is SchemaMismatchException)
        {
            stop(e.Message);
            return;
        }
        stop(L.T($"同步失敗，已暫停：{e.Message}（詳細內容在 error.log，遊戲資料下次有變動時會自動重試）", $"同步失败，已暂停：{e.Message}（详细内容在 error.log，游戏数据下次有变动时会自动重试）", $"Sync failed and is paused: {e.Message} (details in error.log; it retries the next time game data changes)"));
        File.AppendAllText(Path.Combine(AppConfig.DataDir, "error.log"), $"{DateTime.Now:s} {e}\n");
    }

    /// <summary>Beatmap sets the first sync of a folder pair would add each way; that pass waits for <see cref="ConfirmFirstSync"/>.</summary>
    public FirstSyncPreview? FirstSync { get; private set; }
    public event Action? FirstSyncChanged;
    string? confirmedPair, countedAt;

    bool awaitingFirstSync(SyncPaths p, string sig, SyncItems items)
    {
        if (confirmedPair == p.PairId || File.Exists(p.StatePath)) return false;
        if (FirstSync?.PairId == p.PairId || countedAt == p.PairId + sig) return true; // counted, or the count failed and nothing changed since
        countedAt = p.PairId + sig;
        report(L.T("正在計算第一次同步的數量…", "正在计算第一次同步的数量…", "Counting the first sync…"));
        try
        {
            Counting = 0;
            var f = new SyncEngine(p).Preview(x => Counting = x) with { Items = items };
            if (f.For(items).Nothing)
            {
                confirmedPair = p.PairId; // nothing to confirm: just sync
                return false;
            }
            FirstSync = f;
            lastError = "";
            Stopped = false;
            report(L.T("等待你確認第一次同步", "等待你确认第一次同步", "Waiting for you to confirm the first sync"));
            FirstSyncChanged?.Invoke();
        }
        catch (Exception e) { failed(e, sig); }
        finally { Counting = null; }
        return true;
    }

    /// <summary>Counts again on the next check, e.g. after the user freed disk space.</summary>
    public void RecountFirstSync()
    {
        FirstSync = null;
        countedAt = null;
        FirstSyncChanged?.Invoke();
    }

    /// <summary>Categories being turned back on: counted into <see cref="FirstSync"/> (as a review) while passes go on with the current ones.</summary>
    public SyncItems? Reviewing { get; private set; }

    public void Review(SyncItems? items)
    {
        Reviewing = items;
        FirstSync = null;
        FirstSyncChanged?.Invoke();
        if (items != null) RequestSync();
    }

    void review(SyncPaths p, string sig, SyncItems items)
    {
        report(L.T("正在計算要同步的數量…", "正在计算要同步的数量…", "Counting what to sync…"));
        try
        {
            Counting = 0;
            FirstSync = new SyncEngine(p).Preview(x => Counting = x) with { Items = items, Review = true };
            FirstSyncChanged?.Invoke();
        }
        catch (Exception e)
        {
            Reviewing = null;
            failed(e, sig);
        }
        finally { Counting = null; }
    }

    /// <summary>The user set <see cref="AppConfig.Sync"/> to their choice first.</summary>
    public void ConfirmFirstSync()
    {
        confirmedPair = FirstSync?.PairId;
        Paused = false; // pressing start is asking for a sync
        Reviewing = null;
        FirstSync = null;
        FirstSyncChanged?.Invoke();
        RequestSync();
    }

    /// <summary>Shows a stop in the status, and notifies (and logs) only when it is a different one from the last.</summary>
    void stop(string msg)
    {
        Stopped = true;
        if (msg != lastError)
        {
            Notifier.Show(msg);
            ActivityLog.Append(AppConfig.DataDir, [$"⚠ {msg}"], []);
        }
        lastError = msg;
        report($"⚠ {msg}");
    }

    static string status(SyncReport rep)
    {
        var waiting = new[] { (rep.PendingForLazer, L.T("圖譜 {0} 個", "谱面 {0} 个", "{0} maps")), (rep.ScoresWaiting, L.T("分數 {0} 筆", "分数 {0} 条", "{0} scores")), (rep.CollectionsWaiting, L.T("收藏夾 {0} 個", "收藏夹 {0} 个", "{0} collections")), (rep.SkinsWaiting, L.T("skin {0} 個", "skin {0} 个", "{0} skins")) }
            .Where(w => w.Item1 > 0).Select(w => string.Format(w.Item2, w.Item1)).ToList();
        int undecided = rep.SkinConflicts.Count;
        if (waiting.Count == 0)
            return undecided > 0 ? L.T($"⏳ {undecided} 個 skin 等你決定（{DateTime.Now:HH:mm}）：其他的圖譜、分數、收藏夾和 skin 都已同步", $"⏳ {undecided} 个 skin 等你决定（{DateTime.Now:HH:mm}）：其他的谱面、分数、收藏夹和 skin 都已同步", $"⏳ {undecided} skins wait for your choice ({DateTime.Now:HH:mm}): all other maps, scores, collections and skins are synced") : L.T($"✔ lazer 與 stable 已同步（{DateTime.Now:HH:mm}）", $"✔ lazer 与 stable 已同步（{DateTime.Now:HH:mm}）", $"✔ lazer and stable are in sync ({DateTime.Now:HH:mm})");
        if (undecided > 0) waiting.Add(L.T($"另有 {undecided} 個 skin 等你決定", $"另有 {undecided} 个 skin 等你决定", $"{undecided} skins also wait for your choice"));
        string who = rep.WaitsForLazer && rep.WaitsForStable ? L.T("lazer 和 stable", "lazer 和 stable", "lazer and stable") : rep.WaitsForLazer ? "lazer" : "stable";
        // The status page shows the part before "：" as the headline and the counts under it.
        return L.T($"⏳ 等 {who} 關閉後同步（{DateTime.Now:HH:mm}）：{string.Join(" · ", waiting)}", $"⏳ 等 {who} 关闭后同步（{DateTime.Now:HH:mm}）：{string.Join(" · ", waiting)}", $"⏳ Waiting for {who} to close ({DateTime.Now:HH:mm}): {string.Join(" · ", waiting)}");
    }

    // shortcut: a skin folder's time changes when files are added, removed or saved via a temp file, not on an in-place overwrite;
    // those are picked up by the next pass for any other reason (e.g. a game closing). Stat every skin file if that proves too slow.
    static string signature(SyncPaths p) => string.Join('|',
        new[] { p.Realm, p.OsuDb, p.ScoresDb, p.CollectionDb, p.Songs, p.ReplayDir, p.Skins }
            .Concat(Directory.Exists(p.Skins) ? Directory.EnumerateDirectories(p.Skins) : [])
            .Select(f => (Directory.Exists(f) ? Directory.GetLastWriteTimeUtc(f) : File.GetLastWriteTimeUtc(f)).Ticks));

    public void Dispose() => timer.Dispose();
}
