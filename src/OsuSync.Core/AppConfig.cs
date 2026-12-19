using System.Text.Json;

namespace OsuSync.Core;

public class AppConfig
{
    public string LazerDir { get; set; } = "";
    public string StableDir { get; set; } = "";

    /// <summary>Autostart is turned on at first launch (the default); after that the user's toggle wins.</summary>
    public bool AutostartInitialized { get; set; }

    /// <summary>Set when the user saves the paths. Nothing syncs on guessed paths: a wrong guess would sync the wrong folders.</summary>
    public bool Confirmed { get; set; }

    /// <summary>The one-time offer to free space by linking stable's existing files to lazer's was taken or declined.</summary>
    public bool SpaceScanDone { get; set; }

    /// <summary>Closing the window keeps the tool running in the tray; the user is told so the first time.</summary>
    public bool CloseHintShown { get; set; }

    /// <summary>One of <see cref="L.Codes"/>: "" follows the system language.</summary>
    public string Language { get; set; } = "";

    /// <summary>What to sync. A category turned off is frozen: nothing of it is added, deleted or changed on either side.</summary>
    public SyncItems Sync { get; set; } = SyncItems.All;

    /// <summary>OSU_SYNC_DATA overrides it (tests), so XDG_DATA_HOME stays the user's own for the games the tool launches.</summary>
    public static string DataDir => Environment.GetEnvironmentVariable("OSU_SYNC_DATA") is { Length: > 0 } d ? d
        : OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu-sync")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(home, ".local", "share"), "osu-sync");

    static string home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string path => Path.Combine(DataDir, "config.json");

    [System.Text.Json.Serialization.JsonIgnore]
    public SyncPaths Paths => new(LazerDir, StableDir, DataDir);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => File.Exists(Path.Combine(LazerDir, "client.realm")) && File.Exists(Path.Combine(StableDir, "osu!.db"));

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Ready => Confirmed && IsValid;

    public static AppConfig Load()
    {
        var c = File.Exists(path) ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path)) ?? new() : new();
        // A running game knows where its data is: that beats any guess.
        var running = c.LazerDir == "" || c.StableDir == "" ? GameDetector.RunningFolders() : default;
        if (c.LazerDir == "") c.LazerDir = running.Lazer ?? guessLazer();
        if (c.StableDir == "") c.StableDir = running.Stable ?? guessStable(c.LazerDir);
        return c;
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>lazer's own pointer to a custom data location (storage.ini), else its default folder.</summary>
    static string guessLazer()
    {
        string dflt = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu")
            : Path.Combine(home, ".local", "share", "osu");
        string ini = Path.Combine(dflt, "storage.ini");
        if (File.Exists(ini))
        {
            string? line = File.ReadLines(ini).FirstOrDefault(l => l.StartsWith("FullPath", StringComparison.Ordinal));
            string? custom = line?.Split('=', 2)[1].Trim();
            if (!string.IsNullOrEmpty(custom) && Directory.Exists(custom)) return custom;
        }
        return dflt;
    }

    /// <summary>The stable folder osu-winello (common Linux setup) launches, if it's installed.</summary>
    public static string? WinelloStableDir
    {
        get
        {
            string f = Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(home, ".local", "share"), "osuconfig", "osupath");
            return File.Exists(f) ? File.ReadAllText(f).Trim() : null;
        }
    }

    static string guessStable(string lazerDir)
    {
        var candidates = new List<string>();
        // osu-winello (common Linux setup) records the stable folder it launches.
        if (WinelloStableDir is { } winello) candidates.Add(winello);
        if (Path.GetDirectoryName(lazerDir) is { } parent)
            candidates.AddRange(new[] { "osustable", "osu!", "osu" }.Select(n => Path.Combine(parent, n)));
        candidates.Add(OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu!")
            : Path.Combine(home, ".local", "share", "osu-wine", "osu!"));
        return candidates.FirstOrDefault(c => File.Exists(Path.Combine(c, "osu!.db"))) ?? "";
    }
}
