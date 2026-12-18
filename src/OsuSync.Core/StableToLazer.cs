using System.Security.Cryptography;
using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Formats;
using osu.Game.Database;
using osu.Game.IO;
using osu.Game.IO.Archives;
using osu.Game.Online.API;
using osu.Game.Rulesets;
using osu.Game.Scoring;
using osu.Game.Scoring.Legacy;
using OsuSync.Core.Stable;

namespace OsuSync.Core;

/// <summary>What stable has that lazer should get. Computed from the read-only snapshot, so nothing opens the live realm unless there's work.</summary>
public class StableToLazerPlan
{
    public readonly List<string> ImportFolders = new();
    public readonly List<(string Folder, Guid LazerId)> DeleteSets = new();
    public readonly List<StableScore> ImportScores = new();
    public CollectionResult? Collections;

    public bool Any => ImportFolders.Count + DeleteSets.Count + ImportScores.Count > 0 || Collections?.LazerChanged == true;
}

public class StableToLazer(SyncPaths p, SyncState st, SyncReport rep)
{
    const double max_delete_share = 0.5;

    /// <param name="stableScores">null while stable runs (its scores.db is stale then).</param>
    /// <param name="collections">merge result, only when both games are closed.</param>
    public StableToLazerPlan Plan(LazerSnapshot lz, IReadOnlyList<StableBeatmap> stableMaps, Dictionary<string, List<StableScore>>? stableScores,
                                  CollectionResult? collections)
    {
        var plan = new StableToLazerPlan { Collections = collections };
        var lazerSets = lz.Realm.All<BeatmapSetInfo>().Where(s => !s.DeletePending).ToList();
        var lazerMd5 = lazerSets.SelectMany(s => s.Beatmaps).Select(b => b.MD5Hash).ToHashSet();
        var lazerSetIds = lazerSets.Where(s => s.OnlineID > 0).Select(s => s.OnlineID).ToHashSet();
        var liveIds = lazerSets.Select(s => s.ID).ToHashSet();
        var ours = st.LazerSetsInStable.Values.Select(x => x.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var incomingMd5 = new HashSet<string>();
        var dbByFolder = stableMaps.GroupBy(m => m.Folder, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (string dir in Directory.EnumerateDirectories(p.Songs))
        {
            string folder = Path.GetFileName(dir);
            if (ours.Contains(folder) || st.StableFoldersInLazer.ContainsKey(folder) || st.KnownStableFolders.Contains(folder)) continue;

            // Folders stable hasn't scanned yet aren't in osu!.db: hash their .osu files ourselves.
            var md5s = dbByFolder.TryGetValue(folder, out var maps)
                ? maps.Select(m => m.Md5).ToList()
                : Directory.EnumerateFiles(dir, "*.osu").Select(fileMd5).ToList();
            if (md5s.Count == 0) continue;

            int setId = maps?.FirstOrDefault(m => m.SetId > 0)?.SetId ?? 0;
            if (md5s.Any(lazerMd5.Contains) || (setId > 0 && lazerSetIds.Contains(setId)))
                st.KnownStableFolders.Add(folder);
            else
            {
                plan.ImportFolders.Add(folder);
                incomingMd5.UnionWith(md5s);
            }
        }

        var gone = st.StableFoldersInLazer.Where(kv => !Directory.Exists(Path.Combine(p.Songs, kv.Key)) && liveIds.Contains(kv.Value)).ToList();
        if (gone.Count > 20 && gone.Count > st.StableFoldersInLazer.Count * max_delete_share)
            rep.Add($"⚠ stable 少了 {gone.Count} 個已匯入 lazer 的資料夾，數量異常，本次不刪除 lazer 的對應圖組");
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
                if (written.Contains(name) || st.StableScoresInLazer.ContainsKey(name)) continue;
                if (lazerScores.Contains((s.BeatmapMd5!, s.Timestamp / TimeSpan.TicksPerSecond))) continue;
                if (!File.Exists(Path.Combine(p.ReplayDir, name))) continue;
                if (!lazerMd5.Contains(s.BeatmapMd5!) && !incomingMd5.Contains(s.BeatmapMd5!)) continue; // no beatmap in lazer to attach it to
                plan.ImportScores.Add(s);
            }
        }

        return plan;
    }

    /// <summary>Applies a plan to the live realm. lazer must be closed.</summary>
    public void Apply(StableToLazerPlan plan, Trash lazerTrash)
    {
        lazerTrash.Backup(p.Realm);
        var storage = new NativeStorage(p.LazerDir);
        using var realm = new RealmAccess(storage, "client.realm"); // purges lazer's pending deletions, as lazer itself does on startup

        foreach (var (folder, id) in plan.DeleteSets)
        {
            realm.Write(r =>
            {
                var set = r.Find<BeatmapSetInfo>(id);
                if (set == null) return;
                // Keep a restorable copy: hardlinks of the set's files laid out as a stable folder (re-importable).
                foreach (var f in set.Files)
                    rep.Linker.Link(LazerSnapshot.BlobPath(p.LazerDir, f.File.Hash), Path.Combine(lazerTrash.BatchDir, folder, f.Filename));
                set.DeletePending = true;
            });
            st.StableFoldersInLazer.Remove(folder);
            rep.SetsDeletedInLazer++;
            rep.Add($"stable 已刪除 {folder}，lazer 對應圖組移到回收區");
        }

        var importer = new BeatmapImporter(storage, realm);
        foreach (string folder in plan.ImportFolders)
        {
            var live = importer.Import(new ImportTask(Path.Combine(p.Songs, folder)), new ImportParameters { Batch = true, PreferHardLinks = true }).GetAwaiter().GetResult();
            if (live == null)
            {
                rep.Add($"匯入失敗：{folder}");
                continue;
            }

            st.StableFoldersInLazer[folder] = live.ID;
            st.KnownLazerSets.Add(live.ID);
            rep.SetsImported++;
        }

        if (plan.ImportScores.Count > 0)
        {
            var rulesets = new ReadOnlyRulesetStore(realm.Run(r => r.All<RulesetInfo>().Where(x => x.Available).ToList().Select(x => x.Clone()).ToList()));
            var scoreImporter = new StableScoreImporter(rulesets, storage, realm);
            foreach (var s in plan.ImportScores)
            {
                string name = StableScoreFiles.ReplayFileName(s);
                var live = scoreImporter.Import(new ImportTask(Path.Combine(p.ReplayDir, name)), new ImportParameters { Batch = true, PreferHardLinks = true }).GetAwaiter().GetResult();
                if (live == null) continue; // beatmap not in lazer yet: retried next run
                st.StableScoresInLazer[name] = live.ID;
                rep.ScoresImported++;
            }
        }

        if (plan.Collections?.LazerChanged == true)
            CollectionSync.WriteLazer(realm, plan.Collections);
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

            using var reader = new LineBufferedReader(File.OpenRead(LazerSnapshot.BlobPath(storage.GetFullPath("."), info.Hash)));
            var beatmap = Decoder.GetDecoder<Beatmap>(reader).Decode(reader);
            beatmap.BeatmapInfo = info.Detach();
            return new FlatWorkingBeatmap(beatmap);
        });
    }
}
