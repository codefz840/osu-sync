using System.Diagnostics;

namespace OsuSync.Core;

/// <summary>Desktop notification for things the user has to act on (press F5, restart lazer). Best effort: failures are ignored.</summary>
public static class Notifier
{
    public static void Show(string message)
    {
        try
        {
            ProcessStartInfo psi;
            if (OperatingSystem.IsWindows())
            {
                // shortcut: toast via PowerShell under PowerShell's own app ID (no installer to register ours); untested on Windows so far
                psi = new ProcessStartInfo("powershell.exe") { CreateNoWindow = true };
                foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-Command", toast }) psi.ArgumentList.Add(a);
                psi.Environment["OSU_SYNC_MSG"] = message;
            }
            else
            {
                psi = new ProcessStartInfo("notify-send");
                foreach (string a in new[] { "-a", "osu-sync", "osu-sync", message }) psi.ArgumentList.Add(a);
            }
            psi.UseShellExecute = false;
            Process.Start(psi)?.Dispose();
        }
        catch (Exception) { }
    }

    const string toast = """
        [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
        $t = [Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent([Windows.UI.Notifications.ToastTemplateType]::ToastText02)
        $x = $t.GetElementsByTagName('text')
        $x.Item(0).AppendChild($t.CreateTextNode('osu-sync')) | Out-Null
        $x.Item(1).AppendChild($t.CreateTextNode($env:OSU_SYNC_MSG)) | Out-Null
        [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe').Show([Windows.UI.Notifications.ToastNotification]::new($t))
        """;
}
