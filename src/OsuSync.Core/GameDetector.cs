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
            // stable runs under Wine (process "osu!.exe"); lazer is the native "osu!" binary.
            foreach (string dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!char.IsDigit(Path.GetFileName(dir)[0])) continue;
                try
                {
                    string comm = File.ReadAllText(Path.Combine(dir, "comm")).Trim();
                    if (!comm.StartsWith("osu", StringComparison.OrdinalIgnoreCase)) continue;
                    string cmd = File.ReadAllText(Path.Combine(dir, "cmdline"));
                    if (comm.Equals("osu!.exe", StringComparison.OrdinalIgnoreCase) || cmd.Contains("osu!.exe", StringComparison.OrdinalIgnoreCase)) stable = true;
                    else if (comm == "osu!") lazer = true;
                }
                catch (IOException) { } // process exited meanwhile
                catch (UnauthorizedAccessException) { }
            }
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
}
