using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Database;

namespace OsuSync.Core;

/// <param name="InLazer">true: a set removed from lazer (restored by re-importing, lazer must be closed). false: a stable Songs folder.</param>
public record TrashItem(bool InLazer, string Batch, string Path, string Name);

public static class TrashRestore
{
    public static List<TrashItem> List(SyncPaths p)
    {
        var items = new List<TrashItem>();
        foreach (var (root, inLazer) in new[] { (p.StableDir, false), (p.LazerDir, true) })
        {
            string dir = new Trash(root).Dir;
            if (!Directory.Exists(dir)) continue;
            foreach (string batch in Directory.EnumerateDirectories(dir).Where(b => System.IO.Path.GetFileName(b) != "backup"))
            {
                string parent = inLazer ? batch : System.IO.Path.Combine(batch, "Songs");
                if (!Directory.Exists(parent)) continue;
                items.AddRange(Directory.EnumerateDirectories(parent)
                                        .Select(d => new TrashItem(inLazer, System.IO.Path.GetFileName(batch), d, System.IO.Path.GetFileName(d))));
            }
        }
        return items.OrderByDescending(i => i.Batch).ToList();
    }

    /// <summary>
    /// stable folder: moved back into Songs. lazer set: re-imported. Either way the next sync treats it as new and mirrors it to the other game again.
    /// </summary>
    public static void Restore(SyncPaths p, TrashItem item)
    {
        if (!item.InLazer)
        {
            string dest = System.IO.Path.Combine(p.Songs, item.Name);
            if (Directory.Exists(dest)) throw new IOException($"Songs 裡已有「{item.Name}」");
            Directory.Move(item.Path, dest);
            return;
        }

        var storage = new NativeStorage(p.LazerDir);
        using (var realm = new RealmAccess(storage, "client.realm"))
        {
            var live = new BeatmapImporter(storage, realm)
                       .Import(new ImportTask(item.Path), new ImportParameters { Batch = true, PreferHardLinks = true }).GetAwaiter().GetResult();
            if (live == null) throw new IOException($"無法重新匯入「{item.Name}」");
        }
        Directory.Delete(item.Path, true);
    }
}
