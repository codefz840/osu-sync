namespace OsuSync.Core;

/// <summary>
/// Deleted items are moved (not copied) into a trash folder on the same drive as the game, kept for <see cref="KeepDays"/>.
/// Layout: {root}/osu-sync-trash/{yyyyMMdd-HHmmss}/{path relative to root}
/// </summary>
public class Trash(string root)
{
    public const int KeepDays = 7;
    public string Dir => Path.Combine(root, "osu-sync-trash");

    readonly string batch = DateTime.Now.ToString("yyyyMMdd-HHmmss");

    public string BatchDir => Path.Combine(Dir, batch);

    /// <summary>Moves a file or folder (absolute path inside root) into this run's trash batch.</summary>
    public void Move(string path)
    {
        string dest = Path.Combine(Dir, batch, Path.GetRelativePath(root, path));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (Directory.Exists(path)) Directory.Move(path, dest);
        else if (File.Exists(path)) File.Move(path, dest);
    }

    /// <summary>Moves a file into this run's batch at <paramref name="relative"/>, e.g. a replaced skin file kept apart from whole skins.</summary>
    public void Move(string path, string relative)
    {
        string dest = Path.Combine(Dir, batch, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Move(path, dest, overwrite: true);
    }

    public const int KeepBackups = 5;

    /// <summary>Copies a database about to be rewritten to {Dir}/backup/{name}.{time}, keeping the newest <see cref="KeepBackups"/> per file.</summary>
    public void Backup(string path)
    {
        string dir = Path.Combine(Dir, "backup");
        Directory.CreateDirectory(dir);
        string name = Path.GetFileName(path);
        File.Copy(path, Path.Combine(dir, $"{name}.{batch}"), overwrite: true);
        foreach (var old in new DirectoryInfo(dir).GetFiles($"{name}.*").OrderByDescending(f => f.Name).Skip(KeepBackups))
            old.Delete();
    }

    public void Purge()
    {
        if (!Directory.Exists(Dir)) return;
        foreach (var d in new DirectoryInfo(Dir).GetDirectories())
            if (DateTime.TryParseExact(d.Name, "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var t) && t < DateTime.Now.AddDays(-KeepDays))
                d.Delete(recursive: true);
    }
}
