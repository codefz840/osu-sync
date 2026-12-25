using System.Security.Cryptography;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Formats;
using osu.Game.Database;
using osu.Game.IO;
using osu.Game.IO.Archives;
using osu.Game.Online.API;
using osu.Game.Overlays.Notifications;
using osu.Game.Rulesets;
using osu.Game.Scoring;
using osu.Game.Scoring.Legacy;
using OsuSync.Core.Stable;

namespace OsuSync.Core;

/// <summary>What stable has that lazer should get. Computed from the read-only snapshot, so nothing opens the live realm unless there's work.</summary>
public class StableToLazerPlan
{
    public readonly List<string> ImportFolders = new();
    public readonly Dictionary<string, List<string>> FolderMd5s = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>New stable folders holding a newer version of a set lazer has: imported the way lazer's own "update" does.</summary>
    public readonly List<(string Folder, Guid LazerId)> UpdateSets = new();
    public readonly List<(string Folder, Guid LazerId)> DeleteSets = new();
    public readonly List<StableScore> ImportScores = new();
    public CollectionResult? Collections;
    public SkinSync? Skins;

    public bool Any => ImportFolders.Count + UpdateSets.Count + DeleteSets.Count + ImportScores.Count > 0 || Collections?.LazerChanged == true || Skins?.LazerWork == true;
}

public class StableToLazer(SyncPaths p, SyncState st, SyncReport rep)
{
    const double max_delete_share = 0.5;

