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

    /// <summary>Moves a file or folder (absolute path inside root) into this run's trash batch.</summary>
    public void Move(string path)
    {
        string dest = Path.Combine(Dir, batch, Path.GetRelativePath(root, path));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (Directory.Exists(path)) Directory.Move(path, dest);
        else if (File.Exists(path)) File.Move(path, dest);
    }

    /// <summary>Keeps a copy of a file (e.g. a database about to be rewritten) in this run's batch.</summary>
    public void Backup(string path)
    {
        string dest = Path.Combine(Dir, batch, "backup", Path.GetFileName(path));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(path, dest, overwrite: true);
    }

    public void Purge()
    {
        if (!Directory.Exists(Dir)) return;
        foreach (var d in new DirectoryInfo(Dir).GetDirectories())
            if (DateTime.TryParseExact(d.Name, "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var t) && t < DateTime.Now.AddDays(-KeepDays))
                d.Delete(recursive: true);
    }
}
