using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Database;
using OsuSync.App;
using OsuSync.Core;
using OsuSync.Core.Stable;

// README screenshots (docs/images) from the real app, run headless on a copy of both games: see run.sh.
// Differences are made on the copy first, so the counts aren't all zero.
string outDir = args[0], root = args[1];
string lazerDir = Path.Combine(root, "lazer"), stableDir = Path.Combine(root, "stable");

// stable lacks 600 sets lazer has; lazer lacks 6 sets stable has; 3 skins differ.
var p0 = new SyncPaths(lazerDir, stableDir, Path.Combine(root, "scratch"));
var (_, maps) = OsuDb.Read(p0.OsuDb);
HashSet<string> lazerMd5;
List<string> lazerSkins;
using (var lz = LazerSnapshot.Open(lazerDir, p0.DataDir))
{
    lazerMd5 = lz.Realm.All<BeatmapInfo>().ToList().Select(b => b.MD5Hash).ToHashSet();
    lazerSkins = lz.Realm.All<osu.Game.Skinning.SkinInfo>().ToList().Select(s => s.Name).ToList();
}
var byFolder = maps.GroupBy(m => m.Folder!).Where(g => Directory.Exists(Path.Combine(p0.Songs, g.Key)) && g.All(m => m.Md5 != null && lazerMd5.Contains(m.Md5))).Select(g => g.Key).ToList();
var drop = byFolder.Take(600).ToHashSet();
OsuDb.Patch(p0.OsuDb, m => drop.Contains(m.Folder!), [], Directory.GetDirectories(p0.Songs).Length - drop.Count);
foreach (var f in drop) Directory.Delete(Path.Combine(p0.Songs, f), true);
var keepMd5 = byFolder.Skip(600).Take(6).SelectMany(f => maps.Where(m => m.Folder == f).Select(m => m.Md5!)).ToHashSet();
// RealmAccess is fine here: this is the throwaway copy (the app itself never opens lazer with it).
using (var realm = new RealmAccess(new NativeStorage(lazerDir), "client.realm"))
    realm.Write(r => { foreach (var s in r.All<BeatmapSetInfo>().ToList().Where(s => s.Beatmaps.Any(b => keepMd5.Contains(b.MD5Hash)))) s.DeletePending = true; });
// Three skins both games have, by the names lazer gives imported skins: "Name" or "Name [folder]".
// Plain, short names read best in the chooser.
var bothSkins = Directory.GetDirectories(p0.Skins).Select(Path.GetFileName).Where(d => char.IsLetter(d![0])).OrderBy(d => d!.Length).ThenBy(d => d)
    .Where(d => lazerSkins.Any(n => n == d || n.EndsWith($" [{d}]")) && Directory.EnumerateFiles(Path.Combine(p0.Skins, d!), "*.png").Any()).Take(3);
foreach (var skin in bothSkins)
    File.AppendAllText(Directory.EnumerateFiles(Path.Combine(p0.Skins, skin!), "*.png").First(), "x");

AppBuilder.Configure<TestApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
var config = AppConfig.Load();
config.LazerDir = lazerDir; config.StableDir = stableDir; config.Language = "zh-Hant"; config.AutostartInitialized = true;
config.Save();
L.Set(config.Language);
using var service = new SyncService(() => config);

void pump(double s) { var until = DateTime.UtcNow.AddSeconds(s); while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(15); } }
// Paths show the usual install locations, not the test copy (or the user's name).
void tidy(Window w)
{
    foreach (var t in w.GetVisualDescendants().OfType<TextBlock>()) if (t.Text?.Contains(root) == true) t.Text = t.Text.Replace(lazerDir, "~/.local/share/osu").Replace(stableDir, "~/.local/share/osu-wine/osu!");
    foreach (var t in w.GetVisualDescendants().OfType<TextBox>()) if (t.Text?.Contains(root) == true) t.Text = t.Text.Replace(lazerDir, "~/.local/share/osu").Replace(stableDir, "~/.local/share/osu-wine/osu!");
}
void snap(Window w, string name, double settle = 0.4, bool now = false)
{
    if (now) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); goto render; }
    pump(settle);
    // Showing other paths in the folder boxes re-runs their checks: put the messages and buttons back as they were.
    var texts = w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.FindAncestorOfType<TextBox>() == null).Select(t => (t, t.Text, t.IsVisible, t.Foreground)).ToList();
    var buttons = w.GetVisualDescendants().OfType<Button>().Select(b => (b, b.IsEnabled)).ToList();
    tidy(w); pump(0.2);
    // Only where something changed: writing back an unchanged inherited value would pin it (a tab header would keep its color after the tab changes).
    foreach (var (t, text, vis, fg) in texts)
    {
        if (t.Text != text) t.Text = text;
        if (t.IsVisible != vis) t.IsVisible = vis;
        if (t.Foreground != fg) t.Foreground = fg;
    }
    foreach (var (b, en) in buttons) if (b.IsEnabled != en) b.IsEnabled = en;
    pump(0.2); tidy(w); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    render:
    var size = w.ClientSize;
    using var rtb = new RenderTargetBitmap(new PixelSize((int)(size.Width * 2), (int)(size.Height * 2)), new Vector(192, 192));
    rtb.Render(w);
    rtb.Save(Path.Combine(outDir, name + ".png"));
    Console.WriteLine($"{DateTime.Now:HH:mm:ss} {name} status={service.Status}");
}
void click(Window w, string text)
{
    var b = w.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
    b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}

var flags = BindingFlags.NonPublic | BindingFlags.Instance;
var wiz = new Wizard(config, service);
int page() => (int)typeof(Wizard).GetField("page", flags)!.GetValue(wiz)!;
void tick() => ((Action)typeof(Wizard).GetField("update", flags)!.GetValue(wiz)!)();
wiz.Show();
pump(1.2); snap(wiz, "1-hello");
typeof(Wizard).GetMethod("showFolders", flags)!.Invoke(wiz, null);
pump(1); tick(); snap(wiz, "2-folders");
click(wiz, "下一步");
var t0 = DateTime.UtcNow;
while (service.FirstSync == null && DateTime.UtcNow - t0 < TimeSpan.FromMinutes(5)) { tick(); pump(0.3); }
tick(); snap(wiz, "3-ready");
click(wiz, "開始同步");
pump(0.5); click(wiz, "全部選 stable"); snap(wiz, "3-skins");
click(wiz, "套用");
bool shot = false;
while (page() == 3)
{
    tick(); pump(0.02);
    if (!shot && service.Progress is { } pr && pr.What.StartsWith("lazer → stable"))
    {
        // The real pass reports in bursts too fast to catch: show the page as it looks halfway through this phase.
        pump(0.5);
        typeof(SyncService).GetProperty("Progress")!.SetValue(service, ((string, int, int)?)(pr.What, pr.Total / 2, pr.Total));
        tick(); snap(wiz, "4-progress", now: true); shot = true; }
}
tick(); snap(wiz, "5-done", 1.5);
wiz.Close();

var main = new MainWindow(config, service);
main.Show();
service.RequestSync();
pump(6);
snap(main, "6-status");
var tabs = main.GetVisualDescendants().OfType<TabControl>().First();
tabs.SelectedIndex = 1;
pump(0.5);
snap(main, "7-settings");


class TestApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
        Look.Apply(Resources);
    }
}
