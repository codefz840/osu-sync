using System.Collections.Concurrent;
using System.Security.Cryptography;
using osu.Framework.Platform;
using osu.Game.Database;
using osu.Game.IO;
using osu.Game.Skinning;

namespace OsuSync.Core;

/// <summary>A stable skin folder and the lazer skin kept in step with it. Files: content hash of each file (lowercase path) at the last sync.</summary>
public class SkinPair
{
    public Guid Lazer { get; set; }
    public Dictionary<string, string> Files { get; set; } = new();
}

/// <summary>A skin both games have that differed when first paired: waits for the user to pick the side to keep.</summary>
/// <param name="StableTime">Newest of the differing files on that side; null when that side only lacks files.</param>
public record SkinConflict(string Folder, DateTime? StableTime, DateTime? LazerTime, int StableExtra, int LazerExtra);

public enum SkinSide { Stable, Lazer }

/// <param name="Target">The side that gets written.</param>
public record SkinChange(string Key, SkinSide Target, bool Delete);

/// <summary>
/// Keeps old-style skins in step, file by file. Rules (the user's): skins only lazer has stay there; stable-only ones are added to lazer;
/// a change on either side is copied over (both changed: the newer edit); a skin deleted on one side goes to the other side's trash.
/// skin.ini is stable's (lazer rewrites it on import), the .json layouts are lazer's: neither is ever copied the other way.
/// Never hardlinks: skin files are edited in place.
/// </summary>
public class SkinSync(SyncPaths p, SyncState st, SyncReport rep)
{
    const string ini = "skin.ini";
    static readonly string legacy = $"{typeof(LegacySkin).FullName}, {typeof(LegacySkin).Assembly.GetName().Name}"; // lazer's InstantiationInfo form

    record Update(SkinPair Pair, Guid Skin, string Folder, List<SkinChange> Changes, Dictionary<string, (string Path, string Hash)> Stable);

    readonly List<Update> lazerUpdates = new();
    readonly List<(string Folder, Guid Skin)> lazerDeletes = new();
    readonly List<string> lazerImports = new();

    /// <summary>Work that needs lazer closed (it was, when this was planned).</summary>
    public bool LazerWork => lazerUpdates.Count + lazerDeletes.Count + lazerImports.Count > 0;

    /// <summary>Stable-only skins this pass adds to lazer (counted in a dry run too).</summary>
    public int NewForLazer => lazerImports.Count;

