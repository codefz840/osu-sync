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
    MainWindow? window;
    readonly CancellationTokenSource quit = new();

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;

        config = AppConfig.Load();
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
        if (window == null)
        {
            window = new MainWindow(config, service, Quit);
            window.Closed += (_, _) =>
            {
                window = null; // closing the window only hides to tray; the service keeps running
                if (config.CloseHintShown) return;
                Notifier.Show("osu-sync 會在背景繼續同步。要重新打開或結束，請點系統匣的圖示（或再開一次 osu-sync）。");
                config.CloseHintShown = true;
                config.Save();
            };
        }
        window.Show();
        window.Activate();
    }

    void setupTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var menu = new NativeMenu();
        var open = new NativeMenuItem("開啟 osu-sync");
        open.Click += (_, _) => ShowWindow();
        var sync = new NativeMenuItem("立即同步");
        sync.Click += (_, _) => service.RequestSync();
        var exit = new NativeMenuItem("結束");
        exit.Click += (_, _) => Quit();
        menu.Items.Add(open);
        menu.Items.Add(sync);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exit);

        var tray = new TrayIcon { Icon = new WindowIcon(drawIcon()), ToolTipText = "osu-sync", Menu = menu, IsVisible = true };
        tray.Clicked += (_, _) => ShowWindow();
        service.StatusChanged += s => Dispatcher.UIThread.Post(() => tray.ToolTipText = $"osu-sync — {s}");
        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    /// <summary>A plain two-ring glyph, drawn at runtime so the app ships no image assets.</summary>
    static Bitmap drawIcon()
    {
        var bmp = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var ctx = bmp.CreateDrawingContext())
        {
            ctx.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE9, 0x4E, 0x8A)), null, new Point(32, 32), 30, 30);
            ctx.DrawEllipse(null, new Pen(Brushes.White, 5), new Point(32, 32), 18, 18);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms);
        ms.Position = 0;
        return new Bitmap(ms);
    }
}
