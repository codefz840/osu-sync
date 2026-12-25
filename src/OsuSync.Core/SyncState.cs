using System.Text.Json;

namespace OsuSync.Core;

/// <summary>What the tool itself created on each side, so it only ever deletes its own work.</summary>
public class SyncState
{
    /// <summary>lazer beatmap set ID → stable Songs folder the tool created for it.</summary>
    public Dictionary<Guid, SyncedSet> LazerSetsInStable { get; set; } = new();

    /// <summary>lazer score ID → stable replay file name (Data/r) the tool wrote for it.</summary>
    public Dictionary<Guid, string> LazerScoresInStable { get; set; } = new();

    /// <summary>stable Songs folder → lazer beatmap set ID the tool imported it as (the tool owns that lazer set).</summary>
    public Dictionary<string, Guid> StableFoldersInLazer { get; set; } = new();

    /// <summary>
    /// Pairs seen on both sides. Never synced again, so deleting a map on one side doesn't make the tool bring it back from the other.
    /// </summary>
    public HashSet<Guid> KnownLazerSets { get; set; } = new();

    public HashSet<string> KnownStableFolders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Set after the first stable→lazer scan; later same-set-ID folders are updates downloaded in stable.</summary>
    public bool StableScanned { get; set; }

    /// <summary>stable replay file name → lazer score ID the tool imported it as.</summary>
    public Dictionary<string, Guid> StableScoresInLazer { get; set; } = new();

    /// <summary>Folders the tool trashed from Songs whose osu!.db entries are dropped the next time stable is closed.</summary>
    public HashSet<string> StaleOsuDbFolders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>lazer set → Songs folder name of the .osz handed to the running stable; claimed once stable has extracted it.</summary>
    public Dictionary<Guid, string> FedToStable { get; set; } = new();

    /// <summary>stable folder → its .osu md5s, handed to the running lazer as an .osz; claimed once lazer has them.</summary>
    public Dictionary<string, List<string>> FedToLazer { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Fed folders: the game made its own copy, so stable's files get swapped for links to lazer's once stable is closed.</summary>
    public Dictionary<string, Guid> DedupePending { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>lazer scores left out because stable can't represent their mods; reported only when first seen.</summary>
    public HashSet<Guid> SkippedScores { get; set; } = new();

    /// <summary>The last pass that changed anything, for the status page: when, and what (<see cref="SyncReport.ChangeSummary"/>).</summary>
    public DateTime? LastChangeAt { get; set; }

    public string LastChange { get; set; } = "";

    public Dictionary<string, CollectionState> Collections { get; set; } = new();

    /// <summary>stable Skins folder → the lazer skin kept in step with it.</summary>
    public Dictionary<string, SkinPair> Skins { get; set; } = new();
    /// <summary>For skins that differed when first paired: true keeps stable's version, false lazer's (the user's pick).</summary>
    public Dictionary<string, bool> SkinChoices { get; set; } = new();
    /// <summary>stable skins handed to the running lazer, claimed by name once it has imported them.</summary>
    public HashSet<string> SkinsFedToLazer { get; set; } = new();

    /// <summary>Bytes the tool placed as links instead of copies, for the "space saved" figure.</summary>
    public long SavedBytes { get; set; }

    /// <summary>lazer sets left out of stable because lazer lost some of their files: warned about once, checked again every pass.</summary>
    public HashSet<Guid> IncompleteLazerSets { get; set; } = new();
    /// <summary>stable folders lazer couldn't import, with their newest write time then: tried again only once something in them changes.</summary>
    public Dictionary<string, DateTime> FailedStableFolders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Replays lazer couldn't read (by file name, which names one play): not tried again.</summary>
    public HashSet<string> FailedStableScores { get; set; } = new();

    static readonly JsonSerializerOptions json = new() { WriteIndented = true };

    public static SyncState Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<SyncState>(File.ReadAllText(path)) ?? new() : new();

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, json));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

/// <param name="LinkedAt">A linked .osu modified after this was edited in place by stable (shared with lazer's copy).</param>
public record SyncedSet(string Folder, DateTime LinkedAt)
{
    /// <summary>.osu files already detached after a stable edit; they're stable's own now.</summary>
    public HashSet<string> Detached { get; init; } = new();
}

public class CollectionState
{
    /// <summary>Union of both sides after the last merge.</summary>
    public HashSet<string> Base { get; set; } = new();

    public HashSet<string> AddedToStable { get; set; } = new();
    public HashSet<string> AddedToLazer { get; set; } = new();
    public bool CreatedInStable { get; set; }
    public bool CreatedInLazer { get; set; }
}
