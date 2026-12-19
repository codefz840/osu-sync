using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OsuSync.Core;
using static OsuSync.App.Look;
using Path = System.IO.Path;

namespace OsuSync.App;

/// <summary>First use, one step per page: hello, the two folders, what the first sync will do, its progress, the result.</summary>
public class Wizard : Window
{
    readonly AppConfig config;
    readonly SyncService service;
    readonly TransitioningContentControl stage = new() { PageTransition = new CrossFade(TimeSpan.FromMilliseconds(250)) };
    readonly StackPanel dots = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 18) };
    int page;
    Action update = () => { };

    /// <summary>The user went through to the last page and pressed 完成.</summary>
    public bool Finished { get; private set; }

    public Wizard(AppConfig config, SyncService service)
    {
        this.config = config;
        this.service = service;
        Title = "osu-sync";
        FontFamily = Font;
        Background = B(Look.Background);
        // Fixed size: tiling compositors (niri, sway, Hyprland…) float such windows instead of tiling them.
        Width = 600;
        Height = 560;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        DockPanel.SetDock(dots, Dock.Bottom);
        Content = new DockPanel { Children = { dots, stage } };

        var timer = DispatcherTimer.Run(() =>
        {
            update();
            return true;
        }, TimeSpan.FromMilliseconds(500));
        service.Synced += onSynced;
        Closed += (_, _) =>
        {
            timer.Dispose();
            service.Synced -= onSynced;
        };
        show(0, hello(), padded: false);
        // From when it is on screen: building and mapping the window takes about a second of the two.
        Opened += (_, _) => DispatcherTimer.RunOnce(() => { if (page == 0) showFolders(); }, TimeSpan.FromSeconds(2));
    }

    void show(int index, Control content, Action? onTick = null, bool padded = true)
    {
        page = index;
        dots.Children.Clear();
        for (int i = 0; i < 5; i++)
            dots.Children.Add(new Border { Width = i == index ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4), Background = B(i == index ? Pink : Raised) });
        stage.Content = padded ? new Border { Padding = new Thickness(36, 28, 36, 8), Child = content } : content;
        update = onTick ?? (() => { });
        update();
    }

    static TextBlock title(string t = "") => new() { Text = t, FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = B(Fg), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };

    static TextBlock sub(string t = "")
    {
        var m = Muted(t, 14);
        m.TextAlignment = TextAlignment.Center;
        m.HorizontalAlignment = HorizontalAlignment.Center;
        return m;
    }

    static Button big(string t, bool accent = true)
    {
        var b = Btn(t, accent);
        b.FontSize = 16;
        b.Padding = new Thickness(36, 10);
        b.HorizontalAlignment = HorizontalAlignment.Center;
        return b;
    }

    static Control bottom(Control c)
    {
        DockPanel.SetDock(c, Dock.Bottom);
        return c;
    }

    // ---- 1. hello ----

    Control hello()
    {
        const double w = 600, h = 540;
        var bg = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        var rnd = new Random();
        var tris = new List<(Polygon Shape, double Size, double Speed)>();
        for (int i = 0; i < 12; i++)
        {
            double s = rnd.Next(40, 150);
            var t = new Polygon
            {
                Points = { new Point(s / 2, 0), new Point(s, s * 0.87), new Point(0, s * 0.87) },
                Fill = new SolidColorBrush(Color.FromArgb((byte)rnd.Next(0x12, 0x2a), Pink.R, Pink.G, Pink.B)),
            };
            Canvas.SetLeft(t, rnd.NextDouble() * (w - s));
            Canvas.SetTop(t, rnd.NextDouble() * h);
            bg.Children.Add(t);
            tris.Add((t, s, 15 + rnd.NextDouble() * 30));
        }

        // Drift upward like lazer's backgrounds; one leaving the top comes back from below.
        var last = DateTime.UtcNow;
        DispatcherTimer.Run(() =>
        {
            double dt = (DateTime.UtcNow - last).TotalSeconds;
            last = DateTime.UtcNow;
            foreach (var (t, s, speed) in tris)
            {
                double y = Canvas.GetTop(t) - speed * dt;
                if (y < -s)
                {
                    y = h;
                    Canvas.SetLeft(t, rnd.NextDouble() * (w - s));
                }
                Canvas.SetTop(t, y);
            }
            return page == 0; // not IsVisible: false until the window is mapped, which would stop it before it starts
        }, TimeSpan.FromMilliseconds(16));

        var center = new StackPanel
        {
            Spacing = 14,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new Image { Source = App.drawIcon(false), Width = 88, Height = 88, HorizontalAlignment = HorizontalAlignment.Center },
                title("歡迎使用 osu-sync"),
                sub("讓 osu!stable 和 osu!lazer 共用圖譜、成績和收藏夾"),
            }
        };
        return new Panel { Children = { bg, center } };
    }

    // ---- 2. folders ----

    static bool lazerOk(string dir) => File.Exists(Path.Combine(dir, "client.realm"));
    static bool stableOk(string dir) => File.Exists(Path.Combine(dir, "osu!.db"));

    void showFolders() => show(1, folders(out var tick), tick);

    Control folders(out Action tick)
    {
        string lazer = config.LazerDir, stable = config.StableDir;
        bool lazerPicked = false, stablePicked = false; // chosen by the user: no longer filled in from a running game
        var next = big("下一步");
        (Border Card, Action<string, bool, bool> Show) stableCard = default, lazerCard = default;
        stableCard = folderCard("osu!stable", d => { stable = d; stablePicked = true; refresh(); });
        lazerCard = folderCard("osu!lazer", d => { lazer = d; lazerPicked = true; refresh(); });

        void refresh()
        {
            stableCard.Show(stable, stableOk(stable), stablePicked);
            lazerCard.Show(lazer, lazerOk(lazer), lazerPicked);
            next.IsEnabled = stableOk(stable) && lazerOk(lazer);
        }

        // A running game's own folder wins over the guess; a folder the user picked is theirs.
        tick = () =>
        {
            if (!lazerPicked || !stablePicked)
            {
                var (l, s) = GameDetector.RunningFolders();
                if (!lazerPicked && l != null) lazer = l;
                if (!stablePicked && s != null) stable = s;
            }
            refresh();
        };

        next.Click += (_, _) =>
        {
            config.LazerDir = lazer;
            config.StableDir = stable;
            config.Confirmed = config.IsValid;
            config.Save();
            if (!config.Confirmed) return;
            service.RequestSync(); // counts the first sync right away
            show(2, firstSync(out var tick), tick);
        };

        return new DockPanel
        {
            Children =
            {
                bottom(new Border { Margin = new Thickness(0, 10, 0, 0), Child = next }),
                new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        title("你的 osu! 在哪裡？"),
                        sub("已自動找到的會直接填好。找不到的話，打開那個遊戲，這裡會自動填入。"),
                        new Border { Height = 4 },
                        stableCard.Card,
                        lazerCard.Card,
                    }
                }
            }
        };
    }

    (Border Card, Action<string, bool, bool> Show) folderCard(string game, Action<string> picked)
    {
        var dot = new Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
        var pill = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        var path = Muted("", 13);
        path.Margin = new Thickness(17, 6, 0, 0);
        var browse = Btn("瀏覽…");
        browse.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"選擇 {game} 的資料夾" });
            if (dirs.FirstOrDefault()?.TryGetLocalPath() is { } d) picked(d);
        };
        var head = Row(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { dot, new TextBlock { Text = game, FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }, pill }
        }, browse);
        return (Card(new StackPanel { Children = { head, path } }), (dir, ok, byUser) =>
        {
            var c = ok ? Green : Yellow;
            dot.Fill = B(c);
            pill.Content = Pill(ok ? "已找到" : "等待遊戲開啟…", c);
            path.Text = ok ? dir : byUser ? $"這個資料夾裡沒有 {game} 的資料：{dir}" : $"打開 {game}，或按「瀏覽…」自己選";
        });
    }

    // ---- 3. what the first sync will do ----

    sealed class Side
    {
        public readonly TextBlock Count = new() { FontSize = 34, Height = 46, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public readonly TextBlock Caption = new() { FontSize = 13, Foreground = B(Fg), HorizontalAlignment = HorizontalAlignment.Center };
        public readonly TextBlock From = new() { FontSize = 12, Foreground = B(Dim), HorizontalAlignment = HorizontalAlignment.Center };
        public readonly TextBlock Scores = value(), Collections = value(), Skins = value();
        public readonly TextBlock Space = new() { FontSize = 12, Foreground = B(Dim), HorizontalAlignment = HorizontalAlignment.Center };
        public Border Card = null!;

        static TextBlock value() => new() { FontSize = 13, FontWeight = FontWeight.SemiBold };

        public void Set(string count, string scores, string cols, string skins, bool counting)
        {
            Skins.Text = counting ? "···" : skins;
            Count.Text = counting ? "···" : count;
            Count.Foreground = B(counting ? Raised : Fg);
            Caption.Text = counting ? "計算中" : "個圖譜會加進來";
            Scores.Text = counting ? "···" : scores;
            Collections.Text = counting ? "···" : cols;
            Scores.Foreground = Collections.Foreground = Skins.Foreground = B(counting ? Raised : Fg);
        }
    }

    static Control kv(string k, TextBlock v) => Row(new TextBlock { Text = k, FontSize = 13, Foreground = B(Dim) }, v);
    static Border line() => new() { Height = 1, Background = B(Raised), Margin = new Thickness(0, 6) };

    static Side side(string game, string from, Color accent)
    {
        var s = new Side();
        s.From.Text = from;
        s.Card = new Border
        {
            Background = B(Surface),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18, 12),
            BorderBrush = B(accent),
            BorderThickness = new Thickness(0, 3, 0, 0),
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = game, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = B(accent), HorizontalAlignment = HorizontalAlignment.Center },
                    s.Count, s.Caption, s.From, line(),
                    kv("成績", s.Scores), kv("收藏夾", s.Collections), kv("skin", s.Skins), line(),
                    s.Space,
                }
            }
        };
        return s;
    }

    static string cols(int added, int updated) => $"新增 {added} · 更新 {updated}";

    FirstSyncPreview? started;
    DateTime startedAt;
    long freeBefore;

    /// <summary>Free space over the drives of both games, each drive once.</summary>
    long freeSpace() => new[] { config.StableDir, config.LazerDir }.Select(d => new DriveInfo(d)).DistinctBy(d => d.Name).Sum(d => d.AvailableFreeSpace);

    Control firstSync(out Action tick)
    {
        string pair = config.Paths.PairId;
        var heading = title();
        var subtitle = sub();
        var bar = new ProgressBar { Height = 4, MinHeight = 4, Maximum = 1, Foreground = B(Pink), Background = B(Raised) };
        var stable = side("osu!stable", "來自 lazer", Blue);
        var lazer = side("osu!lazer", "來自 stable", Pink);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,50,*") };
        var arrows = new TextBlock { Text = "⇄", FontSize = 26, Foreground = B(Dim), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(arrows, 1);
        Grid.SetColumn(lazer.Card, 2);
        grid.Children.Add(stable.Card);
        grid.Children.Add(arrows);
        grid.Children.Add(lazer.Card);

        var info = new DockPanel
        {
            Children =
            {
                new Border
                {
                    Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = B(Dim), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 7, 0),
                    Child = new TextBlock { Text = "i", FontSize = 10, FontWeight = FontWeight.Bold, Foreground = B(Look.Background), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                },
                Muted("兩邊在同一顆硬碟，工具會用硬連結節省空間：像圖譜裡的 mp3，stable 和 lazer 兩個位置會指向同一個 mp3，而不是各自存一份。", 11),
            }
        };
        DockPanel.SetDock(info.Children[0], Dock.Left);
        var warning = sub();
        var back = new Button { Content = "‹ 改資料夾", FontSize = 13, Background = Brushes.Transparent, Foreground = B(Dim), Padding = new Thickness(0, 4), VerticalAlignment = VerticalAlignment.Center };
        back.Click += (_, _) => showFolders();
        var start = big("開始同步");
        void go(FirstSyncPreview f)
        {
            started = f;
            startedAt = DateTime.UtcNow;
            freeBefore = freeSpace();
            service.ConfirmFirstSync();
            show(3, progress(out var t), t);
        }
        start.Click += (_, _) =>
        {
            if (service.FirstSync is not { } f || f.PairId != pair) return;
            if (!f.Fits)
            {
                service.RecountFirstSync(); // after the user freed space
                return;
            }
            if (f.SkinConflicts is not { Count: > 0 } skins) go(f);
            // Picks go in before the confirmation, so the first pass already applies them.
            else show(2, SkinChooser.Build(skins, picks => { service.ChooseSkins(picks); go(f); }, () => go(f)));
        };

        tick = () =>
        {
            var f = service.FirstSync;
            bool counting = f?.PairId != pair;
            bar.IsVisible = counting;
            info.IsVisible = !counting && f!.CanLink;
            // Skins only lazer has stay there (the user's choice), so stable gains none on the first sync.
            stable.Set(f?.ToStable.ToString("N0") ?? "", f?.ScoresToStable is { } a ? $"+{a:N0} 筆" : "", f?.Collections is { } c ? cols(c.StableNew, c.StableUpdated) : "", "—", counting);
            lazer.Set(f?.ToLazer.ToString("N0") ?? "", f?.ScoresToLazer is { } b ? $"+{b:N0} 筆" : "", f?.Collections is { } d ? cols(d.LazerNew, d.LazerUpdated) : "", $"+{f?.SkinsToLazer ?? 0} 個", counting);
            warning.Foreground = B(Dim);
            if (counting)
            {
                heading.Text = "清點兩邊的圖譜…";
                bar.Value = service.Counting ?? 0;
                subtitle.Text = $"正在比對 osu!stable 和 osu!lazer 各缺哪些圖譜 · {bar.Value:P0}";
                stable.Space.Text = lazer.Space.Text = " ";
                warning.Text = "同步時先不要開啟 osu!，以免資料不完整。";
                if (service.Stopped) (warning.Text, warning.Foreground) = (service.Status ?? "", B(Red));
                start.IsEnabled = false;
                start.Content = "開始同步";
                return;
            }

            heading.Text = "準備好了";
            subtitle.Text = $"按下「開始同步」後，會把 lazer 的 {f!.ToStable:N0} 個圖譜加進 stable、stable 的 {f.ToLazer:N0} 個加進 lazer，再把兩邊的成績、收藏夾和 skin 互相補齊。";
            const long headroom = 1L << 30;
            string space(long bytes, long free) => f.CanLink ? $"大小 {MainWindow.gb(bytes)} · 硬碟剩 {MainWindow.gb(free)}" : $"需要 {MainWindow.gb(bytes)} · 剩 {MainWindow.gb(free)}";
            stable.Space.Text = space(f.BytesToStable, f.FreeStable);
            lazer.Space.Text = space(f.BytesToLazer, f.FreeLazer);
            stable.Space.Foreground = B(f.CanLink || f.BytesToStable + headroom <= f.FreeStable ? Dim : Red);
            lazer.Space.Foreground = B(f.CanLink || f.BytesToLazer + headroom <= f.FreeLazer ? Dim : Red);
            bool running = service.Games.Lazer || service.Games.Stable;
            if (!f.Fits) (warning.Text, warning.Foreground) = ("空間不夠：請先清出空間再按「重新計算」，或把兩個遊戲放在同一顆硬碟。", B(Red));
            else warning.Text = "同步時先不要開啟 osu!，以免資料不完整。";
            start.IsEnabled = !running || !f.Fits;
            start.Content = !f.Fits ? "重新計算" : running ? "請先關閉 osu!" : "開始同步";
        };

        return new DockPanel
        {
            Children =
            {
                bottom(new Panel { Margin = new Thickness(0, 6, 0, 0), Children = { back, start } }),
                new StackPanel
                {
                    Spacing = 12,
                    Children = { heading, subtitle, bar, grid, new StackPanel { Spacing = 8, Children = { info, warning } } },
                }
            }
        };
    }

    // ---- 4. progress ----

    Control progress(out Action tick)
    {
        var heading = title("同步中…");
        var percent = new TextBlock { FontSize = 44, FontWeight = FontWeight.Bold, Foreground = B(Pink), HorizontalAlignment = HorizontalAlignment.Center };
        var bar = new ProgressBar { Height = 10, MinHeight = 10, Maximum = 1, Foreground = B(Pink), Background = B(Raised), CornerRadius = new CornerRadius(5) };
        var step = sub();
        var eta = sub();
        var leave = big("在背景繼續", false);
        leave.Click += (_, _) => Close();
        // shortcut: a lazer import took ~100x a stable link here (3,757 links 9 s, 32 imports 9 s); copying across drives makes the stable side slower, weigh by bytes if that matters.
        const int lazerWeight = 100;
        int total = started!.ToStable + started.ToLazer * lazerWeight, toStable = 0, toLazer = 0;

        tick = () =>
        {
            if (service.Progress is { } p)
            {
                bool intoStable = p.What.StartsWith("lazer → stable");
                if (intoStable) toStable = p.Done;
                else (toStable, toLazer) = (started.ToStable, p.Done);
                step.Text = intoStable ? $"正在把圖譜加進 osu!stable · {p.Done:N0} / {p.Total:N0}" : $"正在把圖譜匯入 osu!lazer · {p.Done:N0} / {p.Total:N0}";
            }
            else step.Text = toStable + toLazer > 0 ? "正在同步成績和收藏夾…" : "準備中…";

            double done = total == 0 ? 0 : Math.Min(1, (toStable + toLazer * lazerWeight) / (double)total);
            bar.Value = done;
            percent.Text = $"{done:P0}";
            var elapsed = DateTime.UtcNow - startedAt;
            eta.Text = done > 0 && done < 1 && elapsed.TotalSeconds > 5 ? $"大約還要 {duration(elapsed * ((1 - done) / done))}" : "";
            heading.Text = "同步中…";
            step.Foreground = B(Dim);
            if (service.Stopped)
            {
                heading.Text = "同步暫停了";
                (step.Text, step.Foreground) = (service.Status ?? "", B(Red));
                eta.Text = "";
            }
        };

        return new DockPanel
        {
            Children =
            {
                bottom(new Border { Margin = new Thickness(0, 10, 0, 0), Child = leave }),
                new StackPanel
                {
                    Spacing = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { heading, percent, bar, step, eta, new Border { Height = 6 }, sub("請先不要開啟 osu!。關掉這個視窗也會在背景繼續，完成時會通知你。") },
                }
            }
        };
    }

    static string duration(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Max(1, (int)t.TotalSeconds)} 秒" : $"{(int)t.TotalMinutes} 分 {t.Seconds} 秒";

    // ---- 5. done ----

    void onSynced(SyncReport rep) => Dispatcher.UIThread.Post(() =>
    {
        // Page 3 too: with nothing to confirm (or a pair synced before) the pass runs without the start button.
        if (page is 2 or 3) show(4, done(rep));
    });

    static Border result(string game, Color accent, string maps, string scores, string collections, string skins) => new()
    {
        Background = B(Surface),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(18, 12),
        BorderBrush = B(accent),
        BorderThickness = new Thickness(0, 3, 0, 0),
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = game, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = B(accent), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) },
                kv("圖譜", new TextBlock { Text = maps, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }),
                kv("成績", new TextBlock { Text = scores, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }),
                kv("收藏夾", new TextBlock { Text = collections, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }),
                kv("skin", new TextBlock { Text = skins, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }),
            }
        }
    };

    Control done(SyncReport rep)
    {
        var check = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(32), HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x30, Green.R, Green.G, Green.B)),
            Child = new TextBlock { Text = "✓", FontSize = 34, Foreground = B(Green), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var stack = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { check } };
        bool changed = rep.SetsLinked + rep.SetsFed + rep.SetsImported + rep.ScoresAdded + rep.ScoresImported + rep.SkinsChanged > 0 || rep.Collections is { LazerChanged: true } or { StableChanged: true };
        if (!changed && rep.Notices.Count == 0)
        {
            stack.Children.Add(title("兩邊已經同步好了"));
            stack.Children.Add(sub("osu!stable 和 osu!lazer 的圖譜、成績和收藏夾都一樣，不用再加任何東西。"));
        }
        else
        {
            stack.Children.Add(title("同步完成"));
            if (started != null)
            {
                long used = freeBefore - freeSpace();
                stack.Children.Add(sub($"花了 {duration(DateTime.UtcNow - startedAt)}，" + (used < 50 << 20 ? "幾乎沒有多用空間" : $"多用了 {MainWindow.gb(used)} 空間")));
            }
            var c = rep.Collections;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,20,*"), Margin = new Thickness(0, 4, 0, 0) };
            var l = result("osu!stable", Blue, $"+{rep.SetsLinked + rep.SetsFed:N0}", $"+{rep.ScoresAdded:N0} 筆", c == null ? "—" : cols(c.StableNew, c.StableUpdated), $"{rep.SkinsToStable} 個有變動");
            var r = result("osu!lazer", Pink, $"+{rep.SetsImported:N0}", $"+{rep.ScoresImported:N0} 筆", c == null ? "—" : cols(c.LazerNew, c.LazerUpdated), $"{rep.SkinsToLazer} 個有變動");
            Grid.SetColumn(r, 2);
            grid.Children.Add(l);
            grid.Children.Add(r);
            stack.Children.Add(grid);
            foreach (string n in rep.Notices)
            {
                var t = sub(n);
                t.Foreground = B(Yellow);
                stack.Children.Add(t);
            }
        }
        stack.Children.Add(new Border { Height = 4 });
        stack.Children.Add(sub("之後 osu-sync 會在背景自動同步，要看狀態點系統匣的圖示。"));

        var finish = big("完成");
        finish.Click += (_, _) =>
        {
            Finished = true;
            Close();
        };
        return new DockPanel { Children = { bottom(new Border { Margin = new Thickness(0, 10, 0, 0), Child = finish }), stack } };
    }
}
