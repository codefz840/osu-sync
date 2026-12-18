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
    readonly ObservableCollection<string> log = new();
    readonly ObservableCollection<TrashItem> trash = new();

    public MainWindow(AppConfig config, SyncService service)
    {
        this.config = config;
        this.service = service;
        Title = "osu-sync";
        FontFamily = new Avalonia.Media.FontFamily("Microsoft JhengHei UI, Noto Sans CJK TC, Noto Sans TC, PingFang TC, sans-serif"); // one CJK face, no per-glyph fallback mixing
        Width = 760;
        Height = 560;

        Content = new TabControl
        {
            Margin = new Thickness(8),
            ItemsSource = new[]
            {
                new TabItem { Header = "狀態", Content = statusTab() },
                new TabItem { Header = "設定", Content = settingsTab() },
                new TabItem { Header = "去重", Content = dedupeTab() },
                new TabItem { Header = "回收區", Content = trashTab() },
            }
        };

        service.StatusChanged += onStatus;
        service.Synced += onSynced;
        Closed += (_, _) =>
        {
            service.StatusChanged -= onStatus;
            service.Synced -= onSynced;
        };
        foreach (var (at, text) in ActivityLog.Recent(config.Paths.DataDir, 300)) log.Add($"{at:MM/dd HH:mm}　{text}");
        status.Text = config.Ready ? "等待同步…" : "請先到「設定」確認 lazer 與 stable 資料夾，按「儲存」後開始同步";
        DispatcherTimer.Run(() =>
        {
            var g = service.Games;
            // The running-game line doubles as the reason some things wait, and updates live rather than per pass.
            games.Text = $"lazer：{(g.Lazer ? "執行中" : "未執行")}　stable：{(g.Stable ? "執行中" : "未執行")}"
                         + (g.Lazer || g.Stable ? "　（分數和收藏夾會在遊戲關閉後同步）" : "");
            return true;
        }, TimeSpan.FromSeconds(1));
    }

    void onStatus(string s) => Dispatcher.UIThread.Post(() => status.Text = s);

    void onSynced(SyncReport r) => Dispatcher.UIThread.Post(() =>
    {
        summary.Text = (r.LastChangeAt is { } at ? $"最近變動：{at:MM/dd HH:mm}　{r.LastChange}\n" : "") +
                       $"連結省下的空間：{gb(r.TotalSavedBytes)}";
        string now = DateTime.Now.ToString("MM/dd HH:mm");
        foreach (string e in r.Events) log.Insert(0, $"{now}　{e}");
        while (log.Count > 300) log.RemoveAt(log.Count - 1);
    });

    Control statusTab()
    {
        var syncNow = new Button { Content = "立即同步" };
        syncNow.Click += (_, _) => service.RequestSync();
        return dock(new StackPanel
        {
            Spacing = 8,
            Children = { status, games, summary, syncNow, new TextBlock { Text = $"同步紀錄（保留 {ActivityLog.KeepDays} 天）", FontWeight = Avalonia.Media.FontWeight.Bold } }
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
        var msg = new TextBlock();
        var save = new Button { Content = "儲存" };
        save.Click += (_, _) =>
        {
            config.LazerDir = lazer.Text ?? "";
            config.StableDir = stable.Text ?? "";
            config.Confirmed = config.IsValid;
            config.Save();
            msg.Text = config.IsValid ? "已儲存" : "找不到 client.realm 或 osu!.db，請確認路徑";
            if (config.IsValid) service.RequestSync();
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
                new TextBlock { Text = "lazer 資料夾（含 client.realm）" }, pathRow(lazer),
                new TextBlock { Text = "stable 資料夾（含 osu!.db）" }, pathRow(stable),
                save, msg, autostart,
                new TextBlock { Text = $"資料與紀錄：{AppConfig.DataDir}", Opacity = 0.6 },
            }
        };
    }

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

    Control dedupeTab()
    {
        var info = new TextBlock
        {
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Text = "掃描 stable 自己的圖譜，把內容和 lazer 完全相同的檔案換成連結（.osu 不處理）。檔案內容不變，只是不再重複佔用空間。"
        };
        var result = new TextBlock();
        var scan = new Button { Content = "掃描" };
        var apply = new Button { Content = "確認去重", IsEnabled = false };
        List<Dedupe.Candidate> found = new();

        scan.Click += async (_, _) =>
        {
            scan.IsEnabled = apply.IsEnabled = false;
            var progress = new Progress<(int Done, int Total)>(x => result.Text = $"計算雜湊中… {x.Done}/{x.Total}");
            try
            {
                found = await Task.Run(() => Dedupe.Scan(config.Paths, progress));
                result.Text = $"預計可省 {gb(found.Sum(c => c.Size))}（{found.Count} 個檔案）";
                apply.IsEnabled = found.Count > 0;
            }
            catch (Exception e) { result.Text = $"掃描失敗：{e.Message}"; }
            scan.IsEnabled = true;
        };
        apply.Click += async (_, _) =>
        {
            apply.IsEnabled = false;
            long saved = 0;
            bool ran = await Task.Run(() => service.TryRunExclusive(() => saved = Dedupe.Apply(config.Paths, found)));
            result.Text = ran ? $"已省下 {gb(saved)}" : "同步進行中，請稍後再按一次";
            apply.IsEnabled = !ran;
        };

        return new StackPanel { Spacing = 8, Children = { info, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { scan, apply } }, result } };
    }

    Control trashTab()
    {
        var list = new ListBox { ItemsSource = trash, ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<TrashItem>((i, _) =>
            new TextBlock { Text = $"[{i.Batch}] {(i.InLazer ? "lazer" : "stable")}：{i.Name}" }) };
        var msg = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var refresh = new Button { Content = "重新整理" };
        refresh.Click += (_, _) => reloadTrash(msg);
        var restore = new Button { Content = "還原選取項目" };
        restore.Click += async (_, _) =>
        {
            if (list.SelectedItem is not TrashItem item) return;
            if (item.InLazer && service.Games.Lazer)
            {
                msg.Text = "還原到 lazer 需要先關閉 lazer";
                return;
            }
            string? error = null;
            bool ran = await Task.Run(() => service.TryRunExclusive(() =>
            {
                try { TrashRestore.Restore(config.Paths, item); }
                catch (Exception e) { error = e.Message; }
            }));
            msg.Text = !ran ? "同步進行中，請稍後再試" : error ?? $"已還原「{item.Name}」，下次同步會再補到另一邊";
            reloadTrash(null);
        };
        reloadTrash(msg);

        return dock(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = $"被同步刪除的圖譜會保留 {Trash.KeepDays} 天。", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { refresh, restore } }, msg
            }
        }, list);
    }

    void reloadTrash(TextBlock? msg)
    {
        trash.Clear();
        if (!config.IsValid) return;
        try
        {
            foreach (var i in TrashRestore.List(config.Paths)) trash.Add(i);
        }
        catch (Exception e) { if (msg != null) msg.Text = e.Message; }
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
