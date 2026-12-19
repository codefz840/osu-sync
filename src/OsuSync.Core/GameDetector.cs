using System.Diagnostics;

namespace OsuSync.Core;

public static class GameDetector
{
    /// <summary>Whether lazer and stable are running. Their databases must not be written while they are.</summary>
    public static (bool Lazer, bool Stable) Detect(string stableDir)
    {
        bool lazer = false, stable = false;

        if (OperatingSystem.IsLinux())
        {
            foreach (var (_, isStable, _) in linuxProcs())
                if (isStable) stable = true;
                else lazer = true;
        }
        else
        {
            // On Windows both games are "osu!.exe": tell them apart by where the exe lives.
            string stableExe = Path.GetFullPath(Path.Combine(stableDir, "osu!.exe"));
            foreach (var proc in Process.GetProcessesByName("osu!"))
            {
                try
                {
                    if (string.Equals(proc.MainModule?.FileName, stableExe, StringComparison.OrdinalIgnoreCase)) stable = true;
                    else lazer = true;
                }
                catch (Exception) { lazer = true; } // can't inspect: assume the more common case and stay safe (no writes)
                finally { proc.Dispose(); }
            }
        }

        return (lazer, stable);
    }

    /// <summary>
    /// Data folders of the games running now, read from their processes, so a user who doesn't know where they are can just start the game.
    /// lazer: the folder of the client.realm it has open. stable: the folder of its osu!.exe (or Wine's working directory).
    /// </summary>
    public static (string? Lazer, string? Stable) RunningFolders()
    {
        string? lazer = null, stable = null;
        if (OperatingSystem.IsLinux())
        {
            foreach (var (dir, isStable, cmd) in linuxProcs())
            {
                try
                {
                    if (isStable)
                        stable ??= new[] { StableFolderFromCmdline(cmd), new DirectoryInfo(Path.Combine(dir, "cwd")).LinkTarget }
                            .FirstOrDefault(d => d != null && File.Exists(Path.Combine(d, "osu!.db")));
                    else
                        lazer ??= Directory.EnumerateFiles(Path.Combine(dir, "fd")).Select(f => new FileInfo(f).LinkTarget)
                            .FirstOrDefault(t => t != null && t.EndsWith("/client.realm", StringComparison.Ordinal)) is { } realm ? Path.GetDirectoryName(realm) : null;
                }
                catch (IOException) { } // process exited meanwhile
                catch (UnauthorizedAccessException) { }
            }
        }
        else
        {
            // shortcut: lazer's folder isn't found from its process on Windows (its exe lives apart from its data); storage.ini covers moved data there.
            foreach (var proc in Process.GetProcessesByName("osu!"))
            {
                try
                {
                    if (Path.GetDirectoryName(proc.MainModule?.FileName) is { } d && File.Exists(Path.Combine(d, "osu!.db"))) stable ??= d;
                }
                catch (Exception) { } // can't inspect another user's or an elevated process
                finally { proc.Dispose(); }
            }
        }
        return (lazer, stable);
    }

    /// <summary>The folder of the osu!.exe named in a Wine process's command line ("Z:\home\me\osu!\osu!.exe" → "/home/me/osu!").</summary>
    public static string? StableFolderFromCmdline(string cmdline)
    {
        string? exe = cmdline.Split('\0').FirstOrDefault(a => a.EndsWith("osu!.exe", StringComparison.OrdinalIgnoreCase));
        if (exe == null) return null;
        // shortcut: only Wine's Z: drive (the whole Unix filesystem) is translated; other drive letters fall back to the working directory.
        if (exe.StartsWith(@"Z:\", StringComparison.OrdinalIgnoreCase)) exe = exe[2..].Replace('\\', '/');
        return exe.StartsWith('/') ? Path.GetDirectoryName(exe) : null;
    }

    /// <summary>Running osu processes on Linux: stable runs under Wine (process "osu!.exe"); lazer is the native "osu!" binary.</summary>
    static IEnumerable<(string Dir, bool Stable, string Cmd)> linuxProcs()
    {
        foreach (string dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!char.IsDigit(Path.GetFileName(dir)[0])) continue;
            string comm, cmd;
            try
            {
                comm = File.ReadAllText(Path.Combine(dir, "comm")).Trim();
                if (!comm.StartsWith("osu", StringComparison.OrdinalIgnoreCase)) continue;
                cmd = File.ReadAllText(Path.Combine(dir, "cmdline"));
            }
            catch (IOException) { continue; } // process exited meanwhile
            catch (UnauthorizedAccessException) { continue; }
            if (comm.Equals("osu!.exe", StringComparison.OrdinalIgnoreCase) || cmd.Contains("osu!.exe", StringComparison.OrdinalIgnoreCase)) yield return (dir, true, cmd);
            else if (comm == "osu!") yield return (dir, false, cmd);
        }
    }
}
