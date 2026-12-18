namespace OsuSync.Core;

public class SyncReport
{
    public int SetsLinked, SetsFed, SetsRemoved, ScoresAdded, ScoresRemoved, ScoresSkippedMods;
    public int SetsImported, SetsDeletedInLazer, ScoresImported;
    public bool CollectionsChanged;

    /// <summary>stable folders waiting for lazer to close before they can be imported.</summary>
    public int PendingForLazer;
    public long TotalSavedBytes;
    public readonly List<string> Log = new();
    public Linker Linker = new();

    public void Add(string line) => Log.Add($"{DateTime.Now:HH:mm:ss} {line}");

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
        return parts.Count == 0 ? null : string.Join("、", parts);
    }

    /// <summary>Things the user has to act on; also shown as a desktop notification.</summary>
    public readonly List<string> Notices = new();

    public void Notice(string line)
    {
        Notices.Add(line);
        Add(line);
    }
}

public record SyncPaths(string LazerDir, string StableDir, string DataDir)
{
    public string Songs => Path.Combine(StableDir, "Songs");
    public string ReplayDir => Path.Combine(StableDir, "Data", "r");
    public string OsuDb => Path.Combine(StableDir, "osu!.db");
    public string ScoresDb => Path.Combine(StableDir, "scores.db");
    public string CollectionDb => Path.Combine(StableDir, "collection.db");
    public string StatePath => Path.Combine(DataDir, "state.json");
    public string Realm => Path.Combine(LazerDir, "client.realm");
}
