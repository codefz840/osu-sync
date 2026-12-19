using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OsuSync.Core;

namespace OsuSync.App;

/// <summary>Colours and small building blocks for an osu!lazer-like look: dark plum surfaces, osu! pink accent, rounded cards.</summary>
public static class Look
{
    public static readonly Color Pink = Color.Parse("#FF66AB"), PinkHover = Color.Parse("#FF85BD"), PinkPressed = Color.Parse("#E0559A"),
        Blue = Color.Parse("#66CCFF"), Green = Color.Parse("#B3D944"), Yellow = Color.Parse("#FFCC22"), Red = Color.Parse("#FF6B6B"),
        Background = Color.Parse("#17131A"), Surface = Color.Parse("#221C26"), Raised = Color.Parse("#30283A"), RaisedHover = Color.Parse("#3B3246"),
        Sunken = Color.Parse("#120F14"), Fg = Color.Parse("#F2EBF0"), Dim = Color.Parse("#9E92A0");

    public static IBrush B(Color c) => new SolidColorBrush(c);
    // One CJK face, no per-glyph fallback mixing; Simplified gets an SC face, whose glyph forms differ from TC's.
    public static FontFamily Font => L.Lang == "zh-Hans" ? sc : tc;
    static readonly FontFamily tc = new("Microsoft JhengHei UI, Noto Sans CJK TC, Noto Sans TC, PingFang TC, sans-serif"),
        sc = new("Microsoft YaHei UI, Noto Sans CJK SC, Noto Sans SC, PingFang SC, sans-serif");

    /// <summary>Each language is named in itself, so it can be found from any of them. A pick is saved and applied before <paramref name="changed"/>.</summary>
    public static ComboBox LanguagePicker(AppConfig config, Action changed)
    {
        var box = new ComboBox { ItemsSource = new[] { L.T("跟隨系統", "跟随系统", "System"), "繁體中文", "简体中文", "English" }, SelectedIndex = Math.Max(0, Array.IndexOf(L.Codes, config.Language)) };
        box.SelectionChanged += (_, _) =>
        {
            config.Language = L.Codes[box.SelectedIndex];
            config.Save();
            L.Set(config.Language);
            changed();
        };
        return box;
    }
    static Color alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    /// <summary>Fluent theme resources overridden app-wide, so stock controls pick up the palette.</summary>
    public static void Apply(IResourceDictionary r)
    {
        r["ControlCornerRadius"] = new CornerRadius(8);
        r["ButtonBackground"] = B(Raised);
        r["ButtonBackgroundPointerOver"] = B(RaisedHover);
        r["ButtonBackgroundPressed"] = B(Surface);
        r["ButtonBackgroundDisabled"] = B(Surface);
        r["ButtonForeground"] = B(Fg);
        r["ButtonForegroundPointerOver"] = B(Fg);
        r["ButtonForegroundPressed"] = B(Fg);
        r["ButtonForegroundDisabled"] = B(Dim);
        r["ButtonBorderBrush"] = Brushes.Transparent;
        r["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        r["ButtonBorderBrushPressed"] = Brushes.Transparent;
        r["ButtonBorderBrushDisabled"] = Brushes.Transparent;
        r["AccentButtonBackground"] = B(Pink);
        r["AccentButtonBackgroundPointerOver"] = B(PinkHover);
        r["AccentButtonBackgroundPressed"] = B(PinkPressed);
        r["AccentButtonBackgroundDisabled"] = B(Raised);
        r["AccentButtonForeground"] = Brushes.White;
        r["AccentButtonForegroundPointerOver"] = Brushes.White;
        r["AccentButtonForegroundPressed"] = Brushes.White;
        r["AccentButtonForegroundDisabled"] = B(Dim);
        r["AccentButtonBorderBrush"] = Brushes.Transparent;
        r["AccentButtonBorderBrushPointerOver"] = Brushes.Transparent;
        r["AccentButtonBorderBrushPressed"] = Brushes.Transparent;
        r["TextControlBackground"] = B(Sunken);
        r["TextControlBackgroundPointerOver"] = B(Sunken);
        r["TextControlBackgroundFocused"] = B(Sunken);
        r["TextControlBorderBrush"] = B(Raised);
        r["TextControlBorderBrushPointerOver"] = B(RaisedHover);
        r["TextControlBorderBrushFocused"] = B(Pink);
        r["TextControlForeground"] = B(Fg);
        r["TextControlForegroundFocused"] = B(Fg);
        r["TextControlForegroundPointerOver"] = B(Fg);
        r["TabItemHeaderForegroundSelected"] = B(Fg);
        r["TabItemHeaderForegroundSelectedPointerOver"] = B(Fg);
        r["TabItemHeaderForegroundUnselected"] = B(Dim);
        r["TabItemHeaderForegroundUnselectedPointerOver"] = B(Fg);
        r["TabItemHeaderSelectedPipeFill"] = B(Pink);
        r["ToggleSwitchFillOn"] = B(Pink);
        r["ToggleSwitchFillOnPointerOver"] = B(PinkHover);
        r["ToggleSwitchFillOnPressed"] = B(PinkPressed);
        r["ToggleSwitchFillOff"] = B(Sunken);
        r["ToggleSwitchStrokeOff"] = B(Dim);
        r["ScrollBarThumbFill"] = B(Raised);
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            r["CheckBoxCheckBackgroundFillChecked" + state] = B(state == "Pressed" ? PinkPressed : state == "" ? Pink : PinkHover);
            r["CheckBoxCheckBackgroundStrokeChecked" + state] = Brushes.Transparent;
            r["CheckBoxCheckBackgroundStrokeUnchecked" + state] = B(Dim);
            r["CheckBoxCheckGlyphForegroundChecked" + state] = Brushes.White;
            r["CheckBoxForegroundChecked" + state] = B(Fg);
            r["CheckBoxForegroundUnchecked" + state] = B(Fg);
        }
    }