    /// <param name="write">false: only count (and fill <see cref="SyncReport.SkinConflicts"/>); nothing is written, the state is the caller's to drop.</param>
    public void Run(LazerSnapshot lz, Trash? stableTrash, bool lazerRunning, Func<string, bool>? feedLazer, bool write = true)
    {
        if (!Directory.Exists(p.Skins)) return;
        var folders = Directory.GetDirectories(p.Skins).Select(d => Path.GetFileName(d)).Where(n => !n.StartsWith('.')).ToHashSet();
        foreach (string gonePick in st.SkinChoices.Keys.Where(k => !folders.Contains(k)).ToList()) st.SkinChoices.Remove(gonePick);
        var lazer = lz.Realm.All<SkinInfo>().Where(s => !s.DeletePending && !s.Protected).ToList()
                      .Where(s => s.InstantiationInfo == legacy)
                      .ToDictionary(s => s.ID, s => (s.Name, s.Creator, Files: files(s)));

        var gone = st.Skins.Where(kv => !folders.Contains(kv.Key) || !lazer.ContainsKey(kv.Value.Lazer)).ToList();
        if (gone.Count > 5 && gone.Count > st.Skins.Count / 2)
            rep.Event(L.T($"⚠ 一次少了 {gone.Count} 個已同步的 skin，數量異常，這次先不刪除另一邊對應的 skin", $"⚠ 一次少了 {gone.Count} 个已同步的 skin，数量异常，这次先不删除另一边对应的 skin", $"⚠ {gone.Count} synced skins vanished at once, which looks wrong; their copies on the other side are kept this time"));
        else
        {
            foreach (var (folder, pair) in gone)
            {
                if (!folders.Contains(folder) && lazer.ContainsKey(pair.Lazer))
                {
                    if (lazerRunning) rep.SkinsWaiting++;
                    else lazerDeletes.Add((folder, pair.Lazer));
                    continue;
                }
                if (folders.Remove(folder) && write) // gone from this pass either way: it is not a new skin for lazer
                {
                    stableTrash!.Move(Path.Combine(p.Skins, folder));
                    rep.SkinsToStable++;
                    rep.Event(L.T($"[stable] skin 移到回收區（lazer 已刪除）：{folder}", $"[stable] skin 移到回收站（lazer 已删除）：{folder}", $"[stable] Skin moved to trash (deleted in lazer): {folder}"));
                }
                st.Skins.Remove(folder);
            }
        }

        foreach (var (folder, pair) in st.Skins.ToList())
            if (folders.Contains(folder) && lazer.TryGetValue(pair.Lazer, out var skin))
                sync(lz, folder, pair, pair.Lazer, skin.Files, stableTrash, lazerRunning, write);

        var paired = st.Skins.Values.Select(x => x.Lazer).ToHashSet();
        var loose = folders.Where(f => !st.Skins.ContainsKey(f)).ToHashSet();
        foreach (var (id, skin) in lazer.Where(kv => !paired.Contains(kv.Key)))
        {
            // lazer names a skin imported from a folder "{name in skin.ini} [{folder}]" (just the name when they match), and exports
            // it as "{name} ({creator})". Several folders can fit (an original and an export): the closest in content wins.
            var candidates = loose.Where(f => skin.Name == f || skin.Name.EndsWith($" [{f}]") || $"{skin.Name} ({skin.Creator})" == f).ToList();
            if (candidates.Count == 0) continue;
            var lh = skin.Files.ToDictionary(kv => kv.Key, kv => kv.Value.Hash);
            var (folder, stable) = candidates.Select(f => (f, stableFiles(Path.Combine(p.Skins, f))))
                                             .MinBy(c => Differs(c.Item2.ToDictionary(kv => kv.Key, kv => kv.Value.Hash), lh)?.Count ?? 0);
            loose.Remove(folder);
            st.SkinsFedToLazer.Remove(folder);
            var sh = stable.ToDictionary(kv => kv.Key, kv => kv.Value.Hash);
            Dictionary<string, string> start;
            if (Differs(sh, lh) is not { } diff) start = sh;
            else if (st.SkinChoices.TryGetValue(folder, out bool stableWins)) start = stableWins ? lh : sh; // the chosen side wins every difference
            else
            {
                DateTime? newest(IEnumerable<DateTime> t) => t.Any() ? t.Max() : null;
                rep.SkinConflicts.Add(new SkinConflict(folder,
                    newest(diff.Where(stable.ContainsKey).Select(k => File.GetLastWriteTime(stable[k].Path))),
                    newest(diff.Where(skin.Files.ContainsKey).Select(k => File.GetLastWriteTime(lz.FilePath(skin.Files[k].Hash)))),
                    diff.Count(k => !skin.Files.ContainsKey(k)), diff.Count(k => !stable.ContainsKey(k))));
                continue;
            }

            var pair = st.Skins[folder] = new SkinPair { Lazer = id, Files = start };
            st.SkinChoices.Remove(folder);
            sync(lz, folder, pair, id, skin.Files, stableTrash, lazerRunning, write);
        }

        foreach (string folder in loose.Order()) newSkin(folder, lazerRunning, feedLazer, write);
    }

