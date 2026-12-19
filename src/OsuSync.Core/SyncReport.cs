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
        Add($"{head}：{name}");
    }

    const int max_listed = 30;

    /// <summary>Moves per-map lines into <see cref="Events"/>, ahead of the rest.</summary>
    public void FinishEvents()
    {
        var lines = new List<string>();
        foreach (var g in setEvents.GroupBy(e => e.Head))
        {
            if (g.Count() > max_listed) lines.Add($"{g.Key} {g.Count()} 個圖譜");
            else lines.AddRange(g.Select(e => $"{g.Key}：{e.Name}"));
        }
        Events.InsertRange(0, lines);
        setEvents.Clear();
    }

    /// <summary>The last pass that changed anything (this one or an earlier one), from the state.</summary>
    public DateTime? LastChangeAt;

    public string LastChange = "";

    /// <summary>What this pass changed, zero counts left out; null if nothing.</summary>
    public string? ChangeSummary()
    {
        var parts = new List<string>();
        void add(int n, string text) { if (n > 0) parts.Add(string.Format(text, n)); }
        add(SetsLinked + SetsFed, "lazer → stable 新增 {0} 個圖譜");
        add(SetsRemoved, "stable 移除 {0} 個圖譜");
        add(ScoresAdded, "lazer → stable 分數 +{0}");
        add(ScoresRemoved, "stable 分數 -{0}");
        add(SetsImported, "stable → lazer 匯入 {0} 個圖譜");
        add(SetsDeletedInLazer, "lazer 刪除 {0} 個圖譜");
        add(ScoresImported, "stable → lazer 分數 +{0}");
        add(ScoresSkippedMods, "{0} 筆 lazer 分數用了 stable 沒有的 mod，未同步");
        if (CollectionsChanged) parts.Add("收藏夾已合併");
        add(SkinsChanged, "skin 變動 {0} 個");
        return parts.Count == 0 ? null : string.Join("、", parts);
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
