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
            if (cfg.Confirmed) stop("找不到 osu!lazer 或 osu!stable 的資料夾，已暫停同步。資料夾在外接硬碟上的話，接上後會自動繼續；否則請到「設定」重新指定。");
            else report(cfg.IsValid ? "請先在「設定」確認 osu!lazer 和 osu!stable 的資料夾" : "找不到 osu!lazer 或 osu!stable 的資料，請在「設定」重新指定資料夾");
            return;
        }

        var p = cfg.Paths;

        string sig = signature(p);
        if (sig != lastSeen)
        {
            lastSeen = sig;
            lastChange = DateTime.UtcNow;
        }

        if (awaitingFirstSync(p, sig)) return;

        bool settled = sig != lastSynced && DateTime.UtcNow - lastChange >= Debounce;
        if (!(requested || gameClosed || settled)) return;

        requested = false;
        report("同步中…");
        bool firstRun = !File.Exists(p.StatePath), warned = false;
        DateTime shown = default;
        void progress(string what, int done, int total)
        {
            bool large = total >= LargeSync;
            if (large && !warned)
            {
                warned = true;
                // The first sync's confirmation already said this.
                if (!firstRun) Notifier.Show($"正在同步大量圖譜（{total:N0} 個）。完成前請先不要開啟 osu!lazer 和 osu!stable，以確保資料完整。");
            }
            if (DateTime.UtcNow - shown < TimeSpan.FromSeconds(1) && done + 1 < total) return; // the tray tooltip goes over D-Bus
            shown = DateTime.UtcNow;
            Progress = (what, done + 1, total);
            report($"同步中：{what} {done + 1:N0} / {total:N0}" + (large ? "（完成前請先不要開啟 osu）" : ""));
        }
        try
        {
            Dictionary<string, bool> choices;
            lock (skinChoices) choices = new(skinChoices);
            var rep = new SyncEngine(p).Run(games.Lazer, games.Stable, progress, choices);
            lock (skinChoices)
            {
                foreach (string k in choices.Keys) skinChoices.Remove(k); // saved in the state now
                SkinConflicts = rep.SkinConflicts.Where(c => !skinChoices.ContainsKey(c.Folder)).ToList();
            }
            Progress = null;
            if (warned && !rep.Interrupted) Notifier.Show("大量同步已完成，現在可以開啟 osu 了。"); // an interrupted pass has its own notice
            // Our own writes shouldn't trigger another pass, but an interrupted one must get one even if the game closed before we saw it open.
            lastSynced = rep.Interrupted ? "" : signature(p);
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
            report(status(rep));
        }
        catch (Exception e) { failed(e, sig); }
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
        stop($"同步失敗，已暫停：{e.Message}（詳細內容在 error.log，遊戲資料下次有變動時會自動重試）");
        File.AppendAllText(Path.Combine(AppConfig.DataDir, "error.log"), $"{DateTime.Now:s} {e}\n");
    }

    /// <summary>Beatmap sets the first sync of a folder pair would add each way; that pass waits for <see cref="ConfirmFirstSync"/>.</summary>
    public FirstSyncPreview? FirstSync { get; private set; }
    public event Action? FirstSyncChanged;
    string? confirmedPair, countedAt;

    bool awaitingFirstSync(SyncPaths p, string sig)
    {
        if (confirmedPair == p.PairId || File.Exists(p.StatePath)) return false;
        if (FirstSync?.PairId == p.PairId || countedAt == p.PairId + sig) return true; // counted, or the count failed and nothing changed since
        countedAt = p.PairId + sig;
        report("正在計算第一次同步的數量…");
        try
        {
            Counting = 0;
            var f = new SyncEngine(p).Preview(x => Counting = x);
            if (f.Nothing)
            {
                confirmedPair = p.PairId; // nothing to confirm: just sync
                return false;
            }
            FirstSync = f;
            lastError = "";
            Stopped = false;
            report("等待你確認第一次同步");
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

    public void ConfirmFirstSync()
    {
        confirmedPair = FirstSync?.PairId;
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
        var waiting = new[] { (rep.PendingForLazer, "圖譜 {0} 個"), (rep.ScoresWaiting, "分數 {0} 筆"), (rep.CollectionsWaiting, "收藏夾 {0} 個"), (rep.SkinsWaiting, "skin {0} 個") }
            .Where(w => w.Item1 > 0).Select(w => string.Format(w.Item2, w.Item1)).ToList();
        int undecided = rep.SkinConflicts.Count;
        if (waiting.Count == 0)
            return undecided > 0 ? $"⏳ {undecided} 個 skin 等你決定（{DateTime.Now:HH:mm}）：其他的圖譜、分數、收藏夾和 skin 都已同步" : $"✔ lazer 與 stable 已同步（{DateTime.Now:HH:mm}）";
        if (undecided > 0) waiting.Add($"另有 {undecided} 個 skin 等你決定");
        string who = rep.WaitsForLazer && rep.WaitsForStable ? "lazer 和 stable" : rep.WaitsForLazer ? "lazer" : "stable";
        // The status page shows the part before "：" as the headline and the counts under it.
        return $"⏳ 等 {who} 關閉後同步（{DateTime.Now:HH:mm}）：{string.Join(" · ", waiting)}";
    }

    // shortcut: a skin folder's time changes when files are added, removed or saved via a temp file, not on an in-place overwrite;
    // those are picked up by the next pass for any other reason (e.g. a game closing). Stat every skin file if that proves too slow.
    static string signature(SyncPaths p) => string.Join('|',
        new[] { p.Realm, p.OsuDb, p.ScoresDb, p.CollectionDb, p.Songs, p.ReplayDir, p.Skins }
            .Concat(Directory.Exists(p.Skins) ? Directory.EnumerateDirectories(p.Skins) : [])
            .Select(f => (Directory.Exists(f) ? Directory.GetLastWriteTimeUtc(f) : File.GetLastWriteTimeUtc(f)).Ticks));

    public void Dispose() => timer.Dispose();
}
