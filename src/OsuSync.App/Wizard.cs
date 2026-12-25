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
    readonly Action? relocalize;
    readonly TransitioningContentControl stage = new() { PageTransition = new CrossFade(TimeSpan.FromMilliseconds(250)) };
    readonly StackPanel dots = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 18) };
    int page;
    Action update = () => { };

    /// <summary>The user went through to the last page and pressed 完成.</summary>
    public bool Finished { get; private set; }

    /// <param name="relocalize">Relabels the rest of the app (the tray) after the language changed.</param>
    public Wizard(AppConfig config, SyncService service, Action? relocalize = null)
    {
        this.config = config;
        this.service = service;
        this.relocalize = relocalize;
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

    /// <summary>Waits for "Next", so there is time to pick a language.</summary>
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

        var panel = new Panel { Children = { bg } };
        void build() // again after a pick, in the new language; the triangles keep drifting
        {
            if (panel.Children.Count > 1) panel.Children.RemoveAt(1);
            FontFamily = Font;
            var picker = LanguagePicker(config, () =>
            {
                relocalize?.Invoke();
                build();
            });
            picker.HorizontalAlignment = HorizontalAlignment.Center;
            var next = big(L.T("下一步", "下一步", "Next"));
            next.Click += (_, _) => showFolders();
            // Same padding and margin as the other pages, so the button sits where theirs do.
            panel.Children.Add(new DockPanel { Margin = new Thickness(36, 28, 36, 8), Children = { bottom(new Border { Margin = new Thickness(0, 10, 0, 0), Child = next }), new StackPanel
            {
                Spacing = 14,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new Image { Source = App.drawIcon(false), Width = 88, Height = 88, HorizontalAlignment = HorizontalAlignment.Center },
                    title(L.T("歡迎使用 osu-sync", "欢迎使用 osu-sync", "Welcome to osu-sync")),
                    sub(L.T("讓 osu!stable 和 osu!lazer 共用圖譜、成績和收藏夾", "让 osu!stable 和 osu!lazer 共用谱面、成绩和收藏夹", "Let osu!stable and osu!lazer share maps, scores and collections")),
                    new Border { Height = 4 },
                    picker,
                }
            } } });
        }
        build();
        return panel;
    }

    // ---- 2. folders ----

    static bool lazerOk(string dir) => File.Exists(Path.Combine(dir, "client.realm"));
    static bool stableOk(string dir) => File.Exists(Path.Combine(dir, "osu!.db"));

    void showFolders() => show(1, folders(out var tick), tick);

    Control folders(out Action tick)
    {
        string lazer = config.LazerDir, stable = config.StableDir;
        bool lazerPicked = false, stablePicked = false; // chosen by the user: no longer filled in from a running game
        var next = big(L.T("下一步", "下一步", "Next"));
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
                        title(L.T("你的 osu! 在哪裡？", "你的 osu! 在哪里？", "Where is your osu!?")),
                        sub(L.T("已自動找到的會直接填好。找不到的話，打開那個遊戲，這裡會自動填入。", "已自动找到的会直接填好。找不到的话，打开那个游戏，这里会自动填入。", "Folders found automatically are filled in already. If one isn't found, open that game and it's filled in here.")),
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
        var browse = Btn(L.T("瀏覽…", "浏览…", "Browse…"));
        browse.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T($"選擇 {game} 的資料夾", $"选择 {game} 的文件夹", $"Choose the {game} folder") });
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
            pill.Content = Pill(ok ? L.T("已找到", "已找到", "Found") : L.T("等待遊戲開啟…", "等待游戏打开…", "Waiting for the game…"), c);
            path.Text = ok ? dir : byUser ? L.T($"這個資料夾裡沒有 {game} 的資料：{dir}", $"这个文件夹里没有 {game} 的数据：{dir}", $"No {game} data in this folder: {dir}") : L.T($"打開 {game}，或按「瀏覽…」自己選", $"打开 {game}，或按“浏览…”自己选", $"Open {game}, or pick it with Browse…");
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
            Caption.Text = counting ? L.T("計算中", "计算中", "counting") : L.T("個圖譜會加進來", "个谱面会加进来", "maps will be added");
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
                    kv(L.T("成績", "成绩", "Scores"), s.Scores), kv(L.T("收藏夾", "收藏夹", "Collections"), s.Collections), kv("skin", s.Skins), line(),
                    s.Space,
                }
            }
        };
        return s;
    }

    static string cols(int added, int updated) => L.T($"新增 {added} · 更新 {updated}", $"添加 {added} · 更新 {updated}", $"{added} new · {updated} updated");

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
        var stable = side("osu!stable", L.T("來自 lazer", "来自 lazer", "from lazer"), Blue);
        var lazer = side("osu!lazer", L.T("來自 stable", "来自 stable", "from stable"), Pink);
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
                Muted(L.T("兩邊在同一顆硬碟，工具會用硬連結節省空間：像圖譜裡的 mp3，stable 和 lazer 兩個位置會指向同一個 mp3，而不是各自存一份。", "两边在同一个硬盘，工具会用硬链接节省空间：像谱面里的 mp3，stable 和 lazer 两个位置会指向同一个 mp3，而不是各自存一份。", "Both games are on the same drive, so the tool saves space with hard links: a map's mp3, for example, is one file that both stable and lazer point to, not two copies."), 11),
            }
        };
        DockPanel.SetDock(info.Children[0], Dock.Left);
        var warning = sub();
        var back = new Button { Content = L.T("‹ 改資料夾", "‹ 改文件夹", "‹ Change folders"), FontSize = 13, Background = Brushes.Transparent, Foreground = B(Dim), Padding = new Thickness(0, 4), VerticalAlignment = VerticalAlignment.Center };
        back.Click += (_, _) => showFolders();
        var start = big(L.T("開始同步", "开始同步", "Start sync"));
        FirstSyncPreview? shown = null;
        Action? render = null;
        var picks = SyncPicker(() => render?.Invoke());
        var picksRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { new TextBlock { Text = L.T("要同步：", "要同步：", "Sync:"), FontSize = 13, Foreground = B(Dim), VerticalAlignment = VerticalAlignment.Center }, picks.Panel },
        };
        void go(FirstSyncPreview f)
        {
            config.Sync = f.Items;
            config.Save();
            started = f;
            startedAt = DateTime.UtcNow;
            freeBefore = freeSpace();
            service.ConfirmFirstSync();
            show(3, progress(out var t), t);
        }
        start.Click += (_, _) =>
        {
            if (service.FirstSync?.For(picks.Get()) is not { } f || f.PairId != pair) return;
            if (!f.Fits)
            {
                service.RecountFirstSync(); // after the user freed space
                return;
            }
            if (f.SkinConflicts is not { Count: > 0 } skins) go(f);
            // Picks go in before the confirmation, so the first pass already applies them.
            else show(2, SkinChooser.Build(skins, picks => { service.ChooseSkins(picks); go(f); }, () => go(f)));
        };

        render = () =>
        {
            var all = service.FirstSync;
            bool counting = all?.PairId != pair;
            if (!counting && all != shown) // a new count: start from the saved choice
            {
                shown = all;
                picks.Set(all!.Items);
            }
            var f = all?.For(picks.Get());
            var on = f?.Items ?? SyncItems.All;
            string pick(SyncItems item, string text) => on.HasFlag(item) ? text : "—";
            bar.IsVisible = subtitle.IsVisible = counting;
            picksRow.IsVisible = !counting; // in the subtitle's place: the page has no room for both
            info.IsVisible = !counting && f!.CanLink && on.HasFlag(SyncItems.Beatmaps);
            // Skins only lazer has stay there (the user's choice), so stable gains none on the first sync.
            stable.Set(pick(SyncItems.Beatmaps, f?.ToStable.ToString("N0") ?? ""), pick(SyncItems.Scores, f?.ScoresToStable is { } a ? L.T($"+{a:N0} 筆", $"+{a:N0} 条", $"+{a:N0}") : ""),
                       pick(SyncItems.Collections, f?.Collections is { } c ? cols(c.StableNew, c.StableUpdated) : ""), "—", counting);
            lazer.Set(pick(SyncItems.Beatmaps, f?.ToLazer.ToString("N0") ?? ""), pick(SyncItems.Scores, f?.ScoresToLazer is { } b ? L.T($"+{b:N0} 筆", $"+{b:N0} 条", $"+{b:N0}") : ""),
                      pick(SyncItems.Collections, f?.Collections is { } d ? cols(d.LazerNew, d.LazerUpdated) : ""), pick(SyncItems.Skins, L.T($"+{f?.SkinsToLazer ?? 0} 個", $"+{f?.SkinsToLazer ?? 0} 个", $"+{f?.SkinsToLazer ?? 0}")), counting);
            warning.Foreground = B(Dim);
            if (counting || f == null)
            {
                heading.Text = L.T("清點兩邊的圖譜…", "清点两边的谱面…", "Counting maps on both sides…");
                bar.Value = service.Counting ?? 0;
                subtitle.Text = L.T($"正在比對 osu!stable 和 osu!lazer 各缺哪些圖譜 · {bar.Value:P0}", $"正在比对 osu!stable 和 osu!lazer 各缺哪些谱面 · {bar.Value:P0}", $"Finding which maps osu!stable and osu!lazer each lack · {bar.Value:P0}");
                stable.Space.Text = lazer.Space.Text = " ";
                warning.Text = L.T("同步時先不要開啟 osu!，以免資料不完整。", "同步时先不要打开 osu!，以免数据不完整。", "Don't open osu! while syncing, so no data is lost.");
                if (service.Stopped) (warning.Text, warning.Foreground) = (service.Status ?? "", B(Red));
                start.IsEnabled = false;
                start.Content = L.T("開始同步", "开始同步", "Start sync");
                return;
            }

            heading.Text = L.T("準備好了", "准备好了", "Ready");
            const long headroom = 1L << 30;
            string space(long bytes, long free) => f.CanLink ? L.T($"大小 {MainWindow.gb(bytes)} · 硬碟剩 {MainWindow.gb(free)}", $"大小 {MainWindow.gb(bytes)} · 硬盘剩 {MainWindow.gb(free)}", $"size {MainWindow.gb(bytes)} · {MainWindow.gb(free)} free") : L.T($"需要 {MainWindow.gb(bytes)} · 剩 {MainWindow.gb(free)}", $"需要 {MainWindow.gb(bytes)} · 剩 {MainWindow.gb(free)}", $"needs {MainWindow.gb(bytes)} · {MainWindow.gb(free)} free");
            stable.Space.Text = pick(SyncItems.Beatmaps, space(f.BytesToStable, f.FreeStable));
            lazer.Space.Text = pick(SyncItems.Beatmaps, space(f.BytesToLazer, f.FreeLazer));
            stable.Space.Foreground = B(f.CanLink || f.BytesToStable + headroom <= f.FreeStable ? Dim : Red);
            lazer.Space.Foreground = B(f.CanLink || f.BytesToLazer + headroom <= f.FreeLazer ? Dim : Red);
            bool running = service.Games.Lazer || service.Games.Stable;
            if (!f.Fits) (warning.Text, warning.Foreground) = (L.T("空間不夠：請先清出空間再按「重新計算」，或把兩個遊戲放在同一顆硬碟。", "空间不够：请先清出空间再按“重新计算”，或把两个游戏放在同一个硬盘。", "Not enough space: free some up and press Recount, or put both games on the same drive."), B(Red));
            else warning.Text = L.T("同步時先不要開啟 osu!，以免資料不完整。", "同步时先不要打开 osu!，以免数据不完整。", "Don't open osu! while syncing, so no data is lost.");
            start.IsEnabled = !running || !f.Fits;
            start.Content = !f.Fits ? L.T("重新計算", "重新计算", "Recount") : running ? L.T("請先關閉 osu!", "请先关闭 osu!", "Close osu! first") : L.T("開始同步", "开始同步", "Start sync");
        };
        tick = render;

        return new DockPanel
        {
            Children =
            {
                bottom(new Panel { Margin = new Thickness(0, 6, 0, 0), Children = { back, start } }),
                new StackPanel
                {
                    Spacing = 12,
                    Children = { heading, subtitle, picksRow, bar, grid, new StackPanel { Spacing = 8, Children = { info, warning } } },
                }
            }
        };
    }

    // ---- 4. progress ----

    Control progress(out Action tick)
    {
        var heading = title(L.T("同步中…", "同步中…", "Syncing…"));
        var percent = new TextBlock { FontSize = 44, FontWeight = FontWeight.Bold, Foreground = B(Pink), HorizontalAlignment = HorizontalAlignment.Center };
        var bar = new ProgressBar { Height = 10, MinHeight = 10, Maximum = 1, Foreground = B(Pink), Background = B(Raised), CornerRadius = new CornerRadius(5) };
        var step = sub();
        var eta = sub();
        var leave = big(L.T("在背景繼續", "在后台继续", "Continue in background"), false);
        leave.Click += (_, _) => Close();
        var pause = big(L.T("暫停", "暂停", "Pause"), false);
        pause.Click += (_, _) =>
        {
            if (service.Syncing) service.Pause();
            else service.Resume();
            update();
        };
        DateTime? pausedAt = null;
        var note = sub(L.T("請先不要開啟 osu!。關掉這個視窗也會在背景繼續，完成時會通知你。", "请先不要打开 osu!。关掉这个窗口也会在后台继续，完成时会通知你。", "Please don't open osu! yet. Closing this window keeps the sync going in the background; you'll be notified when it's done."));
        // shortcut: a lazer import took ~100x a stable link here (3,757 links 9 s, 32 imports 9 s); copying across drives makes the stable side slower, weigh by bytes if that matters.
        const int lazerWeight = 100;
        int total = started!.ToStable + started.ToLazer * lazerWeight, toStable = 0, toLazer = 0;

        tick = () =>
        {
            pause.Content = service.Paused ? L.T("繼續", "继续", "Resume") : L.T("暫停", "暂停", "Pause");
            pause.IsEnabled = service.Paused != service.Syncing; // not while finishing the item at hand, nor before the pass starts
            leave.IsVisible = note.IsVisible = !service.Paused;
            if (service.Paused)
            {
                pausedAt ??= DateTime.UtcNow;
                heading.Text = service.Syncing ? L.T("正在暫停…", "正在暂停…", "Pausing…") : L.T("同步暫停了", "同步暂停了", "Sync paused");
                step.Text = service.Syncing ? L.T("先完成手上這一項", "先完成手上这一项", "Finishing the current item") : L.T("已經同步的會留著，按「繼續」接著同步剩下的", "已经同步的会留着，按“继续”接着同步剩下的", "What was synced stays. Press Resume to sync the rest");
                eta.Text = "";
                return;
            }
            if (pausedAt is { } since) // the wait doesn't count as time spent
            {
                startedAt += DateTime.UtcNow - since;
                pausedAt = null;
            }
            if (service.Progress is { } p)
            {
                bool intoStable = p.What.StartsWith("lazer → stable");
                // Counted from the end: after a pause the pass only counts the sets that were left.
                if (intoStable) toStable = Math.Max(0, started.ToStable - (p.Total - p.Done));
                else (toStable, toLazer) = (started.ToStable, Math.Max(0, started.ToLazer - (p.Total - p.Done)));
                step.Text = intoStable ? L.T($"正在把圖譜加進 osu!stable · {p.Done:N0} / {p.Total:N0}", $"正在把谱面加进 osu!stable · {p.Done:N0} / {p.Total:N0}", $"Adding maps to osu!stable · {p.Done:N0} / {p.Total:N0}") : L.T($"正在把圖譜匯入 osu!lazer · {p.Done:N0} / {p.Total:N0}", $"正在把谱面导入 osu!lazer · {p.Done:N0} / {p.Total:N0}", $"Importing maps into osu!lazer · {p.Done:N0} / {p.Total:N0}");
            }
            else step.Text = toStable + toLazer > 0 ? L.T("正在同步成績和收藏夾…", "正在同步成绩和收藏夹…", "Syncing scores and collections…") : L.T("準備中…", "准备中…", "Getting ready…");

            double done = total == 0 ? 0 : Math.Min(1, (toStable + toLazer * lazerWeight) / (double)total);
            bar.Value = done;
            percent.Text = $"{done:P0}";
            var elapsed = DateTime.UtcNow - startedAt;
            eta.Text = done > 0 && done < 1 && elapsed.TotalSeconds > 5 ? L.T($"大約還要 {duration(elapsed * ((1 - done) / done))}", $"大约还要 {duration(elapsed * ((1 - done) / done))}", $"About {duration(elapsed * ((1 - done) / done))} left") : "";
            heading.Text = L.T("同步中…", "同步中…", "Syncing…");
            step.Foreground = B(Dim);
            if (service.Stopped)
            {
                heading.Text = L.T("同步暫停了", "同步暂停了", "Sync paused");
                (step.Text, step.Foreground) = (service.Status ?? "", B(Red));
                eta.Text = "";
            }
        };

        return new DockPanel
        {
            Children =
            {
                bottom(new Border { Margin = new Thickness(0, 10, 0, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, Children = { pause, leave } } }),
                new StackPanel
                {
                    Spacing = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { heading, percent, bar, step, eta, new Border { Height = 6 }, note },
                }
            }
        };
    }

    internal static string duration(TimeSpan t) => t.TotalSeconds < 60 ? L.T($"{Math.Max(1, (int)t.TotalSeconds)} 秒", $"{Math.Max(1, (int)t.TotalSeconds)} 秒", $"{Math.Max(1, (int)t.TotalSeconds)} s") : L.T($"{(int)t.TotalMinutes} 分 {t.Seconds} 秒", $"{(int)t.TotalMinutes} 分 {t.Seconds} 秒", $"{(int)t.TotalMinutes} min {t.Seconds} s");

    // ---- 5. done ----

    SyncReport? soFar;

    void onSynced(SyncReport rep) => Dispatcher.UIThread.Post(() =>
    {
        if (soFar != null) rep.Include(soFar);
        soFar = rep;
        if (rep.Paused) return; // still on the progress page; the result comes once the rest is done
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
                kv(L.T("圖譜", "谱面", "Maps"), new TextBlock { Text = maps, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }),
                kv(L.T("成績", "成绩", "Scores"), new TextBlock { Text = scores, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }),
                kv(L.T("收藏夾", "收藏夹", "Collections"), new TextBlock { Text = collections, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }),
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
            stack.Children.Add(title(L.T("兩邊已經同步好了", "两边已经同步好了", "Already in sync")));
            stack.Children.Add(sub(L.T("osu!stable 和 osu!lazer 的圖譜、成績和收藏夾都一樣，不用再加任何東西。", "osu!stable 和 osu!lazer 的谱面、成绩和收藏夹都一样，不用再加任何东西。", "osu!stable and osu!lazer have the same maps, scores and collections; nothing to add.")));
        }
        else
        {
            stack.Children.Add(title(L.T("同步完成", "同步完成", "Sync complete")));
            if (started != null)
            {
                long used = freeBefore - freeSpace();
                stack.Children.Add(sub(L.T($"花了 {duration(DateTime.UtcNow - startedAt)}，", $"花了 {duration(DateTime.UtcNow - startedAt)}，", $"Took {duration(DateTime.UtcNow - startedAt)}, ") + (used < 50 << 20 ? L.T("幾乎沒有多用空間", "几乎没有多用空间", "using almost no extra space") : L.T($"多用了 {MainWindow.gb(used)} 空間", $"多用了 {MainWindow.gb(used)} 空间", $"using {MainWindow.gb(used)} more space"))));
            }
            var c = rep.Collections;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,20,*"), Margin = new Thickness(0, 4, 0, 0) };
            var l = result("osu!stable", Blue, $"+{rep.SetsLinked + rep.SetsFed:N0}", L.T($"+{rep.ScoresAdded:N0} 筆", $"+{rep.ScoresAdded:N0} 条", $"+{rep.ScoresAdded:N0}"), c == null ? "—" : cols(c.StableNew, c.StableUpdated), L.T($"{rep.SkinsToStable} 個有變動", $"{rep.SkinsToStable} 个有变动", $"{rep.SkinsToStable} changed"));
            var r = result("osu!lazer", Pink, $"+{rep.SetsImported:N0}", L.T($"+{rep.ScoresImported:N0} 筆", $"+{rep.ScoresImported:N0} 条", $"+{rep.ScoresImported:N0}"), c == null ? "—" : cols(c.LazerNew, c.LazerUpdated), L.T($"{rep.SkinsToLazer} 個有變動", $"{rep.SkinsToLazer} 个有变动", $"{rep.SkinsToLazer} changed"));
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
        stack.Children.Add(sub(L.T("之後 osu-sync 會在背景自動同步，要看狀態點系統匣的圖示。", "之后 osu-sync 会在后台自动同步，要看状态点系统托盘的图标。", "From now on osu-sync syncs in the background; click the tray icon to see its status.")));

        // Same switch as in Settings; it is already on from the first launch, so this is where the user can say no.
        var autostart = new CheckBox { Content = L.T("登入時自動啟動（縮小到系統匣）", "登录时自动启动（最小化到系统托盘）", "Start at login (minimized to the tray)"), HorizontalAlignment = HorizontalAlignment.Center };
        try { autostart.IsChecked = Autostart.Enabled; } catch (Exception) { autostart.IsChecked = false; }
        var autostartError = sub("");
        (autostartError.Foreground, autostartError.IsVisible) = (B(Red), false);
        autostart.IsCheckedChanged += (_, _) =>
        {
            try { Autostart.Enabled = autostart.IsChecked == true; autostartError.IsVisible = false; }
            catch (Exception e) { (autostartError.Text, autostartError.IsVisible) = (L.T($"無法變更自動啟動：{e.Message}", $"无法变更自动启动：{e.Message}", $"Couldn't change autostart: {e.Message}"), true); }
        };

        var finish = big(L.T("完成", "完成", "Done"));
        finish.Click += (_, _) =>
        {
            Finished = true;
            Close();
        };
        return new DockPanel { Children = { bottom(new StackPanel { Spacing = 6, Margin = new Thickness(0, 10, 0, 0), Children = { autostartError, autostart, new Border { Height = 4 }, finish } }), stack } };
    }
}