    /// <param name="stableScores">null while stable runs (its scores.db is stale then).</param>
    /// <param name="collections">merge result, only when both games are closed.</param>
    /// <param name="lazerRunning">Folders handed to a running lazer are waited for; once it's closed, unclaimed ones are imported directly.</param>
    /// <param name="beatmaps">false: no folder is scanned, imported or deleted, so scores attach only to maps lazer already has.</param>
    public StableToLazerPlan Plan(LazerSnapshot lz, IReadOnlyList<StableBeatmap> stableMaps, Dictionary<string, List<StableScore>>? stableScores,
                                  CollectionResult? collections, bool lazerRunning, bool beatmaps = true)
    {
        var plan = new StableToLazerPlan { Collections = collections };
        var lazerSets = lz.Realm.All<BeatmapSetInfo>().Where(s => !s.DeletePending).ToList();
        var lazerMd5 = lazerSets.SelectMany(s => s.Beatmaps).Select(b => b.MD5Hash).ToHashSet();
        var lazerSetByMd5 = lazerSets.SelectMany(s => s.Beatmaps.Select(b => (b.MD5Hash, s.ID))).GroupBy(x => x.MD5Hash).ToDictionary(g => g.Key, g => g.First().ID);
        var lazerBySetId = lazerSets.Where(s => s.OnlineID > 0).GroupBy(s => s.OnlineID).ToDictionary(g => g.Key, g => g.First());
        // On the first scan every folder is old: a same-ID pair is two versions the user already had. Later, a folder that
        // shows up with a set ID lazer has but different content was just downloaded in stable, i.e. an update.
        bool firstScan = !st.StableScanned;
        var liveIds = lazerSets.Select(s => s.ID).ToHashSet();
        var ours = st.LazerSetsInStable.Values.Select(x => x.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var incomingMd5 = new HashSet<string>();
        var dbByFolder = stableMaps.GroupBy(m => m.Folder, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (string dir in beatmaps ? Directory.EnumerateDirectories(p.Songs) : [])
        {
            string folder = Path.GetFileName(dir);
            if (ours.Contains(folder) || st.StableFoldersInLazer.ContainsKey(folder) || st.KnownStableFolders.Contains(folder)) continue;

            if (st.FailedStableFolders.TryGetValue(folder, out var failedAt))
            {
                if (failedAt == newestWrite(dir)) continue;
                st.FailedStableFolders.Remove(folder);
            }

            // Folders stable hasn't scanned yet aren't in osu!.db: read their .osu files ourselves.
            List<string> md5s;
            int setId;
            if (dbByFolder.TryGetValue(folder, out var maps))
            {
                md5s = maps.Select(m => m.Md5).ToList();
                setId = maps.FirstOrDefault(m => m.SetId > 0)?.SetId ?? 0;
            }
            else
            {
                var osuFiles = Directory.EnumerateFiles(dir, "*.osu").ToList();
                md5s = osuFiles.Select(fileMd5).ToList();
                setId = osuFiles.Select(osuSetId).FirstOrDefault(x => x > 0);
            }
            if (md5s.Count == 0) continue;

            if (st.FedToLazer.ContainsKey(folder))
            {
                if (md5s.All(lazerMd5.Contains))
                {
                    // lazer imported what we handed it: that set is the tool's, and stable's copy gets deduplicated.
                    // The set holding all of them: a fed update can share unchanged difficulties with lazer's older version.
                    var id = lazerSets.Where(s => md5s.All(m => s.Beatmaps.Any(b => b.MD5Hash == m))).MaxBy(s => s.DateAdded)?.ID ?? lazerSetByMd5[md5s[0]];
                    st.StableFoldersInLazer[folder] = id;
                    st.KnownLazerSets.Add(id);
                    st.DedupePending[folder] = id;
                    st.FedToLazer.Remove(folder);
                    continue;
                }
                if (lazerRunning) continue;
                st.FedToLazer.Remove(folder); // lazer closed without importing it: import directly below
            }

            // Same online set ID in lazer = another version of the same map: importing it makes lazer replace its own version.
            if (!firstScan && setId > 0 && lazerBySetId.TryGetValue(setId, out var older) && !md5s.All(lazerMd5.Contains))
            {
                plan.UpdateSets.Add((folder, older.ID));
                plan.FolderMd5s[folder] = md5s;
            }
            else if (md5s.Any(lazerMd5.Contains) || (setId > 0 && lazerBySetId.ContainsKey(setId)))
                st.KnownStableFolders.Add(folder);
            else
            {
                plan.ImportFolders.Add(folder);
                plan.FolderMd5s[folder] = md5s;
                incomingMd5.UnionWith(md5s);
            }
        }

        st.StableScanned |= beatmaps; // the first real scan still treats same-ID pairs as versions the user already had

        var gone = st.StableFoldersInLazer.Where(kv => beatmaps && !Directory.Exists(Path.Combine(p.Songs, kv.Key)) && liveIds.Contains(kv.Value)).ToList();
        if (gone.Count > 20 && gone.Count > st.StableFoldersInLazer.Count * max_delete_share)
            rep.Event(L.T($"⚠ stable 一次少了 {gone.Count} 個已同步的圖譜，數量異常，這次先不刪除 lazer 裡對應的圖譜", $"⚠ stable 一次少了 {gone.Count} 个已同步的谱面，数量异常，这次先不删除 lazer 里对应的谱面", $"⚠ {gone.Count} synced maps vanished from stable at once, which looks wrong; their copies in lazer are kept this time"));
        else
            plan.DeleteSets.AddRange(gone.Select(kv => (kv.Key, kv.Value)));

        if (stableScores != null)
        {
            var lazerScores = lz.Realm.All<ScoreInfo>().ToList()
                                .Where(s => s.BeatmapInfo != null)
                                .Select(s => (s.BeatmapInfo!.MD5Hash, s.Date.UtcTicks / TimeSpan.TicksPerSecond)).ToHashSet();
            var written = st.LazerScoresInStable.Values.ToHashSet();
            foreach (var s in stableScores.Values.SelectMany(l => l))
            {
                string name = StableScoreFiles.ReplayFileName(s);
                if (written.Contains(name) || st.StableScoresInLazer.ContainsKey(name) || st.FailedStableScores.Contains(name)) continue;
                if (lazerScores.Contains((s.BeatmapMd5!, s.Timestamp / TimeSpan.TicksPerSecond))) continue;
                if (!File.Exists(Path.Combine(p.ReplayDir, name))) continue;
                if (!lazerMd5.Contains(s.BeatmapMd5!) && !incomingMd5.Contains(s.BeatmapMd5!)) continue; // no beatmap in lazer to attach it to
                plan.ImportScores.Add(s);
            }
        }

        return plan;
    }

    /// <summary>
    /// lazer is running: hand new stable folders to it as .osz so they show up at once (claimed by the next <see cref="Plan"/>).
    /// Updates too, by the user's choice: shown at once, but lazer imports them as another set next to the old version (whose scores stay there).
    /// Returns how many are left waiting for lazer to close.
    /// </summary>
    public int FeedLazer(StableToLazerPlan plan, Func<string, bool>? feedLazer)
    {
        var folders = plan.ImportFolders.Concat(plan.UpdateSets.Select(u => u.Folder)).ToList();
        int fed = 0;
        if (feedLazer != null && folders.Count <= GameFeeder.MaxPerPass)
        {
            foreach (string folder in folders)
            {
                string dir = Path.Combine(p.Songs, folder);
                string osz = Path.Combine(p.DataDir, "feed", folder + ".osz");
                GameFeeder.WriteOsz(osz, Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(dir, f), f)));
                if (!feedLazer(osz))
                {
                    File.Delete(osz);
                    break;
                }
                st.FedToLazer[folder] = plan.FolderMd5s[folder];
                rep.Add(L.T($"已用 .osz 交給執行中的 lazer：{folder}", $"已用 .osz 交给运行中的 lazer：{folder}", $"Handed to the running lazer as .osz: {folder}"));
                rep.SetEvent(L.T("[stable → lazer] 新增", "[stable → lazer] 添加", "[stable → lazer] Added"), folder);
                fed++;
            }
        }
        return folders.Count - fed;
    }

