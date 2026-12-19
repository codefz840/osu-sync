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
    readonly Action? quit;
    Action autofill = () => { };

    readonly TextBlock stateGlyph = new() { FontSize = 22, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border stateBadge = new() { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock status = new() { FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = B(Fg), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock detail = Muted();
    readonly TextBlock summary = Muted("", 12);
    readonly TextBlock gamesHint = Muted("分數和收藏夾會在遊戲關閉後同步", 12);
    readonly ProgressBar progress = new() { IsVisible = false, Height = 4, MinHeight = 4, Maximum = 1, Foreground = B(Pink), Background = B(Raised), Margin = new Thickness(0, 6, 0, 0) };
    readonly Button syncNow = Btn("立即同步");
    readonly (Ellipse Dot, TextBlock State) lazerChip = chipParts(), stableChip = chipParts();
    readonly ObservableCollection<LogLine> log = new();
    readonly ObservableCollection<TrashItem> trash = new();
    TabControl tabs = null!;

    /// <param name="quit">Exits the whole app (not just this window); the button for it is there for desktops without a tray.</param>
    public MainWindow(AppConfig config, SyncService service, Action? quit = null)
    {
        this.quit = quit;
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
                tab("狀態", statusTab()),
                tab("設定", settingsTab()),
                tab("回收區", trashTab()),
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
        showStatus(service.Status ?? (config.Ready ? "等待同步…" : "請先在「設定」確認 osu!lazer 和 osu!stable 的資料夾"));
        updateFirstSync();
        updateGames();
        updateSkins();
        DispatcherTimer.Run(() =>
        {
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
            parts.State.Text = running ? "執行中" : "未執行";
        }
        gamesHint.IsVisible = g.Lazer || g.Stable;
    }

    // ---- status ----

    Control statusTab()
    {
        syncNow.Click += (_, _) => service.RequestSync();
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

        var top = new StackPanel { Spacing = 10, Children = { Card(main), firstSyncOffer(), skinOffer(), spaceOffer(), Heading($"動態　（保留 {ActivityLog.KeepDays} 天）") } };
        var list = new ItemsControl { ItemsSource = log, ItemTemplate = new FuncDataTemplate<LogLine>((l, _) => logRow(l)) };
        var empty = Muted("還沒有同步紀錄");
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
        string? tag = l.Tag ?? (l.Warn ? "注意" : null);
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

    void onStatus(string s) => Dispatcher.UIThread.Post(() => showStatus(s));

    /// <summary>The badge says at a glance what the sentence says: done, waiting, working, needs you, or stopped.</summary>
    void showStatus(string s)
    {
        var (glyph, color, text) =
            service.Stopped ? ("!", Red, s.TrimStart('⚠', ' ')) :
            s.StartsWith('✔') ? ("✓", Green, s.TrimStart('✔', ' ')) :
            s.StartsWith('⏳') ? ("…", Yellow, s.TrimStart('⏳', ' ')) :
            service.FirstSync != null || !config.Ready ? ("?", Pink, s) :
            s.StartsWith("同步中") || s.StartsWith("正在") ? ("↻", Pink, s) :
            ("•", Raised, s);
        syncNow.IsEnabled = glyph != "↻"; // already working
        stateGlyph.Text = glyph;
        stateBadge.Background = B(color);
        // A long sentence reads better as a short headline and the rest in small print.
        int cut = text.IndexOfAny(['。', '：']);
        status.Text = cut > 0 ? text[..cut] : text;
        detail.Text = cut > 0 ? text[(cut + 1)..].Trim() : "";
        detail.IsVisible = detail.Text.Length > 0;
        progress.IsVisible = service.Progress != null;
        if (service.Progress is { } p) progress.Value = (double)p.Done / p.Total;
    }

    void onSynced(SyncReport r) => Dispatcher.UIThread.Post(() =>
    {
        updateSkins();
        summary.Text = (r.LastChangeAt is { } at ? $"最近變動：{at:MM/dd HH:mm}　{r.LastChange}\n" : "") +
                       $"連結省下的空間：{gb(r.TotalSavedBytes)}";
        summary.IsVisible = true;
        var now = DateTime.Now;
        foreach (string e in r.Events) log.Insert(0, logLine(now, e));
        if (!config.SpaceScanDone && !scanning) spacePanel.IsVisible = true;
        reloadTrash(); // offered once the first sync is through
        while (log.Count > 300) log.RemoveAt(log.Count - 1);
    });

    // ---- first sync ----

    readonly TextBlock firstText = Text();
    readonly Button firstGo = Btn("", accent: true);
    Border firstPanel = null!;

    Control firstSyncOffer()
    {
        firstGo.Click += (_, _) =>
        {
            if (service.FirstSync?.Fits == false) service.RecountFirstSync();
            else service.ConfirmFirstSync();
        };
        firstPanel = Card(new StackPanel
        {
            Spacing = 10,
            Children = { new TextBlock { Text = "第一次同步", FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) }, firstText, firstGo },
        }, Pink);
        firstPanel.IsVisible = false;
        return firstPanel;
    }

    void onFirstSync() => Dispatcher.UIThread.Post(updateFirstSync);

    /// <summary>The first sync of a folder pair waits here: the counts, and a start button that needs both games closed.</summary>
    void updateFirstSync()
    {
        var f = service.FirstSync;
        firstPanel.IsVisible = f != null;
        syncNow.IsVisible = f == null; // it wouldn't start this sync
        if (f is not { } c) return;
        bool running = service.Games.Lazer || service.Games.Stable;
        firstText.Text = $"・lazer → stable：新增 {c.ToStable:N0} 個圖譜\n" +
                         $"・stable → lazer：匯入 {c.ToLazer:N0} 個圖譜\n" +
                         "・分數和收藏夾兩邊合併\n" +
                         (c.CanLink
                             ? "・兩個遊戲在同一顆磁碟，用連結共用檔案，幾乎不佔額外空間\n"
                             : "・兩個遊戲不在同一顆磁碟（或磁碟不支援連結），檔案要複製一份：\n" +
                               $"　stable 那邊約需 {gb(c.BytesToStable)}（剩 {gb(c.FreeStable)}），lazer 那邊約需 {gb(c.BytesToLazer)}（剩 {gb(c.FreeLazer)}）\n") +
                         (c.Fits
                             ? (c.ToStable + c.ToLazer >= SyncService.LargeSync ? "\n數量較多，可能需要一段時間。" : "\n") +
                               "同步完成前請不要開啟 osu!lazer 和 osu!stable，以確保資料完整。"
                             : "\n空間不夠：請先清出空間後按「重新計算」，或把兩個遊戲放在同一顆磁碟，再到「設定」重新指定資料夾。");
        firstGo.IsEnabled = !running || !c.Fits;
        firstGo.Content = !c.Fits ? "重新計算" : running ? "請先關閉 osu!lazer 和 osu!stable" : "開始同步";
    }

    // ---- skins that differ ----

    readonly TextBlock skinTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = B(Fg) };
    Border skinPanel = null!;

    Control skinOffer()
    {
        var choose = Btn("選擇…", accent: true);
        choose.Click += (_, _) => new SkinChooserWindow(service.SkinConflicts, service.ChooseSkins).ShowDialog(this);
        skinPanel = Card(new StackPanel
        {
            Spacing = 10,
            Children = { skinTitle, Text("這些 skin 在 stable 和 lazer 的內容不同，工具不知道哪邊才是你要的。選好之前它們先不同步。"), choose },
        }, Pink);
        skinPanel.IsVisible = false;
        return skinPanel;
    }

    void updateSkins()
    {
        int n = service.SkinConflicts.Count;
        skinPanel.IsVisible = n > 0 && service.FirstSync == null;
        skinTitle.Text = $"有 {n} 個 skin 兩邊不一樣";
    }

    // ---- free-space offer ----

    readonly TextBlock spaceText = Text();
    readonly StackPanel spaceButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    Border spacePanel = null!;
    bool scanning;

    /// <summary>
    /// One-time offer on the status page: stable's maps from before the tool may share files with lazer. Scan, show what it would
    /// free, and only link after the user confirms. New maps never need it (they're linked or deduplicated automatically).
    /// </summary>
    Control spaceOffer()
    {
        spacePanel = Card(new StackPanel { Spacing = 10, Children = { spaceText, spaceButtons } }, Pink);
        spacePanel.IsVisible = false;
        offerScan();
        return spacePanel;
    }

    void spaceStep(string text, params (string Label, Action Click)[] buttons)
    {
        spaceText.Text = text;
        spaceButtons.Children.Clear();
        foreach (var (label, click) in buttons)
        {
            var b = Btn(label, accent: spaceButtons.Children.Count == 0); // the first choice is the suggested one
            b.Click += (_, _) => click();
            spaceButtons.Children.Add(b);
        }
    }

    void offerScan() => spaceStep("stable 原有的圖譜裡，可能有不少檔案和 lazer 重複。要掃描看看能省多少空間嗎？（約需幾分鐘）",
        ("掃描", () => _ = scan()), ("不用了", closeOffer));

    void closeOffer()
    {
        config.SpaceScanDone = true;
        config.Save();
        spacePanel.IsVisible = false;
    }

    async Task scan()
    {
        scanning = true;
        spaceStep("掃描中…");
        var progress = new Progress<(int Done, int Total)>(x => spaceText.Text = $"掃描中… {x.Done} / {x.Total} 個檔案");
        try
        {
            var found = await Task.Run(() => Dedupe.Scan(config.Paths, progress));
            if (found.Count == 0)
                spaceStep("沒有找到可以釋放的空間：stable 的檔案都沒有和 lazer 重複。", ("關閉", closeOffer));
            else
                spaceStep($"可以釋放 {gb(found.Sum(c => c.Size))}（{found.Count} 個檔案和 lazer 完全相同）。釋放後檔案內容不變，只是兩邊共用同一份。",
                    ("釋放空間", () => _ = free(found)), ("不用了", closeOffer));
        }
        catch (Exception e) { spaceStep($"掃描失敗：{e.Message}", ("再試一次", () => _ = scan()), ("不用了", closeOffer)); }
        scanning = false;
    }

    async Task free(List<Dedupe.Candidate> found)
    {
        spaceStep("釋放中…");
        long saved = 0;
        bool ran = await Task.Run(() => service.TryRunExclusive(() => saved = Dedupe.Apply(config.Paths, found)));
        if (!ran)
            spaceStep("正在同步，請稍後再按一次。", ("釋放空間", () => _ = free(found)), ("不用了", closeOffer));
        else
        {
            config.SpaceScanDone = true;
            config.Save();
            spaceStep($"已釋放 {gb(saved)}。", ("關閉", () => spacePanel.IsVisible = false));
        }
    }

    // ---- settings ----

    Control settingsTab()
    {
        var lazer = new TextBox { Text = config.LazerDir };
        var stable = new TextBox { Text = config.StableDir };
        var lazerErr = errorText();
        var stableErr = errorText();
        var msg = Muted();
        var save = Btn("儲存", accent: true); // first use goes through the wizard, so the folders here were confirmed once already

        bool lazerOk() => File.Exists(Path.Combine(lazer.Text ?? "", "client.realm"));
        bool stableOk() => File.Exists(Path.Combine(stable.Text ?? "", "osu!.db"));

        // Checked as the user types, so a wrong folder is explained next to it before anything is saved.
        void validate()
        {
            bool l = lazerOk(), s = stableOk();
            lazerErr.Text = l ? "" : "這個資料夾裡找不到 osu!lazer 的資料。不知道在哪裡的話，打開 osu!lazer，這裡會自動填入";
            stableErr.Text = s ? "" : "這個資料夾裡找不到 osu!stable 的資料。不知道在哪裡的話，打開 osu!stable，這裡會自動填入";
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
            if (found.Count > 0) msg.Text = $"已從執行中的 {string.Join(" 和 ", found)} 找到資料夾";
        };

        var rescan = Btn("重新掃描");
        var spaceCard = Card(Row(Muted("stable 原有的圖譜裡和 lazer 重複的檔案，可以換成連結來省空間"), rescan));
        var spaceHeading = Heading("空間");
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
            msg.Text = "已儲存";
            service.RequestSync();
            tabs.SelectedIndex = 0; // a new folder pair's first-sync counts come up there for confirmation
        };

        var autostart = new ToggleSwitch { IsChecked = safe(() => Autostart.Enabled), OnContent = "", OffContent = "", MinWidth = 0 };
        autostart.IsCheckedChanged += (_, _) =>
        {
            try { Autostart.Enabled = autostart.IsChecked == true; }
            catch (Exception e) { msg.Text = $"無法變更自動啟動：{e.Message}"; }
        };

        var openData = Btn("開啟");
        openData.Click += (_, _) => _ = Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(AppConfig.DataDir));
        var quitBtn = Btn("結束 osu-sync");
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

        var about = new StackPanel { Spacing = 12, Children = { Row(Muted($"資料與紀錄：{AppConfig.DataDir}", 12), openData) } };
        if (quit != null) about.Children.Add(Row(Muted("關閉視窗後會在系統匣繼續同步；要完全停止請按這裡", 12), quitBtn));

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 6,
                Margin = new Thickness(0, 0, 8, 8),
                Children =
                {
                    Heading("遊戲資料夾"), Card(folders),
                    Heading("一般"), Card(Row(Text("登入時自動啟動（縮小到系統匣）"), autostart)),
                    spaceHeading, spaceCard,
                    Heading("其他"), Card(about),
                }
            }
        };
    }

    static TextBlock errorText() => new() { Foreground = B(Red), FontSize = 12, IsVisible = false };

    Control pathRow(TextBox box)
    {
        var browse = Btn("瀏覽…");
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
    readonly TextBlock trashEmpty = Muted("回收區是空的");

    Control trashTab()
    {
        trashMsg.IsVisible = false;
        reloadTrash();
        var list = new ItemsControl { ItemsSource = trash, ItemTemplate = new FuncDataTemplate<TrashItem>((i, _) => trashRow(i)) };
        var top = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 10),
            Children = { Muted($"同步時刪除的圖譜和 skin 會先放在這裡，{Trash.KeepDays} 天後才永久刪除。還原後，下次同步會把它補回另一個遊戲。"), trashMsg, trashEmpty },
        };
        return Fill(top, new ScrollViewer { Content = list });
    }

    Control trashRow(TrashItem item)
    {
        string game = item.InLazer ? "lazer" : "stable";
        var button = Btn($"還原到 {game}");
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
            trashNote("lazer 執行中不能寫入，請先關閉 lazer 再還原");
            return;
        }
        button.IsEnabled = false;
        string? error = null;
        bool ran = await Task.Run(() => service.TryRunExclusive(() =>
        {
            try { TrashRestore.Restore(config.Paths, item); }
            catch (Exception e) { error = e.Message; }
        }));
        trashNote(!ran ? "正在同步，請稍後再按一次" : error != null ? $"還原失敗：{error}" : $"已還原「{item.Name}」到 {(item.InLazer ? "lazer" : "stable")}");
        button.IsEnabled = true;
        reloadTrash();
    }

    static string trashLine(TrashItem i)
    {
        string game = (i.InLazer ? "lazer" : "stable") + (i.Skin ? " skin" : "");
        if (!DateTime.TryParseExact(i.Batch, "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var at)) return game;
        int left = Math.Max(0, (int)Math.Ceiling((at.AddDays(Trash.KeepDays) - DateTime.Now).TotalDays));
        return $"{game} · {at:MM/dd HH:mm} 刪除 · {left} 天後永久刪除";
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
