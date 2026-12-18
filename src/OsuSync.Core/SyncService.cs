namespace OsuSync.Core;

/// <summary>
/// Background loop: polls a few file timestamps and the game processes every few seconds.
/// Syncs once things have been quiet for <see cref="Debounce"/>, when a game closes (flushing writes that waited for it), or on request.
/// Polling instead of FileSystemWatcher: change events are unreliable over ntfs-3g/FUSE, and this is only 6 stat calls.
/// </summary>
public sealed class SyncService : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(3), Debounce = TimeSpan.FromSeconds(10);

    public event Action<SyncReport>? Synced;
    public event Action<string>? StatusChanged;
    /// <summary>True while syncing is stopped by an error; set before StatusChanged fires.</summary>
    public bool Stopped { get; private set; }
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

    public void RequestSync() => requested = true;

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
        if (!cfg.Ready)
        {
            // Only a confirmed setup that lost its folders is a stop worth a notification (e.g. a drive not mounted yet).
            if (cfg.Confirmed) stop("找不到 osu!lazer 或 osu!stable 的資料夾，已暫停同步。資料夾在外接硬碟上的話，接上後會自動繼續；否則請到「設定」重新指定。");
            else report(cfg.IsValid ? "請先在「設定」確認 osu!lazer 和 osu!stable 的資料夾" : "找不到 osu!lazer 或 osu!stable 的資料，請在「設定」重新指定資料夾");
            return;
        }

        var p = cfg.Paths;
        var games = GameDetector.Detect(p.StableDir);
        bool gameClosed = (Games.Lazer && !games.Lazer) || (Games.Stable && !games.Stable);
        Games = games;

        string sig = signature(p);
        if (sig != lastSeen)
        {
            lastSeen = sig;
            lastChange = DateTime.UtcNow;
        }

        bool settled = sig != lastSynced && DateTime.UtcNow - lastChange >= Debounce;
        if (!(requested || gameClosed || settled)) return;

        requested = false;
        report("同步中…");
        try
        {
            var rep = new SyncEngine(p).Run(games.Lazer, games.Stable);
            lastSynced = signature(p); // our own writes shouldn't trigger another pass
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
        catch (SchemaMismatchException e)
        {
            lastSynced = sig; // don't retry until something changes
            stop(e.Message);
        }
        catch (Exception e)
        {
            lastSynced = sig;
            stop($"同步失敗，已暫停：{e.Message}（詳細內容在 error.log，遊戲資料下次有變動時會自動重試）");
            File.AppendAllText(Path.Combine(p.DataDir, "error.log"), $"{DateTime.Now:s} {e}\n");
        }
        finally
        {
            // A pass loads a lot (realm, beatmaps); give it back while idling in the tray.
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
        }
    }

    string lastNotice = "", lastError = "";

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
        string head = rep.PendingForLazer > 0
            ? $"⏳ 有 {rep.PendingForLazer} 個 stable 新圖譜等 lazer 關閉後匯入（{DateTime.Now:HH:mm}）"
            : $"✔ lazer 與 stable 已同步（{DateTime.Now:HH:mm}）";
        return head;
    }

    static string signature(SyncPaths p) => string.Join('|',
        new[] { p.Realm, p.OsuDb, p.ScoresDb, p.CollectionDb, p.Songs, p.ReplayDir }.Select(f => (Directory.Exists(f) ? Directory.GetLastWriteTimeUtc(f) : File.GetLastWriteTimeUtc(f)).Ticks));

    public void Dispose() => timer.Dispose();
}
