namespace OsuSync.Core;

public class SyncReport
{
    public int SetsLinked, SetsRemoved, ScoresAdded, ScoresRemoved, ScoresSkippedMods;
    public int SetsImported, SetsDeletedInLazer, ScoresImported;
    public bool CollectionsChanged;

    /// <summary>stable folders waiting for lazer to close before they can be imported.</summary>
    public int PendingForLazer;
    public long TotalSavedBytes;
    public readonly List<string> Log = new();
    public Linker Linker = new();

    public void Add(string line) => Log.Add($"{DateTime.Now:HH:mm:ss} {line}");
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
