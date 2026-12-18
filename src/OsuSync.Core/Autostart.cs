namespace OsuSync.Core;

/// <summary>Start at login, minimized to tray. Per-user, no admin rights: XDG autostart on Linux, HKCU Run on Windows.</summary>
public static class Autostart
{
    const string name = "osu-sync";

    static string command => $"\"{Environment.ProcessPath}\" --tray";

    static string desktopFile => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", $"{name}.desktop");

    public static bool Enabled
    {
        get
        {
            if (OperatingSystem.IsWindows())
                return Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")?.GetValue(name) != null;
            return File.Exists(desktopFile);
        }
        set
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (value) key.SetValue(name, command);
                else key.DeleteValue(name, false);
                return;
            }

            if (!value)
            {
                File.Delete(desktopFile);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(desktopFile)!);
            File.WriteAllText(desktopFile, $"""
                [Desktop Entry]
                Type=Application
                Name=osu-sync
                Comment=Sync osu! lazer and stable
                Exec={command}
                Terminal=false
                X-GNOME-Autostart-enabled=true
                """ + "\n");
        }
    }
}