    /// <summary>
    /// Applies a plan to the live realm. lazer must be closed: <paramref name="lazerStarted"/> is asked again every few sets, and once it
    /// says lazer is up the rest stops (sets left go to <see cref="SyncReport.PendingForLazer"/>). False when it stopped early.
    /// </summary>
    public bool Apply(StableToLazerPlan plan, Trash lazerTrash, Func<bool> lazerStarted)
    {
        int done = 0, total = plan.ImportFolders.Count + plan.UpdateSets.Count;
        bool stopped()
        {
            if (done % 10 != 0 || !lazerStarted()) return false;
            rep.PendingForLazer = total - done;
            return true;
        }
        if (stopped()) return false;

        lazerTrash.Backup(p.Realm);
        var storage = new NativeStorage(p.LazerDir);
        using var realm = new RealmAccess(storage, "client.realm"); // purges lazer's pending deletions, as lazer itself does on startup

        foreach (var (folder, id) in plan.DeleteSets)
        {
            realm.Write(r =>
            {
                var set = r.Find<BeatmapSetInfo>(id);
                if (set == null) return;
                keepCopy(set, folder, lazerTrash);
                set.DeletePending = true;
            });
            st.StableFoldersInLazer.Remove(folder);
            rep.SetsDeletedInLazer++;
            rep.SetEvent(L.T("[lazer] 移到回收區（stable 已刪除）", "[lazer] 移到回收站（stable 已删除）", "[lazer] Moved to trash (deleted in stable)"), folder);
        }

        var importer = new BeatmapImporter(storage, realm);
        var existing = realm.Run(r => r.All<BeatmapSetInfo>().AsEnumerable().Select(x => x.ID).ToHashSet());
        foreach (string folder in plan.ImportFolders)
        {
            if (stopped()) return false;
            if (rep.Paused) break;
            rep.Progress?.Invoke(L.T("stable → lazer 匯入圖譜", "stable → lazer 导入谱面", "stable → lazer importing maps"), done++, total);
            var live = tryImport(folder, () => importer.Import(new ImportTask(Path.Combine(p.Songs, folder)), new ImportParameters { Batch = true, PreferHardLinks = true }).GetAwaiter().GetResult());
            if (live == null)
            {
                failed(folder);
                rep.Event(L.T($"⚠ [stable → lazer] 匯入失敗：{folder}", $"⚠ [stable → lazer] 导入失败：{folder}", $"⚠ [stable → lazer] Import failed: {folder}"));
                continue;
            }

            st.KnownLazerSets.Add(live.ID);
            // lazer returns its existing set for duplicate content (e.g. "Song" and "Song(1)" folders): only a new set is the tool's to delete later.
            if (!existing.Add(live.ID))
            {
                st.KnownStableFolders.Add(folder);
                continue;
            }

            st.StableFoldersInLazer[folder] = live.ID;
            rep.SetsImported++;
            rep.SetEvent(L.T("[stable → lazer] 新增", "[stable → lazer] 添加", "[stable → lazer] Added"), folder);
        }

        foreach (var (folder, id) in plan.UpdateSets)
        {
            if (stopped()) return false;
            if (rep.Paused) break;
            rep.Progress?.Invoke(L.T("stable → lazer 匯入圖譜", "stable → lazer 导入谱面", "stable → lazer importing maps"), done++, total);
            var original = realm.Run(r =>
            {
                var set = r.Find<BeatmapSetInfo>(id);
                if (set != null) keepCopy(set, L.T($"{folder}（舊版本）", $"{folder}（旧版本）", $"{folder} (old version)"), lazerTrash); // labelled: restoring it brings the old version back over the new one
                return set?.Detach();
            });
            if (original == null) continue;

            string dir = Path.Combine(p.Songs, folder);
            // lazer's own update path: carries over date added, collections and scores of unchanged difficulties.
            // shortcut: it copies changed files instead of hardlinking; updates usually only change small .osu files.
            var live = tryImport(folder, () => importer.ImportAsUpdate(new ProgressNotification(), new ImportTask(dir), original).GetAwaiter().GetResult());
            if (live == null)
            {
                failed(folder);
                rep.Event(L.T($"⚠ [stable → lazer] 更新失敗：{folder}", $"⚠ [stable → lazer] 更新失败：{folder}", $"⚠ [stable → lazer] Update failed: {folder}"));
                continue;
            }

            // lazer clears difficulty IDs that clashed with the old version (to re-fetch them online); the old one is detached now.
            realm.Write(r =>
            {
                var set = r.Find<BeatmapSetInfo>(live.ID)!;
                foreach (var b in set.Beatmaps.Where(b => b.OnlineID <= 0).ToList())
                {
                    var f = set.Files.FirstOrDefault(x => x.File.Hash == b.Hash);
                    int bid = f == null ? 0 : osuId(Path.Combine(dir, f.Filename), "BeatmapID:");
                    if (bid > 0 && !r.All<BeatmapInfo>().Any(x => x.OnlineID == bid)) b.OnlineID = bid;
                }
            });

            st.KnownLazerSets.Add(live.ID);
            st.StableFoldersInLazer[folder] = live.ID;
            rep.SetsImported++;
            rep.SetEvent(L.T("[stable → lazer] 更新成新版本（舊版本在回收區）", "[stable → lazer] 更新成新版本（旧版本在回收站）", "[stable → lazer] Updated to the new version (old one in trash)"), folder);
        }

        if (plan.ImportScores.Count > 0)
        {
            var rulesets = new ReadOnlyRulesetStore(realm.Run(r => r.All<RulesetInfo>().Where(x => x.Available).ToList().Select(x => x.Clone()).ToList()));
            var scoreImporter = new StableScoreImporter(rulesets, storage, realm);
            foreach (var s in plan.ImportScores)
            {
                if (rep.Paused) break;
                string name = StableScoreFiles.ReplayFileName(s);
                bool broken = false;
                var live = tryImport(name, () => scoreImporter.Import(new ImportTask(Path.Combine(p.ReplayDir, name)), new ImportParameters { Batch = true, PreferHardLinks = true }).GetAwaiter().GetResult(), () => broken = true);
                if (broken) st.FailedStableScores.Add(name);
                if (live == null) continue; // beatmap not in lazer yet: retried next run
                st.StableScoresInLazer[name] = live.ID;
                rep.ScoresImported++;
            }
        }

        if (plan.Collections?.LazerChanged == true)
            CollectionSync.WriteLazer(realm, plan.Collections);
        plan.Skins?.ApplyLazer(storage, realm, lazerTrash);
        return true;
    }

