using System.IO.Pipes;
using Avalonia;
using Avalonia.Controls;
using OsuSync.Core;

namespace OsuSync.App;

static class Program
{
    /// <summary>Per-user pipe: a second launch asks the running instance to show its window, then exits. Two syncing instances could write the same databases at once.</summary>
    static string pipeName => $"osu-sync-{Environment.UserName}";

    [STAThread]
    static int Main(string[] args)
    {
        Directory.CreateDirectory(AppConfig.DataDir);
        FileStream lockFile;
        try
        {
            lockFile = new FileStream(Path.Combine(AppConfig.DataDir, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
                client.Connect(2000);
                client.WriteByte(1);
            }
            catch (Exception) { } // the other instance is starting or stuck; nothing more to do
            return 0;
        }

        using (lockFile)
        {
            App.StartHidden = args.Contains("--tray");
            App.ShowRequests = listenForShowRequests;
            return AppBuilder.Configure<App>()
                             .UsePlatformDetect()
                             .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        }
    }

    static async Task listenForShowRequests(Action show, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1);
            await server.WaitForConnectionAsync(ct);
            show();
        }
    }
}