    /// <summary>The categories the user can turn on and off, in display order.</summary>
    public static (SyncItems Item, string Name)[] SyncCategories() =>
    [
        (SyncItems.Beatmaps, L.T("圖譜", "谱面", "Beatmaps")),
        (SyncItems.Scores, L.T("成績（含重播）", "成绩（含回放）", "Scores (with replays)")),
        (SyncItems.Collections, L.T("收藏夾", "收藏夹", "Collections")),
        (SyncItems.Skins, "skin"),
    ];

    /// <summary>One check box per category: Set shows a choice, Get reads it, and <paramref name="changed"/> runs on every change.</summary>
    public static (WrapPanel Panel, Action<SyncItems> Set, Func<SyncItems> Get) SyncPicker(Action changed)
    {
        var boxes = SyncCategories().Select(c => (c.Item, Box: new CheckBox { Content = c.Name, Margin = new Thickness(0, 0, 18, 0) })).ToList();
        foreach (var b in boxes) b.Box.IsCheckedChanged += (_, _) => changed();
        var panel = new WrapPanel();
        panel.Children.AddRange(boxes.Select(b => b.Box));
        return (panel,
                items => { foreach (var b in boxes) b.Box.IsChecked = items.HasFlag(b.Item); },
                () => boxes.Where(b => b.Box.IsChecked == true).Aggregate(SyncItems.None, (a, b) => a | b.Item));
    }

    public static Border Card(Control child, Color? edge = null) => new()
    {
        Background = B(Surface),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(16, 14),
        BorderBrush = edge is { } e ? B(e) : null,
        BorderThickness = edge != null ? new Thickness(3, 0, 0, 0) : default,
        Child = child,
    };

    public static TextBlock Text(string text = "") => new() { Text = text, Foreground = B(Fg), TextWrapping = TextWrapping.Wrap };
    public static TextBlock Muted(string text = "", double size = 13) => new() { Text = text, Foreground = B(Dim), FontSize = size, TextWrapping = TextWrapping.Wrap };

    /// <summary>Small section header above a card.</summary>
    public static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = B(Dim), Margin = new Thickness(4, 10, 0, 0),
    };

    public static Button Btn(string text, bool accent = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(16, 7), VerticalAlignment = VerticalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        return b;
    }

    public static Border Pill(string text, Color c) => new()
    {
        Background = B(alpha(c, 0x30)),
        CornerRadius = new CornerRadius(99),
        Padding = new Thickness(8, 1, 8, 2),
        VerticalAlignment = VerticalAlignment.Top,
        Child = new TextBlock { Text = text, FontSize = 12, Foreground = B(c) },
    };

    /// <summary>Text on the left, a control on the right.</summary>
    public static DockPanel Row(Control left, Control right)
    {
        var d = new DockPanel { LastChildFill = true };
        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(right, Dock.Right);
        d.Children.Add(right);
        left.VerticalAlignment = VerticalAlignment.Center;
        d.Children.Add(left);
        return d;
    }

    public static DockPanel Fill(Control top, Control fill)
    {
        var d = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        d.Children.Add(top);
        d.Children.Add(fill);
        return d;
    }
}
