using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OsuSync.Core;
using static OsuSync.App.Look;

namespace OsuSync.App;

/// <summary>
/// For each skin that differed when first paired: which game's version both get. One row per skin (the window is small), as a table:
/// name, then a stable and a lazer cell to click. Used as a dialog from the status page and as a page of the first-use wizard.
/// </summary>
static class SkinChooser
{
    /// <param name="apply">Gets every pick (true: keep stable's); only offered once all are picked.</param>
    public static Control Build(IReadOnlyList<SkinConflict> skins, Action<Dictionary<string, bool>> apply, Action later)
    {
        var picks = new Dictionary<string, bool>();
        var cells = new List<(SkinConflict Skin, bool Stable, Button Cell)>();
        var go = Btn("", accent: true);
        go.FontSize = 16;
        go.Padding = new Thickness(36, 10);
        go.HorizontalAlignment = HorizontalAlignment.Center;
        go.Click += (_, _) => apply(picks);

        void refresh()
        {
            foreach (var (skin, stable, cell) in cells)
            {
                bool picked = picks.TryGetValue(skin.Folder, out bool s) && s == stable;
                var c = stable ? Blue : Pink;
                cell.BorderBrush = B(picked ? c : Raised);
                cell.Background = picked ? B(Color.FromArgb(0x1c, c.R, c.G, c.B)) : Brushes.Transparent;
                var row = (StackPanel)cell.Content!;
                var dot = (Border)row.Children[0];
                dot.Background = picked ? B(c) : null;
                dot.BorderBrush = B(picked ? c : Dim);
                dot.BorderThickness = new Thickness(picked ? 0 : 1.5);
                ((TextBlock)row.Children[1]).Foreground = B(picked ? Fg : Dim);
            }
            int left = skins.Count - picks.Count;
            go.IsEnabled = left == 0;
            go.Content = left == 0 ? L.T("套用", "应用", "Apply") : L.T($"還有 {left} 個沒選", $"还有 {left} 个没选", $"{left} not chosen yet");
        }

        Button cell(SkinConflict skin, bool stable)
        {
            DateTime? time = stable ? skin.StableTime : skin.LazerTime;
            int extra = stable ? skin.StableExtra : skin.LazerExtra;
            var text = new TextBlock { Text = (time?.ToString("yyyy/MM/dd") ?? "—") + (extra > 0 ? L.T($" · +{extra} 檔", $" · +{extra} 个文件", $" · +{extra} files") : ""), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var b = new Button
            {
                Padding = new Thickness(9, 5),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 7,
                    Children = { new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center }, text },
                },
            };
            b.Click += (_, _) =>
            {
                picks[skin.Folder] = stable;
                refresh();
            };
            cells.Add((skin, stable, b));
            return b;
        }

        static Grid line(Control name, Control a, Control b)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,172,8,172") };
            Grid.SetColumn(a, 2);
            Grid.SetColumn(b, 4);
            g.Children.Add(name);
            g.Children.Add(a);
            g.Children.Add(b);
            return g;
        }

        static TextBlock head(string t, Color c) => new() { Text = t, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = B(c), Margin = new Thickness(4, 0, 0, 0) };

        var list = new StackPanel { Spacing = 6, Children = { line(head("skin", Dim), head("osu!stable", Blue), head("osu!lazer", Pink)) } };
        foreach (var s in skins)
        {
            var name = new TextBlock { Text = s.Folder, FontSize = 13, Foreground = B(Fg), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(name, s.Folder);
            list.Children.Add(line(name, cell(s, true), cell(s, false)));
        }
        var listCard = Card(list);
        listCard.Padding = new Thickness(12, 10);

        void all(bool stable)
        {
            foreach (var s in skins) picks[s.Folder] = stable;
            refresh();
        }
        var allStable = Btn(L.T("全部選 stable", "全部选 stable", "All stable"));
        allStable.Click += (_, _) => all(true);
        var allLazer = Btn(L.T("全部選 lazer", "全部选 lazer", "All lazer"));
        allLazer.Click += (_, _) => all(false);

        var laterButton = new Button { Content = L.T("之後再說", "之后再说", "Later"), FontSize = 13, Background = Brushes.Transparent, Foreground = B(Dim), Padding = new Thickness(0, 4), VerticalAlignment = VerticalAlignment.Center };
        laterButton.Click += (_, _) => later();

        var title = new TextBlock { Text = L.T($"{skins.Count} 個 skin 兩邊不一樣", $"{skins.Count} 个 skin 两边不一样", $"{skins.Count} skins differ between the two games"), FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = B(Fg), HorizontalAlignment = HorizontalAlignment.Center };
        var sub = Muted(L.T("選每個 skin 要以哪邊為準，另一邊會改成一樣。換掉的檔案放進回收區保留 7 天；lazer 的版面設定一定保留。日期是最後修改時間，+n 是比另一邊多的檔案數。", "选每个 skin 要以哪边为准，另一边会改成一样。换掉的文件放进回收站保留 7 天；lazer 的布局设置一定保留。日期是最后修改时间，+n 是比另一边多的文件数。", "Pick which side wins for each skin; the other side is changed to match. Replaced files go to the trash for 7 days; lazer's layout settings are always kept. The date is the last change, +n is how many more files that side has."), 14);
        sub.TextAlignment = TextAlignment.Center;
        var top = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(0, 0, 0, 12),
            Children = { title, sub, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { allStable, allLazer } } },
        };
        var bottom = new Panel { Margin = new Thickness(0, 10, 0, 0), Children = { laterButton, go } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        refresh();
        return new DockPanel { Children = { top, bottom, new ScrollViewer { Content = listCard, VerticalAlignment = VerticalAlignment.Top } } };
    }
}

/// <summary>The chooser as its own fixed-size window (tiling compositors float it, like the wizard).</summary>
class SkinChooserWindow : Window
{
    public SkinChooserWindow(IReadOnlyList<SkinConflict> skins, Action<Dictionary<string, bool>> apply)
    {
        Title = "osu-sync — skin";
        Width = 600;
        Height = 560;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = Font;
        Background = B(Look.Background);
        Content = new Border
        {
            Padding = new Thickness(36, 28, 36, 22),
            Child = SkinChooser.Build(skins, picks =>
            {
                apply(picks);
                Close();
            }, Close),
        };
    }
}
