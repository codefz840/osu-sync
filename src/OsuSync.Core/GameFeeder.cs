using System.Diagnostics;
using System.IO.Compression;

namespace OsuSync.Core;

/// <summary>
/// Hands a beatmap set to a running game as an .osz, so it imports it right away (no F5, no restart). Both games take a file
/// path on the command line and pass it to the running instance; stable holds it until the current song ends.
/// </summary>
public static class GameFeeder
{
    /// <summary>More new sets than this go the usual way (links / direct db writes) instead of piling up .osz copies.</summary>
    public const int MaxPerPass = 20;

    public static Func<string, bool>? ForStable(string stableDir)
    {
        if (OperatingSystem.IsWindows())
        {
            string exe = Path.Combine(stableDir, "osu!.exe");
            return File.Exists(exe) ? osz => run(exe, osz) : null;
        }
        // On Linux only osu-winello's launcher can reach the running Wine instance, and only if it runs this stable folder.
        if (AppConfig.WinelloStableDir is not { } winello || !samePath(winello, stableDir)) return null;
        string? wine = findOnPath("osu-wine") ?? existing(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "osu-wine"));
        return wine == null ? null : osz => run(wine, "--osuhandler", osz);
    }

    public static Func<string, bool>? ForLazer(string stableDir) => lazerExe(stableDir) is { } exe ? osz => run(exe, osz) : null;

    public static void WriteOsz(string osz, IEnumerable<(string Name, string Source)> files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(osz)!);
        using var zip = ZipFile.Open(osz, ZipArchiveMode.Create);
        foreach (var (name, source) in files)
            zip.CreateEntryFromFile(source, name.Replace('\\', '/'), CompressionLevel.NoCompression);
    }

    /// <summary>Drops .osz files a game never picked up (e.g. it was closed first).</summary>
    public static void CleanOld(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in new DirectoryInfo(dir).GetFiles("*.os?").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
            f.Delete();
    }

    static bool run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        try
        {
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.StandardOutput.ReadToEndAsync();
            proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(TimeSpan.FromSeconds(60))) return false;
            // The forwarding instance lingers a moment; a second hand-off right away fails (seen with osu-winello).
            Thread.Sleep(3000);
            return proc.ExitCode == 0;
        }
        catch (Exception) { return false; }
    }

    static string? lazerExe(string stableDir)
    {
        if (OperatingSystem.IsLinux())
        {
            foreach (string dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!char.IsDigit(Path.GetFileName(dir)[0])) continue;
                try
                {
                    if (File.ReadAllText(Path.Combine(dir, "comm")).Trim() != "osu!") continue;
                    if (new FileInfo(Path.Combine(dir, "exe")).ResolveLinkTarget(true) is { Exists: true } exe) return exe.FullName;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return null;
        }

        string stableExe = Path.GetFullPath(Path.Combine(stableDir, "osu!.exe"));
        foreach (var proc in Process.GetProcessesByName("osu!"))
        {
            using (proc)
            {
                try
                {
                    if (proc.MainModule?.FileName is { } f && !string.Equals(f, stableExe, StringComparison.OrdinalIgnoreCase)) return f;
                }
                catch (Exception) { }
            }
        }
        return null;
    }

    static bool samePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'), StringComparison.Ordinal);

    static string? existing(string f) => File.Exists(f) ? f : null;

    static string? findOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
}
