namespace OsuSync.Core;

public class SyncReport
{
    public int SetsLinked, SetsFed, SetsRemoved, ScoresAdded, ScoresRemoved, ScoresSkippedMods;
    public int SetsImported, SetsDeletedInLazer, ScoresImported;
    public bool CollectionsChanged;
    /// <summary>The collection merge of this pass, when both games were closed for it.</summary>
    public CollectionResult? Collections;

    /// <summary>stable folders waiting for lazer to close before they can be imported.</summary>
    public int PendingForLazer;
    /// <summary>Scores and collections a running game kept from syncing this pass, and which game has to close for them.</summary>
    public int ScoresWaiting, CollectionsWaiting, SkinsWaiting;
    /// <summary>Skins changed in each game this pass (added, updated or moved to the trash).</summary>
    public int SkinsToStable, SkinsToLazer;
    public int SkinsChanged => SkinsToStable + SkinsToLazer;
    /// <summary>Skins that differed when first paired and wait for the user to pick a side.</summary>
    public readonly List<SkinConflict> SkinConflicts = new();
    public bool WaitsForLazer, WaitsForStable;
    /// <summary>A game was opened during the pass, so part of it waits for that game to close.</summary>
    public bool Interrupted;
    /// <summary>(what, done, total) as beatmap sets are added, for whoever shows progress.</summary>
    public Action<string, int, int>? Progress;
    /// <summary>Cancelled when the user pauses: loops over many items stop before the next one, and what is done so far is kept.</summary>
    public CancellationToken Pause;
    public bool Paused => Pause.IsCancellationRequested;
    public long TotalSavedBytes;
    /// <summary>Technical detail, kept only in debug.log.</summary>
    public readonly List<string> Log = new();
    public Linker Linker = new();

    public void Add(string line) => Log.Add($"{DateTime.Now:HH:mm:ss} {line}");

    /// <summary>What the user sees in the activity list (and activity.log): which map, which way, what happened.</summary>
    public readonly List<string> Events = new();

    public void Event(string line)
    {
        Events.Add(line);
        Add(line);
    }

    readonly List<(string Head, string Name)> setEvents = new();

    /// <summary>One line per map, e.g. "[lazer → stable] 新增：{folder}"; folded into a count when a pass touches many.</summary>
    public void SetEvent(string head, string name)
    {
        setEvents.Add((head, name));
        Add(head + L.T("：", "：", ": ") + name);
    }

    const int max_listed = 30;

    /// <summary>Moves per-map lines into <see cref="Events"/>, ahead of the rest.</summary>
    public void FinishEvents()
    {
        var lines = new List<string>();
        foreach (var g in setEvents.GroupBy(e => e.Head))
        {
            if (g.Count() > max_listed) lines.Add(L.T($"{g.Key} {g.Count()} 個圖譜", $"{g.Key} {g.Count()} 个谱面", $"{g.Key} {g.Count()} maps"));
            else lines.AddRange(g.Select(e => g.Key + L.T("：", "：", ": ") + e.Name));
        }
        Events.InsertRange(0, lines);
        setEvents.Clear();
    }

    /// <summary>Adds the counts of the paused pass this one continued, so the result covers both.</summary>
    public void Include(SyncReport earlier)
    {
        SetsLinked += earlier.SetsLinked;
        SetsFed += earlier.SetsFed;
        SetsImported += earlier.SetsImported;
        ScoresAdded += earlier.ScoresAdded;
        ScoresImported += earlier.ScoresImported;
        SkinsToStable += earlier.SkinsToStable;
        SkinsToLazer += earlier.SkinsToLazer;
        if (Collections is not ({ LazerChanged: true } or { StableChanged: true })) Collections = earlier.Collections ?? Collections;
    }

    /// <summary>The last pass that changed anything (this one or an earlier one), from the state.</summary>
    public DateTime? LastChangeAt;

    public string LastChange = "";

    /// <summary>What this pass changed, zero counts left out; null if nothing.</summary>
    public string? ChangeSummary()
    {
        var parts = new List<string>();
        void add(int n, string text) { if (n > 0) parts.Add(string.Format(text, n)); }
        add(SetsLinked + SetsFed, L.T("lazer → stable 新增 {0} 個圖譜", "lazer → stable 添加 {0} 个谱面", "lazer → stable added {0} maps"));
        add(SetsRemoved, L.T("stable 移除 {0} 個圖譜", "stable 移除 {0} 个谱面", "stable removed {0} maps"));
        add(ScoresAdded, L.T("lazer → stable 分數 +{0}", "lazer → stable 分数 +{0}", "lazer → stable scores +{0}"));
        add(ScoresRemoved, L.T("stable 分數 -{0}", "stable 分数 -{0}", "stable scores -{0}"));
        add(SetsImported, L.T("stable → lazer 匯入 {0} 個圖譜", "stable → lazer 导入 {0} 个谱面", "stable → lazer imported {0} maps"));
        add(SetsDeletedInLazer, L.T("lazer 刪除 {0} 個圖譜", "lazer 删除 {0} 个谱面", "lazer deleted {0} maps"));
        add(ScoresImported, L.T("stable → lazer 分數 +{0}", "stable → lazer 分数 +{0}", "stable → lazer scores +{0}"));
        add(ScoresSkippedMods, L.T("{0} 筆 lazer 分數用了 stable 沒有的 mod，未同步", "{0} 条 lazer 分数用了 stable 没有的 mod，未同步", "{0} lazer scores use mods stable doesn't have, not synced"));
        if (CollectionsChanged) parts.Add(L.T("收藏夾已合併", "收藏夹已合并", "collections merged"));
        add(SkinsChanged, L.T("skin 變動 {0} 個", "skin 变动 {0} 个", "{0} skins changed"));
        return parts.Count == 0 ? null : string.Join(L.T("、", "、", ", "), parts);
    }

    /// <summary>Things the user has to act on; also shown as a desktop notification.</summary>
    public readonly List<string> Notices = new();

    public void Notice(string line)
    {
        Notices.Add(line);
        Event(line);
    }
}

public record SyncPaths(string LazerDir, string StableDir, string DataDir)
{
    public string Songs => Path.Combine(StableDir, "Songs");
    public string ReplayDir => Path.Combine(StableDir, "Data", "r");
    public string OsuDb => Path.Combine(StableDir, "osu!.db");
    public string ScoresDb => Path.Combine(StableDir, "scores.db");
    public string CollectionDb => Path.Combine(StableDir, "collection.db");
    public string Skins => Path.Combine(StableDir, "Skins");
    /// <summary>
    /// One state per lazer + stable pair: what the tool did to one pair must never be applied to another (e.g. after the user
    /// points it at a different stable install, folder names would match the wrong maps).
    /// </summary>
    public string StatePath
    {
        get
        {
            string path = Path.Combine(DataDir, $"state-{PairId}.json");
            string legacy = Path.Combine(DataDir, "state.json"); // before per-pair states: it belongs to the pair configured at upgrade
            if (!File.Exists(path) && File.Exists(legacy)) File.Move(legacy, path);
            return path;
        }
    }

    public string PairId
    {
        get
        {
            static string norm(string d)
            {
                string f = Path.GetFullPath(d).TrimEnd('/', '\\');
                return OperatingSystem.IsWindows() ? f.ToLowerInvariant() : f; // Windows paths are case-insensitive
            }
            byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{norm(LazerDir)}|{norm(StableDir)}"));
            return Convert.ToHexStringLower(hash)[..12];
        }
    }
    public string Realm => Path.Combine(LazerDir, "client.realm");
}
