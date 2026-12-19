using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using OsuSync.Core;

namespace OsuSync.App;

public class App : Application
{
    public static bool StartHidden;
    public static Func<Action, CancellationToken, Task>? ShowRequests;

    AppConfig config = null!;
    SyncService service = null!;
    Window? window;
    readonly CancellationTokenSource quit = new();

    public override void Initialize()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark; // the look is dark-only, like lazer
        Styles.Add(new FluentTheme());
        Look.Apply(Resources);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;

        config = AppConfig.Load();
        L.Set(config.Language);
        if (!config.AutostartInitialized)
        {
            try { Autostart.Enabled = true; } catch (Exception) { } // spec default: on; failure just leaves it off
            config.AutostartInitialized = true;
            config.Save();
        }

        service = new SyncService(() => config);
        setupTray(desktop);

        if (!StartHidden || !config.Ready) ShowWindow();
        _ = ShowRequests?.Invoke(() => Dispatcher.UIThread.Post(ShowWindow), quit.Token);

        base.OnFrameworkInitializationCompleted();
    }

    public void Quit()
    {
        quit.Cancel();
        service.Dispose();
        ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Shutdown();
    }

    public void ShowWindow()
    {
        // First use walks through the folders and the first sync, a page at a time.
        window ??= track(config.Confirmed ? new MainWindow(config, service, Quit, relocalize) : new Wizard(config, service, relocalize));
        window.Show();
        window.Activate();
    }

    /// <summary>Windows are built in the language of the moment, so a language change rebuilds the main window in place and relabels the tray.</summary>
    void relocalize()
    {
        relabelTray();
        if (window is not MainWindow old) return;
        var fresh = new MainWindow(config, service, Quit, relocalize) { Position = old.Position, Width = old.Width, Height = old.Height };
        fresh.Tab = old.Tab;
        window = track(fresh);
        fresh.Show();
        old.Close();
    }

    Window track(Window w)
    {
        w.Closed += (_, _) =>
        {
            if (window != w) return; // replaced by relocalize
            window = null; // closing the window only hides to tray; the service keeps running
            if (w is Wizard { Finished: true })
            {
                if (!trayAvailable()) ShowWindow(); // the last page points at the tray icon; without one, the app would seem gone
                return;
            }
            if (config.CloseHintShown) return;
            Notifier.Show(L.T("osu-sync 會在背景繼續同步。要重新打開或結束，請點系統匣的圖示（或再開一次 osu-sync）。", "osu-sync 会在后台继续同步。要重新打开或结束，请点系统托盘的图标（或再开一次 osu-sync）。", "osu-sync keeps syncing in the background. To open it again or quit, click the tray icon (or start osu-sync again)."));
            config.CloseHintShown = true;
            config.Save();
        };
        return w;
    }

    Action relabelTray = () => { };

    static bool trayAvailable()
    {
        if (!OperatingSystem.IsLinux()) return true;
        try
        {
            // shortcut: asks systemd's busctl whether a StatusNotifier host is on the session bus; without busctl it says no and the window opens.
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("busctl", "--user status org.kde.StatusNotifierWatcher") { RedirectStandardOutput = true, RedirectStandardError = true });
            p!.WaitForExit(2000);
            return p.HasExited && p.ExitCode == 0;
        }
        catch (Exception) { return false; }
    }

    void setupTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var menu = new NativeMenu();
        var open = new NativeMenuItem(L.T("開啟 osu-sync", "打开 osu-sync", "Open osu-sync"));
        open.Click += (_, _) => ShowWindow();
        var sync = new NativeMenuItem(L.T("立即同步", "立即同步", "Sync now"));
        sync.Click += (_, _) => service.RequestSync();
        var exit = new NativeMenuItem(L.T("結束", "结束", "Quit"));
        exit.Click += (_, _) => Quit();
        relabelTray = () =>
        {
            open.Header = L.T("開啟 osu-sync", "打开 osu-sync", "Open osu-sync");
            sync.Header = L.T("立即同步", "立即同步", "Sync now");
            exit.Header = L.T("結束", "结束", "Quit");
        };
        menu.Items.Add(open);
        menu.Items.Add(sync);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exit);

        WindowIcon normal = new(drawIcon(false)), alert = new(drawIcon(true));
        var tray = new TrayIcon { Icon = normal, ToolTipText = "osu-sync", Menu = menu, IsVisible = true };
        tray.Clicked += (_, _) => ShowWindow();
        Action<string?> show = s =>
        {
            bool stopped = service.Stopped;
            Dispatcher.UIThread.Post(() =>
            {
                tray.ToolTipText = s == null ? "osu-sync" : $"osu-sync — {s}";
                tray.Icon = stopped ? alert : normal;
            });
        };
        service.StatusChanged += s => show(s);
        show(service.Status); // the first check may already have run before we subscribed
        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    /// <summary>A plain two-ring glyph, drawn at runtime so the app ships no image assets; <paramref name="alert"/> adds a red "!" badge.</summary>
    internal static Bitmap drawIcon(bool alert)
    {
        var bmp = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var ctx = bmp.CreateDrawingContext())
        {
            ctx.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE9, 0x4E, 0x8A)), null, new Point(32, 32), 30, 30);
            ctx.DrawEllipse(null, new Pen(Brushes.White, 5), new Point(32, 32), 18, 18);
            if (alert)
            {
                ctx.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F)), new Pen(Brushes.White, 3), new Point(44, 44), 19, 19);
                ctx.DrawRectangle(Brushes.White, null, new Rect(41, 30, 6, 17));
                ctx.DrawRectangle(Brushes.White, null, new Rect(41, 51, 6, 6));
            }
        }
        using var ms = new MemoryStream();
        bmp.Save(ms);
        ms.Position = 0;
        return new Bitmap(ms);
    }
}
