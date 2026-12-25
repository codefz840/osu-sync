using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OsuSync.Core;
using static OsuSync.App.Look;
using Path = System.IO.Path;

namespace OsuSync.App;

public class MainWindow : Window
{
    /// <summary>An activity line split for display: "[lazer → stable] 新增：…" becomes a tag pill and the rest.</summary>
    record LogLine(string Time, string? Tag, string Text, bool Warn);

    readonly AppConfig config;
    readonly SyncService service;
    readonly Action? quit, relocalize;
    Action autofill = () => { };

    readonly TextBlock stateGlyph = new() { FontSize = 22, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border stateBadge = new() { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock status = new() { FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = B(Fg), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock detail = Muted();
    readonly TextBlock summary = Muted("", 12);
    readonly TextBlock gamesHint = Muted(L.T("分數和收藏夾會在遊戲關閉後同步", "分数和收藏夹会在游戏关闭后同步", "Scores and collections sync after the game closes"), 12);
    readonly ProgressBar progress = new() { IsVisible = false, Height = 4, MinHeight = 4, Maximum = 1, Foreground = B(Pink), Background = B(Raised), Margin = new Thickness(0, 6, 0, 0) };
    readonly Button syncNow = Btn(L.T("立即同步", "立即同步", "Sync now"));
    readonly (Ellipse Dot, TextBlock State) lazerChip = chipParts(), stableChip = chipParts();
    readonly ObservableCollection<LogLine> log = new();
    readonly ObservableCollection<TrashItem> trash = new();
    TabControl tabs = null!;

    public int Tab { get => tabs.SelectedIndex; set => tabs.SelectedIndex = value; }

    /// <param name="quit">Exits the whole app (not just this window); the button for it is there for desktops without a tray.</param>
    /// <param name="relocalize">Rebuilds the app's UI after the language changed.</param>
    public MainWindow(AppConfig config, SyncService service, Action? quit = null, Action? relocalize = null)
    {
        this.quit = quit;
        this.relocalize = relocalize;
        this.config = config;
        this.service = service;
        Title = "osu-sync";
        FontFamily = Font;
        Width = 820;
        Height = 640;
        MinWidth = 600;
        MinHeight = 460;
        Background = B(Look.Background);

        tabs = new TabControl
        {
            ItemsSource = new[]
            {
                tab(L.T("狀態", "状态", "Status"), statusTab()),
                tab(L.T("設定", "设置", "Settings"), settingsTab()),
                tab(L.T("回收區", "回收站", "Trash"), trashTab()),
            }
        };
        Content = new DockPanel
        {
            Margin = new Thickness(20, 14, 20, 16),
            Children = { dockTop(header()), tabs },
        };

        service.StatusChanged += onStatus;
        service.Synced += onSynced;
        service.FirstSyncChanged += onFirstSync;
        Closed += (_, _) =>
        {
            service.StatusChanged -= onStatus;
            service.Synced -= onSynced;
            service.FirstSyncChanged -= onFirstSync;
        };
        foreach (var (at, text) in ActivityLog.Recent(config.Paths.DataDir, 300)) log.Add(logLine(at, text));
        showStatus(service.Status ?? (config.Ready ? L.T("等待同步…", "等待同步…", "Waiting to sync…") : L.T("請先在「設定」確認 osu!lazer 和 osu!stable 的資料夾", "请先在“设置”确认 osu!lazer 和 osu!stable 的文件夹", "Please confirm the osu!lazer and osu!stable folders in Settings first")));
        updateFirstSync();
        updateGames();
        updateSkins();
        DispatcherTimer.Run(() =>
        {
            updateSyncButton();
            updateGames(); // the running-game chips double as the reason some things wait, and update live rather than per pass
            updateFirstSync();
            updateSkins();
            autofill();
            return true;
        }, TimeSpan.FromSeconds(1));
    }

    static TabItem tab(string name, Control content) => new()
    {
        Header = new TextBlock { Text = name, FontSize = 16 },
        Content = new Border { Margin = new Thickness(0, 10, 0, 0), Child = content },
    };

    static Control dockTop(Control c)
    {
        DockPanel.SetDock(c, Dock.Top);
        return c;
    }

    Control header()
    {
        var logo = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                new Image { Source = App.drawIcon(false), Width = 30, Height = 30 },
                new TextBlock { Text = "osu-sync", FontSize = 21, FontWeight = FontWeight.SemiBold, Foreground = B(Fg), VerticalAlignment = VerticalAlignment.Center },
            }
        };
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { chip("lazer", lazerChip), chip("stable", stableChip) } };
        var row = Row(logo, chips);
        row.Margin = new Thickness(0, 0, 0, 6);
        return row;
    }

    static (Ellipse, TextBlock) chipParts() => (new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { FontSize = 12, Foreground = B(Dim), VerticalAlignment = VerticalAlignment.Center });

