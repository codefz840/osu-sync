using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OsuSync.Core;

namespace OsuSync.App;

public class MainWindow : Window
{
    readonly AppConfig config;
    readonly SyncService service;

    readonly TextBlock status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 16 };
    readonly TextBlock games = new();
    readonly TextBlock summary = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    readonly Button syncNow = new() { Content = "立即同步" };
    readonly TextBlock firstText = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    readonly Button firstGo = new();
    Border firstPanel = null!;
    readonly ObservableCollection<string> log = new();
    readonly ObservableCollection<TrashItem> trash = new();
    TabControl tabs = null!;

    readonly Action? quit;

    /// <param name="quit">Exits the whole app (not just this window); the button for it is there for desktops without a tray.</param>
    public MainWindow(AppConfig config, SyncService service, Action? quit = null)
    {
        this.quit = quit;
        this.config = config;
        this.service = service;
        Title = "osu-sync";
        FontFamily = new Avalonia.Media.FontFamily("Microsoft JhengHei UI, Noto Sans CJK TC, Noto Sans TC, PingFang TC, sans-serif"); // one CJK face, no per-glyph fallback mixing
        Width = 760;
        Height = 560;

        Content = tabs = new TabControl
        {
            Margin = new Thickness(8),
            ItemsSource = new[]
            {
                new TabItem { Header = "狀態", Content = statusTab() },
                new TabItem { Header = "設定", Content = settingsTab() },
                new TabItem { Header = "回收區", Content = trashTab() },
            }
        };

        if (!config.Confirmed) tabs.SelectedIndex = 1; // first use: confirm the two folders before anything syncs
        service.StatusChanged += onStatus;
        service.Synced += onSynced;
        service.FirstSyncChanged += onFirstSync;
        Closed += (_, _) =>
        {
            service.StatusChanged -= onStatus;
            service.Synced -= onSynced;
            service.FirstSyncChanged -= onFirstSync;
        };
        foreach (var (at, text) in ActivityLog.Recent(config.Paths.DataDir, 300)) log.Add($"{at:MM/dd HH:mm}　{text}");
        status.Text = service.Status ?? (config.Ready ? "等待同步…" : "請先在「設定」確認 osu!lazer 和 osu!stable 的資料夾");
        updateFirstSync();
        DispatcherTimer.Run(() =>
        {
            var g = service.Games;
            // The running-game line doubles as the reason some things wait, and updates live rather than per pass.
            games.Text = $"lazer：{(g.Lazer ? "執行中" : "未執行")}　stable：{(g.Stable ? "執行中" : "未執行")}"
                         + (g.Lazer || g.Stable ? "　（分數和收藏夾會在遊戲關閉後同步）" : "");
            updateRestore();
            updateFirstSync();
            return true;
        }, TimeSpan.FromSeconds(1));
    }

    void onStatus(string s) => Dispatcher.UIThread.Post(() => status.Text = s);

    void onFirstSync() => Dispatcher.UIThread.Post(updateFirstSync);

    /// <summary>The first sync of a folder pair waits here: the counts, and a start button that needs both games closed.</summary>
    void updateFirstSync()
    {
        var f = service.FirstSync;
        firstPanel.IsVisible = f != null;
        syncNow.IsVisible = f == null; // it wouldn't start this sync
        if (f is not { } c) return;
        bool running = service.Games.Lazer || service.Games.Stable;
        firstText.Text = "第一次同步會做這些事：\n" +
                         $"・lazer → stable：新增 {c.ToStable:N0} 個圖譜\n" +
                         $"・stable → lazer：匯入 {c.ToLazer:N0} 個圖譜\n" +
                         "・分數和收藏夾兩邊合併\n" +
                         (c.CanLink
                             ? "・空間：兩個遊戲在同一顆磁碟，用連結共用檔案，幾乎不佔額外空間\n"
                             : "・空間：兩個遊戲不在同一顆磁碟（或磁碟不支援連結），檔案要複製一份：\n" +
                               $"　stable 那邊約需 {gb(c.BytesToStable)}（剩 {gb(c.FreeStable)}），lazer 那邊約需 {gb(c.BytesToLazer)}（剩 {gb(c.FreeLazer)}）\n") +
                         (c.Fits
                             ? (c.ToStable + c.ToLazer >= SyncService.LargeSync ? "數量較多，可能需要一段時間。" : "") +
                               "同步完成前請不要開啟 osu!lazer 和 osu!stable，以確保資料完整。"
                             : "空間不夠：請先清出空間後按「重新計算」，或把兩個遊戲放在同一顆磁碟，再到「設定」重新指定資料夾。");
        firstGo.IsEnabled = !running || !c.Fits;
        firstGo.Content = !c.Fits ? "重新計算" : running ? "請先關閉 osu!lazer 和 osu!stable" : "開始同步";
    }

    void onSynced(SyncReport r) => Dispatcher.UIThread.Post(() =>
    {
        summary.Text = (r.LastChangeAt is { } at ? $"最近變動：{at:MM/dd HH:mm}　{r.LastChange}\n" : "") +
                       $"連結省下的空間：{gb(r.TotalSavedBytes)}";
        string now = DateTime.Now.ToString("MM/dd HH:mm");
        foreach (string e in r.Events) log.Insert(0, $"{now}　{e}");
        if (!config.SpaceScanDone && !scanning) spacePanel.IsVisible = true;
        reloadTrash(); // offered once the first sync is through
        while (log.Count > 300) log.RemoveAt(log.Count - 1);
    });

    Control statusTab()
    {
        syncNow.Click += (_, _) => service.RequestSync();
        firstGo.Click += (_, _) =>
        {
            if (service.FirstSync?.Fits == false) service.RecountFirstSync();
            else service.ConfirmFirstSync();
        };
        firstPanel = new Border
        {
            IsVisible = false,
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(4),
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x30, 0x40, 0x90, 0xff)),
            Child = new StackPanel { Spacing = 8, Children = { firstText, firstGo } },
        };
        return dock(new StackPanel
        {
            Spacing = 8,
            Children = { status, games, summary, firstPanel, syncNow, spaceOffer(), new TextBlock { Text = $"同步紀錄（保留 {ActivityLog.KeepDays} 天）", FontWeight = Avalonia.Media.FontWeight.Bold } }
        }, new ListBox
        {
            ItemsSource = log,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((line, _) => new TextBlock { Text = line, TextWrapping = Avalonia.Media.TextWrapping.Wrap }),
        });
    }

    Control settingsTab()
    {
        var lazer = new TextBox { Text = config.LazerDir };
        var stable = new TextBox { Text = config.StableDir };
        var lazerErr = errorText();
        var stableErr = errorText();
        var msg = new TextBlock();
        var welcome = new TextBlock
        {
            IsVisible = !config.Confirmed,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Text = "第一次使用：請確認下面兩個資料夾是你正在使用的 osu!lazer 和 osu!stable。工具已自動找到，不對的話按「瀏覽…」修改。",
        };
        var save = new Button { Content = config.Confirmed ? "儲存" : "確認" };

        // Checked as the user types, so a wrong folder is explained next to it before anything is saved.
        void validate()
        {
            bool lazerOk = File.Exists(Path.Combine(lazer.Text ?? "", "client.realm"));
            bool stableOk = File.Exists(Path.Combine(stable.Text ?? "", "osu!.db"));
            lazerErr.Text = lazerOk ? "" : "這個資料夾裡找不到 osu!lazer 的資料";
            stableErr.Text = stableOk ? "" : "這個資料夾裡找不到 osu!stable 的資料";
            lazerErr.IsVisible = !lazerOk;
            stableErr.IsVisible = !stableOk;
            save.IsEnabled = lazerOk && stableOk;
        }
        lazer.TextChanged += (_, _) => validate();
        stable.TextChanged += (_, _) => validate();
        validate();

        var rescan = new Button { Content = "重新掃描可釋放的空間", IsVisible = config.Confirmed }; // nothing to scan against before the first sync
        rescan.Click += (_, _) =>
        {
            if (!scanning) offerScan();
            spacePanel.IsVisible = true;
            tabs.SelectedIndex = 0;
        };

        save.Click += (_, _) =>
        {
            bool first = !config.Confirmed;
            config.LazerDir = lazer.Text ?? "";
            config.StableDir = stable.Text ?? "";
            config.Confirmed = config.IsValid;
            config.Save();
            if (!config.IsValid) return;
            welcome.IsVisible = false;
            rescan.IsVisible = true;
            save.Content = "儲存";
            msg.Text = "已儲存";
            service.RequestSync();
            if (first) tabs.SelectedIndex = 0; // where the first sync's counts come up for confirmation
        };

        var autostart = new CheckBox { Content = "登入時自動啟動（縮小到系統匣）", IsChecked = safe(() => Autostart.Enabled) };
        autostart.IsCheckedChanged += (_, _) =>
        {
            try { Autostart.Enabled = autostart.IsChecked == true; }
            catch (Exception e) { msg.Text = $"無法變更自動啟動：{e.Message}"; }
        };

        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                welcome,
                new TextBlock { Text = "osu!lazer 資料夾" }, pathRow(lazer), lazerErr,
                new TextBlock { Text = "osu!stable 資料夾" }, pathRow(stable), stableErr,
                save, msg, autostart, rescan, quitButton(),
                new TextBlock { Text = $"資料與紀錄：{AppConfig.DataDir}", Opacity = 0.6 },
            }
        };
    }

    Control quitButton()
    {
        var b = new Button { Content = "結束 osu-sync（停止背景同步）", IsVisible = quit != null };
        b.Click += (_, _) => quit?.Invoke();
        return b;
    }

    static TextBlock errorText() => new() { Foreground = Avalonia.Media.Brushes.IndianRed, IsVisible = false };

    Control pathRow(TextBox box)
    {
        var browse = new Button { Content = "瀏覽…" };
        browse.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions());
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) box.Text = path;
        };
        var row = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(box);
        return row;
    }

    readonly TextBlock spaceText = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    readonly StackPanel spaceButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    Border spacePanel = null!;
    bool scanning;

    /// <summary>
    /// One-time offer on the status page: stable's maps from before the tool may share files with lazer. Scan, show what it would
    /// free, and only link after the user confirms. New maps never need it (they're linked or deduplicated automatically).
    /// </summary>
    Control spaceOffer()
    {
        spacePanel = new Border
        {
            IsVisible = false,
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(4),
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x30, 0x40, 0x90, 0xff)),
            Child = new StackPanel { Spacing = 8, Children = { spaceText, spaceButtons } },
        };
        offerScan();
        return spacePanel;
    }

    void spaceStep(string text, params (string Label, Action Click)[] buttons)
    {
        spaceText.Text = text;
        spaceButtons.Children.Clear();
        foreach (var (label, click) in buttons)
        {
            var b = new Button { Content = label };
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

    Button restore = null!;
    ListBox trashList = null!;
    readonly TextBlock trashMsg = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    Control trashTab()
    {
        trashList = new ListBox { ItemsSource = trash, ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<TrashItem>((i, _) =>
            new TextBlock { Text = trashLine(i), TextWrapping = Avalonia.Media.TextWrapping.Wrap }) };
        restore = new Button { IsEnabled = false, Content = "還原" };
        trashList.SelectionChanged += (_, _) => updateRestore();
        restore.Click += async (_, _) =>
        {
            if (trashList.SelectedItem is not TrashItem item) return;
            restore.IsEnabled = false;
            string? error = null;
            bool ran = await Task.Run(() => service.TryRunExclusive(() =>
            {
                try { TrashRestore.Restore(config.Paths, item); }
                catch (Exception e) { error = e.Message; }
            }));
            trashMsg.Text = !ran ? "正在同步，請稍後再按一次" : error != null ? $"還原失敗：{error}" : $"已還原「{item.Name}」到 {(item.InLazer ? "lazer" : "stable")}";
            reloadTrash();
        };
        reloadTrash();

        return dock(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = $"同步時刪除的圖譜會先放在這裡，{Trash.KeepDays} 天後才永久刪除。還原後，下次同步會把這張圖補回另一個遊戲。", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                restore, trashMsg,
            }
        }, trashList);
    }

    static string trashLine(TrashItem i)
    {
        if (!DateTime.TryParseExact(i.Batch, "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var at))
            return $"{(i.InLazer ? "lazer" : "stable")}　{i.Name}";
        int left = Math.Max(0, (int)Math.Ceiling((at.AddDays(Trash.KeepDays) - DateTime.Now).TotalDays));
        return $"{at:MM/dd HH:mm}　{(i.InLazer ? "lazer" : "stable")}　{i.Name}　（{left} 天後永久刪除）";
    }

    /// <summary>The button names where the map goes back to, and is off while that game is running (lazer can't be written then).</summary>
    void updateRestore()
    {
        if (restore == null) return;
        if (trashList.SelectedItem is not TrashItem item)
        {
            restore.Content = "還原";
            restore.IsEnabled = false;
            return;
        }
        bool blocked = item.InLazer && service.Games.Lazer;
        restore.Content = blocked ? "還原到 lazer（請先關閉 lazer）" : $"還原到 {(item.InLazer ? "lazer" : "stable")}";
        restore.IsEnabled = !blocked;
    }

    /// <summary>Reloads only when the trash actually changed, so a pass in the background doesn't drop the user's selection.</summary>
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
        catch (Exception e) { trashMsg.Text = e.Message; }
    }

    static DockPanel dock(Control top, Control fill)
    {
        var d = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        d.Children.Add(top);
        d.Children.Add(fill);
        return d;
    }

    static string gb(long bytes) => $"{bytes / 1073741824.0:F2} GB";

    static bool safe(Func<bool> f)
    {
        try { return f(); }
        catch (Exception) { return false; }
    }
}