    /// <summary>Keeps a restorable copy of a lazer set about to be deleted: hardlinks of its files laid out as a stable folder (re-importable).</summary>
    void keepCopy(BeatmapSetInfo set, string folder, Trash lazerTrash)
    {
        foreach (var f in set.Files.Where(f => File.Exists(LazerSnapshot.BlobPath(p.LazerDir, f.File.Hash)))) // lazer may have lost some
            rep.Linker.Link(LazerSnapshot.BlobPath(p.LazerDir, f.File.Hash), Path.Combine(lazerTrash.BatchDir, folder, f.Filename));
    }

    /// <summary>One broken map or replay must not stop the rest; null when it can't be imported. Trouble with the drive or the database still ends the pass.</summary>
    T? tryImport<T>(string name, Func<T?> import, Action? broken = null) where T : class
    {
        try { return import(); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or EndOfStreamException or not (IOException or Realms.Exceptions.RealmException))
        {
            rep.Add($"{name}: {e}");
            broken?.Invoke();
            return null;
        }
    }

    void failed(string folder)
    {
        string dir = Path.Combine(p.Songs, folder);
        if (Directory.Exists(dir)) st.FailedStableFolders[folder] = newestWrite(dir);
    }

    static DateTime newestWrite(string dir) => new DirectoryInfo(dir).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Select(f => f.LastWriteTimeUtc)
                                                                    .Append(Directory.GetLastWriteTimeUtc(dir)).Max();