    void newSkin(string folder, bool lazerRunning, Func<string, bool>? feedLazer, bool write)
    {
        if (!Directory.EnumerateFiles(Path.Combine(p.Skins, folder), "*", SearchOption.AllDirectories).Any()) return;
        if (!lazerRunning)
        {
            lazerImports.Add(folder); // also one fed earlier that lazer didn't take
            return;
        }
        if (st.SkinsFedToLazer.Contains(folder)) return; // lazer is importing it: claimed by name next pass
        if (feedLazer == null || !write)
        {
            rep.SkinsWaiting++;
            return;
        }

        // lazer only shows a "click to view" notification for it: the skin in use doesn't change.
        string dir = Path.Combine(p.Skins, folder);
        string osk = Path.Combine(p.DataDir, "feed", folder + ".osk");
        GameFeeder.WriteOsz(osk, Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(dir, f), f)));
        if (!feedLazer(osk))
        {
            File.Delete(osk);
            rep.SkinsWaiting++;
            return;
        }
        st.SkinsFedToLazer.Add(folder);
        rep.SkinsToLazer++;
        rep.Event(L.T($"[stable → lazer] skin 新增：{folder}", $"[stable → lazer] skin 添加：{folder}", $"[stable → lazer] Skin added: {folder}"));
    }

    /// <summary>Keys of the files that make the two sides differ (layouts and skin.ini left out), or null if none.</summary>
    public static List<string>? Differs(IReadOnlyDictionary<string, string> stable, IReadOnlyDictionary<string, string> lazer)
    {
        var diff = stable.Keys.Union(lazer.Keys).Where(k => k != ini && stable.GetValueOrDefault(k) != lazer.GetValueOrDefault(k)).ToList();
        return diff.Count == 0 ? null : diff;
    }

    /// <summary>
    /// What to write so both sides match again. A side whose file still equals the base takes the other side's version; when both
    /// changed, an edit beats a deletion, and between two edits <paramref name="newer"/> picks.
    /// </summary>
    public static List<SkinChange> Diff(IReadOnlyDictionary<string, string> b, IReadOnlyDictionary<string, string> s, IReadOnlyDictionary<string, string> l, Func<string, SkinSide> newer)
    {
        var changes = new List<SkinChange>();
        foreach (string k in b.Keys.Union(s.Keys).Union(l.Keys))
        {
            string? bh = b.GetValueOrDefault(k), sh = s.GetValueOrDefault(k), lh = l.GetValueOrDefault(k);
            if (sh == lh) continue;
            var winner = lh == bh ? SkinSide.Stable : sh == bh ? SkinSide.Lazer : sh == null ? SkinSide.Lazer : lh == null ? SkinSide.Stable : newer(k);
            changes.Add(new SkinChange(k, winner == SkinSide.Stable ? SkinSide.Lazer : SkinSide.Stable, (winner == SkinSide.Stable ? sh : lh) == null));
        }
        return changes;
    }

    void sync(LazerSnapshot lz, string folder, SkinPair pair, Guid id, Dictionary<string, (string Name, string Hash)> lazerFiles,
              Trash? stableTrash, bool lazerRunning, bool write)
    {
        string dir = Path.Combine(p.Skins, folder);
        var stable = stableFiles(dir);
        var s = stable.ToDictionary(kv => kv.Key, kv => kv.Value.Hash);
        var l = lazerFiles.ToDictionary(kv => kv.Key, kv => kv.Value.Hash);
        // lazer's skin.ini is lazer's rewrite of stable's: it never counts as a change.
        if (pair.Files.TryGetValue(ini, out string? baseIni)) l[ini] = baseIni;
        else l.Remove(ini);

        var changes = Diff(pair.Files, s, l, k => File.GetLastWriteTimeUtc(stable[k].Path) >= File.GetLastWriteTimeUtc(lz.FilePath(lazerFiles[k].Hash)) ? SkinSide.Stable : SkinSide.Lazer);
        foreach (string k in s.Keys.Where(k => s[k] == l.GetValueOrDefault(k))) pair.Files[k] = s[k];
        foreach (string k in pair.Files.Keys.Where(k => !s.ContainsKey(k) && !l.ContainsKey(k)).ToList()) pair.Files.Remove(k);

        var toStable = changes.Where(c => c.Target == SkinSide.Stable).ToList();
        if (toStable.Count > 0 && write)
        {
            try
            {
                foreach (var c in toStable)
                {
                    string path = stable.TryGetValue(c.Key, out var f) ? f.Path : Path.Combine(dir, lazerFiles[c.Key].Name);
                    if (File.Exists(path)) stableTrash!.Move(path, Path.Combine("skin-files", folder, c.Key));
                    if (c.Delete) pair.Files.Remove(c.Key);
                    else
                    {
                        rep.Linker.Link(lz.FilePath(lazerFiles[c.Key].Hash), path, allowHardlink: false);
                        pair.Files[c.Key] = lazerFiles[c.Key].Hash;
                    }
                }
                rep.SkinsToStable++;
                rep.Event(L.T($"[lazer → stable] skin 更新：{folder}（{toStable.Count} 個檔案）", $"[lazer → stable] skin 更新：{folder}（{toStable.Count} 个文件）", $"[lazer → stable] Skin updated: {folder} ({toStable.Count} files)"));
            }
            catch (IOException e) { rep.Add(L.T($"skin {folder} 寫入 stable 失敗，下次再試：{e.Message}", $"skin {folder} 写入 stable 失败，下次再试：{e.Message}", $"Couldn't write skin {folder} to stable, will try again next time: {e.Message}")); } // e.g. locked by stable on Windows
        }

        var toLazer = changes.Where(c => c.Target == SkinSide.Lazer).ToList();
        if (toLazer.Count == 0) return;
        if (lazerRunning) rep.SkinsWaiting++;
        else lazerUpdates.Add(new Update(pair, id, folder, toLazer, stable));
    }

    /// <summary>Writes what <see cref="Run"/> planned for lazer. lazer must be closed; called inside the pass's realm session.</summary>
    public void ApplyLazer(Storage storage, RealmAccess realm, Trash lazerTrash)
    {
        var files = new ModelManager<SkinInfo>(storage, realm);
        var hasher = new SkinImporter(storage, realm, null!); // only for ComputeHash, which reads files, not skin resources

        foreach (var (folder, id) in lazerDeletes)
        {
            realm.Write(r =>
            {
                var skin = r.Find<SkinInfo>(id);
                if (skin == null) return;
                foreach (var f in skin.Files.Where(f => File.Exists(LazerSnapshot.BlobPath(p.LazerDir, f.File.Hash)))) rep.Linker.Link(LazerSnapshot.BlobPath(p.LazerDir, f.File.Hash), Path.Combine(lazerTrash.BatchDir, "Skins", folder, f.Filename));
                skin.DeletePending = true;
            });
            st.Skins.Remove(folder);
            rep.SkinsToLazer++;
            rep.Event(L.T($"[lazer] skin 移到回收區（stable 已刪除）：{folder}", $"[lazer] skin 移到回收站（stable 已删除）：{folder}", $"[lazer] Skin moved to trash (deleted in stable): {folder}"));
        }

        foreach (var u in lazerUpdates)
        {
            if (rep.Paused) return; // the rest is planned again by the next pass
            realm.Write(r =>
            {
                var skin = r.Find<SkinInfo>(u.Skin);
                if (skin == null) return;
                foreach (var c in u.Changes)
                {
                    var usage = skin.Files.AsEnumerable().FirstOrDefault(f => key(f.Filename) == c.Key);
                    if (usage != null && File.Exists(LazerSnapshot.BlobPath(p.LazerDir, usage.File.Hash))) rep.Linker.Link(LazerSnapshot.BlobPath(p.LazerDir, usage.File.Hash), Path.Combine(lazerTrash.BatchDir, "skin-files", u.Folder, c.Key));
                    if (c.Delete)
                    {
                        if (usage != null) files.DeleteFile(skin, usage, r);
                        u.Pair.Files.Remove(c.Key);
                        continue;
                    }
                    intoStore(storage, u.Stable[c.Key].Path, u.Stable[c.Key].Hash);
                    using (var fs = File.OpenRead(u.Stable[c.Key].Path))
                    {
                        if (usage != null) files.ReplaceFile(usage, fs, r);
                        else files.AddFile(skin, fs, c.Key, r);
                    }
                    u.Pair.Files[c.Key] = u.Stable[c.Key].Hash;
                }
                skin.Hash = hasher.ComputeHash(skin);
            });
            rep.SkinsToLazer++;
            rep.Event(L.T($"[stable → lazer] skin 更新：{u.Folder}（{u.Changes.Count} 個檔案）", $"[stable → lazer] skin 更新：{u.Folder}（{u.Changes.Count} 个文件）", $"[stable → lazer] Skin updated: {u.Folder} ({u.Changes.Count} files)"));
        }

        foreach (string folder in lazerImports)
        {
            if (rep.Paused) return;
            string dir = Path.Combine(p.Skins, folder);
            var id = Import(storage, realm, dir, folder);
            st.SkinsFedToLazer.Remove(folder);
            st.Skins[folder] = new SkinPair { Lazer = id, Files = stableFiles(dir).ToDictionary(kv => kv.Key, kv => kv.Value.Hash) };
            rep.SkinsToLazer++;
            rep.Event(L.T($"[stable → lazer] skin 新增：{folder}", $"[stable → lazer] skin 添加：{folder}", $"[stable → lazer] Skin added: {folder}"));
        }
    }

    /// <summary>Adds a skin folder to lazer as lazer's importer would, but keeps skin.ini as it is (the importer rewrites it).</summary>
    public static Guid Import(Storage storage, RealmAccess realm, string dir, string folder)
    {
        SkinConfiguration? config = null;
        string iniPath = Directory.EnumerateFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals(ini, StringComparison.OrdinalIgnoreCase)) ?? "";
        if (File.Exists(iniPath))
        {
            using var reader = new LineBufferedReader(File.OpenRead(iniPath));
            config = new LegacySkinDecoder().Decode(reader);
        }
        string name = string.IsNullOrEmpty(config?.SkinInfo.Name) ? folder : config.SkinInfo.Name;
        if (name != folder) name = $"{name} [{folder}]";

        var files = new ModelManager<SkinInfo>(storage, realm);
        var hasher = new SkinImporter(storage, realm, null!);
        return realm.Write(r =>
        {
            var skin = r.Add(new SkinInfo(name, config?.SkinInfo.Creator ?? "", legacy));
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                using (var h = File.OpenRead(f)) intoStore(storage, f, Convert.ToHexStringLower(SHA256.HashData(h)));
                using var fs = File.OpenRead(f);
                files.AddFile(skin, fs, Path.GetRelativePath(dir, f).Replace('\\', '/'), r);
            }
            skin.Hash = hasher.ComputeHash(skin);
            return skin.ID;
        });
    }

    /// <summary>
    /// Places a stable file in lazer's store as a reflink before lazer's AddFile, which keeps a stored file whose content checks out
    /// instead of copying it. No hardlink: an in-place edit in stable would change lazer's copy. Without reflinks lazer copies, as before.
    /// </summary>
    static void intoStore(Storage storage, string file, string hash)
    {
        string blob = LazerSnapshot.BlobPath(storage.GetFullPath("."), hash);
        if (!File.Exists(blob)) new Linker().Link(file, blob, allowHardlink: false);
    }

    static string key(string relative) => relative.Replace('\\', '/').ToLowerInvariant();

    static bool layout(string k) => k.EndsWith(".json", StringComparison.Ordinal);

    static Dictionary<string, (string Name, string Hash)> files(SkinInfo s)
    {
        var d = new Dictionary<string, (string, string)>();
        foreach (var f in s.Files)
            if (!layout(key(f.Filename))) d.TryAdd(key(f.Filename), (f.Filename, f.File.Hash));
        return d;
    }

    // Hashing every skin file each pass would read gigabytes: a file is hashed again only when its size or time changes.
    static readonly ConcurrentDictionary<string, (long Size, DateTime Time, string Hash)> hashes = new();

    static Dictionary<string, (string Path, string Hash)> stableFiles(string dir)
    {
        var d = new Dictionary<string, (string, string)>();
        foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            string k = key(Path.GetRelativePath(dir, fi.FullName));
            if (layout(k) || d.ContainsKey(k)) continue;
            if (!hashes.TryGetValue(fi.FullName, out var h) || h.Size != fi.Length || h.Time != fi.LastWriteTimeUtc)
            {
                using var fs = fi.OpenRead();
                hashes[fi.FullName] = h = (fi.Length, fi.LastWriteTimeUtc, Convert.ToHexStringLower(SHA256.HashData(fs)));
            }
            d[k] = (fi.FullName, h.Hash);
        }
        return d;
    }
}