    static Border chip(string game, (Ellipse Dot, TextBlock State) parts) => new()
    {
        Background = B(Surface),
        CornerRadius = new CornerRadius(99),
        Padding = new Thickness(12, 5),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children = { parts.Dot, new TextBlock { Text = $"osu!{game}", FontSize = 13, Foreground = B(Fg), VerticalAlignment = VerticalAlignment.Center }, parts.State },
        },
    };

    void updateGames()
    {
        var g = service.Games;
        foreach (var (parts, running) in new[] { (lazerChip, g.Lazer), (stableChip, g.Stable) })
        {
            parts.Dot.Fill = B(running ? Green : Raised);
            parts.State.Text = running ? L.T("執行中", "运行中", "running") : L.T("未執行", "未运行", "not running");
        }
        gamesHint.IsVisible = g.Lazer || g.Stable;
    }

    // ---- status ----

    Control statusTab()
    {
        syncNow.Click += (_, _) =>
        {
            if (service.Syncing) service.Pause();
            else service.Resume();
        };
        stateBadge.Child = stateGlyph;

        var text = new StackPanel { Spacing = 3, Margin = new Thickness(14, 0, 0, 0), Children = { status, detail, summary, gamesHint, progress } };
        summary.IsVisible = false;
        var main = new DockPanel();
        DockPanel.SetDock(stateBadge, Dock.Left);
        main.Children.Add(stateBadge);
        syncNow.Margin = new Thickness(12, 0, 0, 0);
        syncNow.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(syncNow, Dock.Right);
        main.Children.Add(syncNow);
        main.Children.Add(text);

        var top = new StackPanel { Spacing = 10, Children = { Card(main), firstSyncOffer(), skinOffer(), spaceOffer(), Heading(L.T($"動態　（保留 {ActivityLog.KeepDays} 天）", $"动态　（保留 {ActivityLog.KeepDays} 天）", $"Activity  (kept {ActivityLog.KeepDays} days)")) } };
        var list = new ItemsControl { ItemsSource = log, ItemTemplate = new FuncDataTemplate<LogLine>((l, _) => logRow(l)) };
        var empty = Muted(L.T("還沒有同步紀錄", "还没有同步记录", "No sync activity yet"));
        empty.Margin = new Thickness(0, 6);
        empty.IsVisible = log.Count == 0;
        log.CollectionChanged += (_, _) => empty.IsVisible = log.Count == 0;
        var card = Card(new Panel { Children = { empty, new ScrollViewer { Content = list } } });
        card.Margin = new Thickness(0, 6, 0, 0);
        card.Padding = new Thickness(14, 8);
        return Fill(top, card);
    }

    static Control logRow(LogLine l)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4) };
        var time = Muted(l.Time, 12);
        time.TextWrapping = TextWrapping.NoWrap;
        time.Width = 82;
        time.Margin = new Thickness(0, 1, 0, 0);
        DockPanel.SetDock(time, Dock.Left);
        row.Children.Add(time);
        string? tag = l.Tag ?? (l.Warn ? L.T("注意", "注意", "Warning") : null);
        if (tag != null)
        {
            var pill = Pill(tag, l.Warn ? Red : tag.StartsWith("lazer →") ? Pink : tag.StartsWith("stable →") ? Blue : Dim);
            pill.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(pill, Dock.Left);
            row.Children.Add(pill);
        }
        var text = Text(l.Text);
        if (l.Warn) text.Foreground = B(Red);
        row.Children.Add(text);
        return row;
    }

    static LogLine logLine(DateTime at, string text)
    {
        bool warn = text.StartsWith('⚠');
        if (warn) text = text.TrimStart('⚠', ' ');
        string? tag = null;
        if (text.StartsWith('[') && text.IndexOf(']') is > 1 and var end)
        {
            tag = text[1..end];
            text = text[(end + 1)..].TrimStart();
        }
        return new LogLine(at.ToString("MM/dd HH:mm"), tag, text, warn);
    }

    /// <summary>One button: pause while a pass runs, resume while paused, else sync now.</summary>
    void updateSyncButton()
    {
        syncNow.Content = service.Paused ? L.T("繼續", "继续", "Resume") : service.Syncing ? L.T("暫停", "暂停", "Pause") : L.T("立即同步", "立即同步", "Sync now");
        syncNow.IsEnabled = service.Counting == null && !(service.Paused && service.Syncing); // counting, or finishing the item at hand
    }

    void onStatus(string s) => Dispatcher.UIThread.Post(() => showStatus(s));

    /// <summary>The badge says at a glance what the sentence says: done, waiting, working, needs you, or stopped.</summary>
    void showStatus(string s)
    {
        var (glyph, color, text) =
            service.Stopped ? ("!", Red, s.TrimStart('⚠', ' ')) :
            service.Paused && !service.Syncing ? ("II", Yellow, s) :
            s.StartsWith('✔') ? ("✓", Green, s.TrimStart('✔', ' ')) :
            s.StartsWith('⏳') ? ("…", Yellow, s.TrimStart('⏳', ' ')) :
            service.FirstSync is { Review: false } || !config.Ready ? ("?", Pink, s) :
            s.StartsWith(L.T("同步中", "同步中", "Syncing")) || s.StartsWith(L.T("正在", "正在", "Counting")) ? ("↻", Pink, s) :
            ("•", Raised, s);
        updateSyncButton();
        stateGlyph.Text = glyph;
        stateBadge.Background = B(color);
        // A long sentence reads better as a short headline and the rest in small print.
        int cut = new[] { text.IndexOf('。'), text.IndexOf('：'), text.IndexOf(". "), text.IndexOf(": ") }.Where(i => i > 0).DefaultIfEmpty(-1).Min();
        status.Text = cut > 0 ? text[..cut] : text;
        detail.Text = cut > 0 ? text[(cut + 1)..].Trim() : "";
        detail.IsVisible = detail.Text.Length > 0;
        progress.IsVisible = service.Progress != null;
        if (service.Progress is { } p) progress.Value = (double)p.Done / p.Total;
    }

    void onSynced(SyncReport r) => Dispatcher.UIThread.Post(() =>
    {
        updateSkins();
        summary.Text = (r.LastChangeAt is { } at ? L.T($"最近變動：{at:MM/dd HH:mm}　{r.LastChange}\n", $"最近变动：{at:MM/dd HH:mm}　{r.LastChange}\n", $"Last change: {at:MM/dd HH:mm}  {r.LastChange}\n") : "") +
                       L.T($"連結省下的空間：{gb(r.TotalSavedBytes)}", $"链接省下的空间：{gb(r.TotalSavedBytes)}", $"Space saved by links: {gb(r.TotalSavedBytes)}");
        summary.IsVisible = true;
        var now = DateTime.Now;
        foreach (string e in r.Events) log.Insert(0, logLine(now, e));
        if (!config.SpaceScanDone && !scanning && !r.Paused) spacePanel.IsVisible = true;
        reloadTrash(); // offered once the first sync is through
        while (log.Count > 300) log.RemoveAt(log.Count - 1);
    });

    // ---- first sync ----

    readonly TextBlock firstTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) };
    readonly TextBlock firstText = Text();
    readonly Button firstGo = Btn("", accent: true), firstCancel = Btn(L.T("取消", "取消", "Cancel"));
    (WrapPanel Panel, Action<SyncItems> Set, Func<SyncItems> Get) firstPicks;
    FirstSyncPreview? firstShown;
    Border firstPanel = null!;

    Control firstSyncOffer()
    {
        firstPicks = SyncPicker(updateFirstSync);
        firstGo.Click += (_, _) =>
        {
            if (service.FirstSync?.For(firstPicks.Get()).Fits == false) service.RecountFirstSync();
            else applyPicks(firstPicks.Get());
        };
        firstCancel.Click += (_, _) => service.Review(null);
        firstPanel = Card(new StackPanel
        {
            Spacing = 10,
            Children = { firstTitle, firstPicks.Panel, firstText, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { firstGo, firstCancel } } },
        }, Pink);
        firstPanel.IsVisible = false;
        return firstPanel;
    }

    void applyPicks(SyncItems items)
    {
        config.Sync = items;
        config.Save();
        service.ConfirmFirstSync();
    }

    void onFirstSync() => Dispatcher.UIThread.Post(updateFirstSync);

    /// <summary>The first sync of a folder pair waits here: the counts, and a start button that needs both games closed.</summary>
    void updateFirstSync()
    {
        updateSyncToggles();
        var f = service.FirstSync;
        firstPanel.IsVisible = f != null;
        syncNow.IsVisible = f == null || f.Review; // it wouldn't start a first sync
        if (f == null) return;
        if (f != firstShown) // a new count: start from the proposed choice
        {
            firstShown = f;
            if (f.Review && f.For(f.Items).Nothing)
            {
                applyPicks(f.Items); // nothing to add: just turn them on
                return;
            }
            firstPicks.Set(f.Items);
        }
        var c = f.For(firstPicks.Get());
        bool maps = c.Items.HasFlag(SyncItems.Beatmaps);
        bool running = service.Games.Lazer || service.Games.Stable;
        firstTitle.Text = f.Review ? L.T("開啟同步項目", "开启同步项目", "Turn on sync items") : L.T("第一次同步", "第一次同步", "First sync");
        firstCancel.IsVisible = f.Review;
        firstText.Text = (maps ? L.T($"・lazer → stable：新增 {c.ToStable:N0} 個圖譜\n", $"・lazer → stable：添加 {c.ToStable:N0} 个谱面\n", $"• lazer → stable: add {c.ToStable:N0} maps\n") +
                                 L.T($"・stable → lazer：匯入 {c.ToLazer:N0} 個圖譜\n", $"・stable → lazer：导入 {c.ToLazer:N0} 个谱面\n", $"• stable → lazer: import {c.ToLazer:N0} maps\n") : "") +
                         (c.Items.HasFlag(SyncItems.Scores) ? L.T($"・成績：stable 加 {c.ScoresToStable:N0} 筆、lazer 加 {c.ScoresToLazer:N0} 筆\n", $"・成绩：stable 加 {c.ScoresToStable:N0} 条、lazer 加 {c.ScoresToLazer:N0} 条\n", $"• scores: {c.ScoresToStable:N0} to stable, {c.ScoresToLazer:N0} to lazer\n") : "") +
                         (c.Items.HasFlag(SyncItems.Collections) ? L.T("・收藏夾兩邊合併\n", "・收藏夹两边合并\n", "• merge collections on both sides\n") : "") +
                         (c.Items.HasFlag(SyncItems.Skins) ? L.T($"・skin：lazer 加 {c.SkinsToLazer:N0} 個\n", $"・skin：lazer 加 {c.SkinsToLazer:N0} 个\n", $"• skins: {c.SkinsToLazer:N0} to lazer\n") : "") +
                         (c.Items == SyncItems.None ? L.T("・沒有勾選任何項目，不會同步\n", "・没有勾选任何项目，不会同步\n", "• nothing is ticked, so nothing syncs\n") : "") +
                         (!maps ? "" : c.CanLink
                             ? L.T("・兩個遊戲在同一顆磁碟，用連結共用檔案，幾乎不佔額外空間\n", "・两个游戏在同一个磁盘，用链接共用文件，几乎不占额外空间\n", "• both games are on the same drive, so files are shared by links and take almost no extra space\n")
                             : L.T("・兩個遊戲不在同一顆磁碟（或磁碟不支援連結），檔案要複製一份：\n", "・两个游戏不在同一个磁盘（或磁盘不支持链接），文件要复制一份：\n", "• the games are on different drives (or the drive doesn't support links), so files are copied:\n") +
                               L.T($"　stable 那邊約需 {gb(c.BytesToStable)}（剩 {gb(c.FreeStable)}），lazer 那邊約需 {gb(c.BytesToLazer)}（剩 {gb(c.FreeLazer)}）\n", $"　stable 那边约需 {gb(c.BytesToStable)}（剩 {gb(c.FreeStable)}），lazer 那边约需 {gb(c.BytesToLazer)}（剩 {gb(c.FreeLazer)}）\n", $"  stable needs about {gb(c.BytesToStable)} ({gb(c.FreeStable)} free), lazer needs about {gb(c.BytesToLazer)} ({gb(c.FreeLazer)} free)\n")) +
                         (c.Fits
                             ? (c.ToStable + c.ToLazer >= SyncService.LargeSync ? L.T("\n數量較多，可能需要一段時間。", "\n数量较多，可能需要一段时间。", "\nThat's a lot, it may take a while.") : "\n") +
                               L.T("同步完成前請不要開啟 osu!lazer 和 osu!stable，以確保資料完整。", "同步完成前请不要打开 osu!lazer 和 osu!stable，以确保数据完整。", "Please don't open osu!lazer or osu!stable until the sync is done, so no data is lost.")
                             : L.T("\n空間不夠：請先清出空間後按「重新計算」，或把兩個遊戲放在同一顆磁碟，再到「設定」重新指定資料夾。", "\n空间不够：请先清出空间后按“重新计算”，或把两个游戏放在同一个磁盘，再到“设置”重新指定文件夹。", "\nNot enough space: free some up and press Recount, or put both games on the same drive and pick the folders again in Settings."));
        firstGo.IsEnabled = !running || !c.Fits;
        firstGo.Content = !c.Fits ? L.T("重新計算", "重新计算", "Recount") : running ? L.T("請先關閉 osu!lazer 和 osu!stable", "请先关闭 osu!lazer 和 osu!stable", "Close osu!lazer and osu!stable first") : L.T("開始同步", "开始同步", "Start sync");
    }

    // ---- skins that differ ----

    readonly TextBlock skinTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) };
    Border skinPanel = null!;

    Control skinOffer()
    {
        var choose = Btn(L.T("選擇…", "选择…", "Choose…"), accent: true);
        choose.Click += (_, _) => new SkinChooserWindow(service.SkinConflicts, service.ChooseSkins).ShowDialog(this);
        skinPanel = Card(new StackPanel
        {
            Spacing = 10,
            Children = { skinTitle, Text(L.T("這些 skin 在 stable 和 lazer 的內容不同，工具不知道哪邊才是你要的。選好之前它們先不同步。", "这些 skin 在 stable 和 lazer 的内容不同，工具不知道哪边才是你要的。选好之前它们先不同步。", "These skins differ between stable and lazer, and the tool can't tell which one you want. They don't sync until you choose.")), choose },
        }, Pink);
        skinPanel.IsVisible = false;
        return skinPanel;
    }

    void updateSkins()
    {
        int n = service.SkinConflicts.Count;
        skinPanel.IsVisible = n > 0 && service.FirstSync == null;
        skinTitle.Text = L.T($"有 {n} 個 skin 兩邊不一樣", $"有 {n} 个 skin 两边不一样", $"{n} skins differ between the two games");
    }

    // ---- free-space offer ----

    readonly TextBlock spaceText = Text();
    readonly StackPanel spaceButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    Border spacePanel = null!;
    readonly ProgressBar spaceBar = new() { IsVisible = false, Height = 4, MinHeight = 4, Maximum = 1, Foreground = B(Pink), Background = B(Raised) };
    CancellationTokenSource spaceStop = new();
    /// <summary>A scan or a freeing is running in the panel.</summary>
    bool scanning;

    /// <summary>
    /// One-time offer on the status page: stable's maps from before the tool may share files with lazer. Scan, show what it would
    /// free, and only link after the user confirms. New maps never need it (they're linked or deduplicated automatically).
    /// </summary>
    Control spaceOffer()
    {
        spacePanel = Card(new StackPanel { Spacing = 10, Children = { spaceText, spaceBar, spaceButtons } }, Pink);
        spacePanel.IsVisible = false;
        offerScan();
        return spacePanel;
    }

    void spaceStep(string text, params (string Label, Action Click)[] buttons)
    {
        spaceText.Text = text;
        spaceBar.IsVisible = false;
        spaceButtons.Children.Clear();
        foreach (var (label, click) in buttons)
        {
            var b = Btn(label, accent: spaceButtons.Children.Count == 0); // the first choice is the suggested one
            b.Click += (_, _) => click();
            spaceButtons.Children.Add(b);
        }
    }

    /// <summary>Starts a step with a progress bar, the time left and one button that stops it.</summary>
    IProgress<Dedupe.Step> spaceWork(string doing, string stop)
    {
        scanning = true;
        var cancel = spaceStop = new CancellationTokenSource();
        spaceStep(doing, (stop, cancel.Cancel));
        spaceBar.Value = 0;
        spaceBar.IsVisible = true;
        DateTime? began = null; // from the first report: freeing may wait for a sync first
        return new Progress<Dedupe.Step>(x =>
        {
            spaceBar.Value = x.Share;
            var elapsed = DateTime.UtcNow - (began ??= DateTime.UtcNow);
            string left = x.Share > 0 && elapsed.TotalSeconds > 2 ? Wizard.duration(elapsed * ((1 - x.Share) / x.Share)) : "";
            spaceText.Text = doing + L.T($" {x.Done:N0} / {x.Total:N0} 個檔案", $" {x.Done:N0} / {x.Total:N0} 个文件", $" {x.Done:N0} / {x.Total:N0} files") +
                             (left == "" ? "" : L.T($" · 大約還要 {left}", $" · 大约还要 {left}", $" · about {left} left"));
        });
    }

    void offerScan() => spaceStep(L.T("stable 原有的圖譜和 skin 裡，可能有不少檔案和 lazer 重複。要掃描看看能省多少空間嗎？（約需幾分鐘）", "stable 原有的谱面和 skin 里，可能有不少文件和 lazer 重复。要扫描看看能省多少空间吗？（约需几分钟）", "stable's existing maps and skins may share many files with lazer. Scan to see how much space can be saved? (takes a few minutes)"),
        (L.T("掃描", "扫描", "Scan"), () => _ = scan()), (L.T("不用了", "不用了", "No thanks"), closeOffer));

    void closeOffer()
    {
        config.SpaceScanDone = true;
        config.Save();
        spacePanel.IsVisible = false;
    }

    async Task scan()
    {
        var progress = spaceWork(L.T("掃描中…", "扫描中…", "Scanning…"), L.T("停止", "停止", "Stop"));
        try
        {
            var found = await Task.Run(() => Dedupe.Scan(config.Paths, progress, spaceStop.Token));
            if (found.Count == 0)
                spaceStep(L.T("沒有找到可以釋放的空間：stable 的檔案都沒有和 lazer 重複。", "没有找到可以释放的空间：stable 的文件都没有和 lazer 重复。", "No space to free: none of stable's files duplicate lazer's."), (L.T("關閉", "关闭", "Close"), closeOffer));
            else
            {
                string maps = gb(found.Where(c => !c.Skin).Sum(c => c.Size)), skins = gb(found.Where(c => c.Skin).Sum(c => c.Size));
                spaceStep(L.T($"可以釋放 {gb(found.Sum(c => c.Size))}（圖譜 {maps}、skin {skins}，共 {found.Count} 個檔案和 lazer 完全相同）。釋放後檔案內容不變，只是兩邊共用同一份。",
                              $"可以释放 {gb(found.Sum(c => c.Size))}（谱面 {maps}、skin {skins}，共 {found.Count} 个文件和 lazer 完全相同）。释放后文件内容不变，只是两边共用同一份。",
                              $"{gb(found.Sum(c => c.Size))} can be freed (maps {maps}, skins {skins}: {found.Count} files identical to lazer's). The files stay the same, both sides just share one copy."),
                    (L.T("釋放空間", "释放空间", "Free space"), () => _ = free(found)), (L.T("不用了", "不用了", "No thanks"), closeOffer));
            }
        }
        catch (OperationCanceledException) { offerScan(); }
        catch (Exception e) { spaceStep(L.T($"掃描失敗：{e.Message}", $"扫描失败：{e.Message}", $"Scan failed: {e.Message}"), (L.T("再試一次", "再试一次", "Try again"), () => _ = scan()), (L.T("不用了", "不用了", "No thanks"), closeOffer)); }
        scanning = false;
    }

    /// <param name="freed">Freed before a pause.</param>
    async Task free(IReadOnlyList<Dedupe.Candidate> found, long freed = 0)
    {
        var progress = spaceWork(L.T("釋放中…", "释放中…", "Freeing…"), L.T("暫停", "暂停", "Pause"));
        try
        {
            (long Saved, int Done) r = default;
            while (!await Task.Run(() => service.TryRunExclusive(() => r = Dedupe.Apply(config.Paths, found, progress, spaceStop.Token))) && !spaceStop.IsCancellationRequested)
            {
                spaceText.Text = L.T("等同步完成後開始釋放…", "等同步完成后开始释放…", "Starts once the running sync is done…");
                await Task.Delay(300);
            }
            freed += r.Saved;
            var rest = found.Skip(r.Done).ToList();
            if (rest.Count > 0)
                spaceStep(L.T($"已暫停。已釋放 {gb(freed)}，剩下 {rest.Count:N0} 個檔案還可以釋放 {gb(rest.Sum(c => c.Size))}。", $"已暂停。已释放 {gb(freed)}，剩下 {rest.Count:N0} 个文件还可以释放 {gb(rest.Sum(c => c.Size))}。", $"Paused. Freed {gb(freed)}; the {rest.Count:N0} files left can free {gb(rest.Sum(c => c.Size))} more."),
                    (L.T("繼續", "继续", "Resume"), () => _ = free(rest, freed)), (L.T("到這裡就好", "到这里就好", "Stop here"), closeOffer));
            else
            {
                config.SpaceScanDone = true;
                config.Save();
                spaceStep(L.T($"已釋放 {gb(freed)}。", $"已释放 {gb(freed)}。", $"Freed {gb(freed)}."), (L.T("關閉", "关闭", "Close"), () => spacePanel.IsVisible = false));
            }
        }
        catch (Exception e) { spaceStep(L.T($"釋放失敗：{e.Message}", $"释放失败：{e.Message}", $"Freeing failed: {e.Message}"), (L.T("再試一次", "再试一次", "Try again"), () => _ = free(found, freed)), (L.T("不用了", "不用了", "No thanks"), closeOffer)); }
        scanning = false;
    }

    // ---- settings ----

    Control settingsTab()
    {
        var lazer = new TextBox { Text = config.LazerDir };
        var stable = new TextBox { Text = config.StableDir };
        var lazerErr = errorText();
        var stableErr = errorText();
        var msg = Muted();
        var save = Btn(L.T("儲存", "保存", "Save"), accent: true); // first use goes through the wizard, so the folders here were confirmed once already

        bool lazerOk() => File.Exists(Path.Combine(lazer.Text ?? "", "client.realm"));
        bool stableOk() => File.Exists(Path.Combine(stable.Text ?? "", "osu!.db"));

        // Checked as the user types, so a wrong folder is explained next to it before anything is saved.
        void validate()
        {
            bool l = lazerOk(), s = stableOk();
            lazerErr.Text = l ? "" : L.T("這個資料夾裡找不到 osu!lazer 的資料。不知道在哪裡的話，打開 osu!lazer，這裡會自動填入", "这个文件夹里找不到 osu!lazer 的数据。不知道在哪里的话，打开 osu!lazer，这里会自动填入", "No osu!lazer data in this folder. If you don't know where it is, open osu!lazer and it's filled in here");
            stableErr.Text = s ? "" : L.T("這個資料夾裡找不到 osu!stable 的資料。不知道在哪裡的話，打開 osu!stable，這裡會自動填入", "这个文件夹里找不到 osu!stable 的数据。不知道在哪里的话，打开 osu!stable，这里会自动填入", "No osu!stable data in this folder. If you don't know where it is, open osu!stable and it's filled in here");
            lazerErr.IsVisible = !l;
            stableErr.IsVisible = !s;
            save.IsEnabled = l && s;
        }

        lazer.TextChanged += (_, _) => validate();
        stable.TextChanged += (_, _) => validate();
        validate();

        // A running game's own folder wins over the guess until the user confirms; a field the user typed in or browsed is theirs.
        string lazerAuto = config.LazerDir, stableAuto = config.StableDir; // what the tool filled in: any other text came from the user
        autofill = () =>
        {
            bool wantLazer = lazer.Text == lazerAuto && !lazer.IsFocused && (!config.Confirmed || !lazerOk());
            bool wantStable = stable.Text == stableAuto && !stable.IsFocused && (!config.Confirmed || !stableOk());
            if (!wantLazer && !wantStable) return;
            var (l, s) = GameDetector.RunningFolders();
            var found = new List<string>();
            if (wantLazer && l != null && l != lazer.Text) { lazer.Text = lazerAuto = l; found.Add("osu!lazer"); }
            if (wantStable && s != null && s != stable.Text) { stable.Text = stableAuto = s; found.Add("osu!stable"); }
            if (found.Count > 0) msg.Text = L.T($"已從執行中的 {string.Join(" 和 ", found)} 找到資料夾", $"已从运行中的 {string.Join(" 和 ", found)} 找到文件夹", $"Found the folder from the running {string.Join(" and ", found)}");
        };

        var rescan = Btn(L.T("重新掃描", "重新扫描", "Scan again"));
        var spaceCard = Card(Row(Muted(L.T("stable 原有的圖譜和 skin 裡和 lazer 重複的檔案，可以換成連結來省空間", "stable 原有的谱面和 skin 里和 lazer 重复的文件，可以换成链接来省空间", "Files in stable's existing maps and skins that duplicate lazer's can be replaced with links to save space")), rescan));
        var spaceHeading = Heading(L.T("空間", "空间", "Space"));
        spaceCard.IsVisible = spaceHeading.IsVisible = config.Confirmed; // nothing to scan against before the first sync
        rescan.Click += (_, _) =>
        {
            if (!scanning) offerScan();
            spacePanel.IsVisible = true;
            tabs.SelectedIndex = 0;
        };

        save.Click += (_, _) =>
        {
            config.LazerDir = lazer.Text ?? "";
            config.StableDir = stable.Text ?? "";
            config.Confirmed = config.IsValid;
            config.Save();
            if (!config.IsValid) return;
            spaceCard.IsVisible = spaceHeading.IsVisible = true;
            msg.Text = L.T("已儲存", "已保存", "Saved");
            service.RequestSync();
            tabs.SelectedIndex = 0; // a new folder pair's first-sync counts come up there for confirmation
        };

        var language = LanguagePicker(config, () => relocalize?.Invoke());

        var autostart = new ToggleSwitch { IsChecked = safe(() => Autostart.Enabled), OnContent = "", OffContent = "", MinWidth = 0 };
        autostart.IsCheckedChanged += (_, _) =>
        {
            try { Autostart.Enabled = autostart.IsChecked == true; }
            catch (Exception e) { msg.Text = L.T($"無法變更自動啟動：{e.Message}", $"无法变更自动启动：{e.Message}", $"Couldn't change autostart: {e.Message}"); }
        };

        var openData = Btn(L.T("開啟", "打开", "Open"));
        openData.Click += (_, _) => _ = Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(AppConfig.DataDir));
        var quitBtn = Btn(L.T("結束 osu-sync", "结束 osu-sync", "Quit osu-sync"));
        quitBtn.Click += (_, _) => quit?.Invoke();

        var folders = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Muted("osu!lazer"), pathRow(lazer), lazerErr,
                new Border { Height = 4 },
                Muted("osu!stable"), pathRow(stable), stableErr,
                new Border { Height = 4 },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { save, msg } },
            }
        };
        msg.VerticalAlignment = VerticalAlignment.Center;

        var about = new StackPanel { Spacing = 12, Children = { Row(Muted(L.T($"資料與紀錄：{AppConfig.DataDir}", $"数据与记录：{AppConfig.DataDir}", $"Data and logs: {AppConfig.DataDir}"), 12), openData) } };
        if (quit != null) about.Children.Add(Row(Muted(L.T("關閉視窗後會在系統匣繼續同步；要完全停止請按這裡", "关闭窗口后会在系统托盘继续同步；要完全停止请按这里", "Closing the window keeps syncing from the tray; press here to stop completely"), 12), quitBtn));

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(0, 0, 8, 8),
                Children =
                {
                    Heading(L.T("遊戲資料夾", "游戏文件夹", "Game folders")), Card(folders),
                    Heading(L.T("同步項目", "同步项目", "What to sync")), syncItemsCard(),
                    Heading(L.T("一般", "常规", "General")), Card(new StackPanel { Spacing = 10, Children = { Row(Text(L.T("語言", "语言", "Language")), language), Row(Text(L.T("登入時自動啟動（縮小到系統匣）", "登录时自动启动（最小化到系统托盘）", "Start at login (minimized to the tray)")), autostart) } }),
                    spaceHeading, spaceCard,
                    Heading(L.T("其他", "其他", "Other")), Card(about),
                }
            }
        };
    }

    readonly Dictionary<SyncItems, ToggleSwitch> syncToggles = new();

    /// <summary>Turning one off takes effect at once; turning one on is counted on the Status tab and waits for the user's go.</summary>
    Control syncItemsCard()
    {
        var panel = new StackPanel { Spacing = 10 };
        foreach (var (item, name) in SyncCategories())
        {
            var t = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0 };
            t.IsCheckedChanged += (_, _) => toggled(item, t.IsChecked == true);
            syncToggles[item] = t;
            panel.Children.Add(Row(Text(name), t));
        }
        panel.Children.Add(Muted(L.T("關掉的項目兩邊都不再新增、刪除或修改，已經同步的會留著。重新打開時，「狀態」頁會先列出要同步的數量，確認後才開始。", "关掉的项目两边都不再添加、删除或修改，已经同步的会留着。重新打开时，“状态”页会先列出要同步的数量，确认后才开始。", "Items turned off are no longer added, deleted or changed on either side; what was synced stays. Turning one back on first shows what it would sync on the Status tab and waits for you to confirm."), 12));
        updateSyncToggles();
        return Card(panel);
    }

    /// <summary>On: turned on, or waiting for confirmation on the Status tab.</summary>
    SyncItems shownSync => config.Sync | (service.Reviewing ?? SyncItems.None);

    void updateSyncToggles()
    {
        foreach (var (item, t) in syncToggles) t.IsChecked = shownSync.HasFlag(item);
    }

    void toggled(SyncItems item, bool on)
    {
        if (on == shownSync.HasFlag(item)) return; // set by updateSyncToggles
        if (on)
        {
            service.Review(shownSync | item);
            tabs.SelectedIndex = 0;
            return;
        }
        config.Sync &= ~item;
        config.Save();
        if (service.Reviewing is { } r) service.Review((r & ~item & ~config.Sync) == SyncItems.None ? null : r & ~item);
    }

    static TextBlock errorText() => new() { Foreground = B(Red), FontSize = 12, IsVisible = false };

    Control pathRow(TextBox box)
    {
        var browse = Btn(L.T("瀏覽…", "浏览…", "Browse…"));
        browse.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions());
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) box.Text = path;
        };
        return Row(box, browse);
    }

    // ---- trash ----

    readonly TextBlock trashMsg = Muted();

    void trashNote(string s)
    {
        trashMsg.Text = s;
        trashMsg.IsVisible = true;
    }
    readonly TextBlock trashEmpty = Muted(L.T("回收區是空的", "回收站是空的", "The trash is empty"));

    Control trashTab()
    {
        trashMsg.IsVisible = false;
        reloadTrash();
        var list = new ItemsControl { ItemsSource = trash, ItemTemplate = new FuncDataTemplate<TrashItem>((i, _) => trashRow(i)) };
        var top = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 10),
            Children = { Muted(L.T($"同步時刪除的圖譜和 skin 會先放在這裡，{Trash.KeepDays} 天後才永久刪除。還原後，下次同步會把它補回另一個遊戲。", $"同步时删除的谱面和 skin 会先放在这里，{Trash.KeepDays} 天后才永久删除。还原后，下次同步会把它补回另一个游戏。", $"Maps and skins deleted by sync wait here for {Trash.KeepDays} days before they're deleted for good. After a restore, the next sync puts it back in the other game too.")), trashMsg, trashEmpty },
        };
        return Fill(top, new ScrollViewer { Content = list });
    }

    Control trashRow(TrashItem item)
    {
        string game = item.InLazer ? "lazer" : "stable";
        var button = Btn(L.T($"還原到 {game}", $"还原到 {game}", $"Restore to {game}"));
        button.MinWidth = 130;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.Click += async (_, _) => await restore(item, button);
        var text = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = item.Name, Foreground = B(Fg), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                Muted(trashLine(item), 12),
            }
        };
        var card = Card(Row(text, button));
        card.Padding = new Thickness(14, 10);
        card.Margin = new Thickness(0, 0, 8, 6);
        return card;
    }

    async Task restore(TrashItem item, Button button)
    {
        if (item.InLazer && service.Games.Lazer)
        {
            trashNote(L.T("lazer 執行中不能寫入，請先關閉 lazer 再還原", "lazer 运行中不能写入，请先关闭 lazer 再还原", "lazer is running and can't be written to; close lazer before restoring"));
            return;
        }
        button.IsEnabled = false;
        string? error = null;
        bool ran = await Task.Run(() => service.TryRunExclusive(() =>
        {
            try { TrashRestore.Restore(config.Paths, item); }
            catch (Exception e) { error = e.Message; }
        }));
        trashNote(!ran ? L.T("正在同步，請稍後再按一次", "正在同步，请稍后再按一次", "Syncing right now, please try again in a moment") : error != null ? L.T($"還原失敗：{error}", $"还原失败：{error}", $"Restore failed: {error}") : L.T($"已還原「{item.Name}」到 {(item.InLazer ? "lazer" : "stable")}", $"已还原“{item.Name}”到 {(item.InLazer ? "lazer" : "stable")}", $"Restored \"{item.Name}\" to {(item.InLazer ? "lazer" : "stable")}"));
        button.IsEnabled = true;
        reloadTrash();
    }

    static string trashLine(TrashItem i)
    {
        string game = (i.InLazer ? "lazer" : "stable") + (i.Skin ? " skin" : "");
        if (!DateTime.TryParseExact(i.Batch, "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var at)) return game;
        int left = Math.Max(0, (int)Math.Ceiling((at.AddDays(Trash.KeepDays) - DateTime.Now).TotalDays));
        return L.T($"{game} · {at:MM/dd HH:mm} 刪除 · {left} 天後永久刪除", $"{game} · {at:MM/dd HH:mm} 删除 · {left} 天后永久删除", $"{game} · deleted {at:MM/dd HH:mm} · gone for good in {left} days");
    }

    /// <summary>Reloads only when the trash actually changed, so a pass in the background doesn't rebuild the list under the user.</summary>
    void reloadTrash()
    {
        if (!config.IsValid) return;
        try
        {
            var items = TrashRestore.List(config.Paths);
            if (items.Select(i => i.Path).SequenceEqual(trash.Select(i => i.Path))) return;
            trash.Clear();
            foreach (var i in items) trash.Add(i);
        }
        catch (Exception e) { trashNote(e.Message); }
        finally { trashEmpty.IsVisible = trash.Count == 0; }
    }

    internal static string gb(long bytes) => $"{bytes / 1073741824.0:F2} GB";

    static bool safe(Func<bool> f)
    {
        try { return f(); }
        catch (Exception) { return false; }
    }
}
