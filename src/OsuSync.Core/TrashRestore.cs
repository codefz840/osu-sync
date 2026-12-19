using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Database;

namespace OsuSync.Core;

/// <param name="InLazer">true: removed from lazer (restored by re-importing, lazer must be closed). false: a stable folder.</param>
/// <param name="Skin">a skin rather than a beatmap set.</param>
public record TrashItem(bool InLazer, string Batch, string Path, string Name, bool Skin = false);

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
                // lazer sets sit at the top of a batch; skins under Skins (whole skins) and skin-files (single replaced files, not listed).
                string sets = inLazer ? batch : System.IO.Path.Combine(batch, "Songs"), skins = System.IO.Path.Combine(batch, "Skins");
                foreach (var (parent, skin) in new[] { (sets, false), (skins, true) })
                    if (Directory.Exists(parent))
                        items.AddRange(Directory.EnumerateDirectories(parent)
                                                .Where(d => skin || !inLazer || System.IO.Path.GetFileName(d) is not ("Skins" or "skin-files"))
                                                .Select(d => new TrashItem(inLazer, System.IO.Path.GetFileName(batch), d, System.IO.Path.GetFileName(d), skin)));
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
            string dest = System.IO.Path.Combine(item.Skin ? p.Skins : p.Songs, item.Name);
            if (Directory.Exists(dest)) throw new IOException(L.T($"{(item.Skin ? "Skins" : "Songs")} 裡已有「{item.Name}」", $"{(item.Skin ? "Skins" : "Songs")} 里已有“{item.Name}”", $"{(item.Skin ? "Skins" : "Songs")} already has \"{item.Name}\""));
            Directory.Move(item.Path, dest);
            return;
        }

        var storage = new NativeStorage(p.LazerDir);
        using (var realm = new RealmAccess(storage, "client.realm"))
        {
            if (item.Skin) SkinSync.Import(storage, realm, item.Path, item.Name);
            else
            {
                var live = new BeatmapImporter(storage, realm)
                           .Import(new ImportTask(item.Path), new ImportParameters { Batch = true, PreferHardLinks = true }).GetAwaiter().GetResult();
                if (live == null) throw new IOException(L.T($"無法重新匯入「{item.Name}」", $"无法重新导入“{item.Name}”", $"Couldn't import \"{item.Name}\" again"));
            }
        }
        Directory.Delete(item.Path, true);
    }
}