    static int osuSetId(string path) => osuId(path, "BeatmapSetID:");

    /// <summary>An ID (e.g. "BeatmapSetID:") from an .osu file's [Metadata] section, or 0.</summary>
    static int osuId(string path, string key)
    {
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith(key, StringComparison.Ordinal)) return int.TryParse(line.AsSpan(key.Length).Trim(), out int id) ? id : 0;
            if (line.StartsWith("[HitObjects]", StringComparison.Ordinal)) break;
        }
        return 0;
    }

        static string fileMd5(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(MD5.HashData(fs));
    }
}

/// <summary>Rulesets taken from the realm without RealmRulesetStore, which writes availability flags on construction.</summary>
class ReadOnlyRulesetStore(List<RulesetInfo> rulesets) : RulesetStore
{
    public override IEnumerable<RulesetInfo> AvailableRulesets => rulesets;
}

/// <summary>lazer's ScoreImporter, but decoding replays against beatmaps read straight from lazer's files (no BeatmapManager needed). Offline.</summary>
class StableScoreImporter(RulesetStore rulesets, Storage storage, RealmAccess realm)
    : ScoreImporter(rulesets, () => null!, storage, realm, new DummyAPIAccess())
{
    protected override ScoreInfo? CreateModel(ArchiveReader archive, ImportParameters parameters)
    {
        string name = archive.Filenames.First(f => f.EndsWith(".osr", StringComparison.OrdinalIgnoreCase));
        using var stream = archive.GetStream(name);
        try
        {
            return new ReplayDecoder(rulesets, storage, realm).Parse(stream).ScoreInfo;
        }
        catch (LegacyScoreDecoder.BeatmapNotFoundException)
        {
            return null;
        }
    }

    class ReplayDecoder(RulesetStore rulesets, Storage storage, RealmAccess realm) : LegacyScoreDecoder
    {
        protected override Ruleset GetRuleset(int rulesetId) => rulesets.GetRuleset(rulesetId)!.CreateInstance();

        protected override WorkingBeatmap GetBeatmap(string md5Hash) => realm.Run(r =>
        {
            // Realm queries can't follow BeatmapSet, so filter that part in memory.
            var info = r.All<BeatmapInfo>().Where(b => b.MD5Hash == md5Hash).AsEnumerable().FirstOrDefault(b => b.BeatmapSet?.DeletePending == false);
            if (info == null) throw new BeatmapNotFoundException(md5Hash);

            string blob = LazerSnapshot.BlobPath(storage.GetFullPath("."), info.Hash);
            if (!File.Exists(blob)) throw new BeatmapNotFoundException(md5Hash); // lazer lost it: retried once it's downloaded again
            using var reader = new LineBufferedReader(File.OpenRead(blob));
            var beatmap = Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
            beatmap.BeatmapInfo = info.Detach();
            return new FlatWorkingBeatmap(beatmap);
        });
    }
}
