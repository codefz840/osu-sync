using System.Text.Json;
using osu.Game.Collections;
using OsuSync.Core.Stable;

namespace OsuSync.Core;

/// <summary>What the first sync of a folder pair would do. Byte counts are only measured when the folders can't share files by links.</summary>
public record FirstSyncPreview(string PairId, int ToStable, int ToLazer, bool CanLink, long BytesToStable, long BytesToLazer, long FreeStable, long FreeLazer)
{
    const long headroom = 1L << 30; // leave the games room to run

    // shortcut: each direction is checked against its own drive; one drive without links (FAT/exFAT) shares its space between both copies. Sum them if that comes up.
    public bool Fits => CanLink || (BytesToStable + headroom <= FreeStable && BytesToLazer + headroom <= FreeLazer);
}

/// <summary>One full sync pass. Each game's databases are only written while that game is closed.</summary>
public class SyncEngine(SyncPaths p)
{
    /// <summary>What a first pass would add each way, without changing the games (state is not saved).</summary>
    public FirstSyncPreview Preview()
    {
        var st = SyncState.Load(p.StatePath);
        var rep = new SyncReport();
        bool canLink = CanLink(p.LazerDir, p.StableDir);
        using var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir);
        var (_, stableMaps) = File.Exists(p.OsuDb) ? OsuDb.Read(p.OsuDb) : (0, new List<StableBeatmap>());
        var (toStable, bytesToStable) = new LazerToStable(p, st, lz, new Trash(p.StableDir), rep).PendingAdds(stableMaps, !canLink);
        var plan = new StableToLazer(p, st, rep).Plan(lz, stableMaps, null, null, false);
        var folders = plan.ImportFolders.Concat(plan.UpdateSets.Select(u => u.Folder)).ToList();
        long bytesToLazer = canLink ? 0 : folders.Sum(f => new DirectoryInfo(Path.Combine(p.Songs, f)).EnumerateFiles("*", SearchOption.AllDirectories).Sum(fi => fi.Length));
        return new FirstSyncPreview(p.PairId, toStable, folders.Count, canLink, bytesToStable, bytesToLazer,
            new DriveInfo(p.StableDir).AvailableFreeSpace, new DriveInfo(p.LazerDir).AvailableFreeSpace);
    }

    /// <summary>Whether files can be shared between the two folders (same filesystem with reflinks or hardlinks), by trying it on a scratch file.</summary>
    public static bool CanLink(string lazerDir, string stableDir)
    {
        string src = Path.Combine(lazerDir, ".osu-sync-linktest"), dst = Path.Combine(stableDir, ".osu-sync-linktest");
        try
        {
            File.Delete(dst);
            File.WriteAllText(src, "x");
            return new Linker().Link(src, dst) != LinkKind.Copy;
        }
        finally
        {
            File.Delete(src);
            File.Delete(dst);
        }
    }

    public SyncReport Run(bool lazerRunning, bool stableRunning, Action<string, int, int>? progress = null)
    {
        var rep = new SyncReport { Progress = progress };
        var st = SyncState.Load(p.StatePath);
        var stableTrash = new Trash(p.StableDir);
        var lazerTrash = new Trash(p.LazerDir);
        stableTrash.Purge();
        GameFeeder.CleanOld(Path.Combine(p.DataDir, "feed"));
        lazerTrash.Purge();

        using (var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir))
        {
            var (osuDbVersion, stableMaps) = File.Exists(p.OsuDb) ? OsuDb.Read(p.OsuDb) : (20150203, new List<StableBeatmap>());
            var l2s = new LazerToStable(p, st, lz, stableTrash, rep);
            l2s.Beatmaps(stableMaps, stableRunning, stableRunning ? GameFeeder.ForStable(p.StableDir) : null);

            Dictionary<string, List<StableScore>>? stableScores = null;
            CollectionResult? collections = null;
            Dictionary<string, CollectionState>? collectionBase = null;
            // Linking can take a while: a game opened meanwhile must not have its databases written under it.
            if (!stableRunning && GameDetector.Detect(p.StableDir).Stable)
            {
                stableRunning = rep.Interrupted = true;
                rep.Notice("stable 在同步途中被開啟，已暫停寫入 stable：新圖譜在選歌畫面按 F5（或重開 stable）就會出現，分數和收藏夾等 stable 關閉後再同步");
            }
            if (!stableRunning)
            {
                l2s.RegisterInOsuDb(stableMaps);
                l2s.Scores();
                if (File.Exists(p.ScoresDb)) stableScores = ScoresDb.Read(p.ScoresDb).ByBeatmap;

                if (!lazerRunning)
                {
                    var (cv, stableCols) = File.Exists(p.CollectionDb) ? CollectionDb.Read(p.CollectionDb) : (osuDbVersion, new List<StableCollection>());
                    collectionBase = JsonSerializer.Deserialize<Dictionary<string, CollectionState>>(JsonSerializer.Serialize(st.Collections));
                    var lazerCols = lz.Realm.All<BeatmapCollection>().ToList().Select(c => (c.Name, (IEnumerable<string>)c.BeatmapMD5Hashes.ToList()));
                    collections = CollectionSync.Merge(st, lazerCols, stableCols);
                    if (collections.StableChanged) CollectionSync.WriteStable(p.CollectionDb, cv, stableCols, collections, stableTrash);
                    rep.CollectionsChanged = collections.LazerChanged || collections.StableChanged;
                }
            }

            var s2l = new StableToLazer(p, st, rep);
            var plan = s2l.Plan(lz, stableMaps, stableScores, collections, lazerRunning);
            if (!lazerRunning)
            {
                if (plan.Any && !s2l.Apply(plan, lazerTrash, () => GameDetector.Detect(p.StableDir).Lazer))
                {
                    // lazer didn't get the merged collections: keep the old merge base, or the next pass reads their absence as deletions.
                    if (collectionBase != null) st.Collections = collectionBase;
                    rep.Interrupted = true;
                    rep.Notice("lazer 在同步途中被開啟，已暫停寫入 lazer：" +
                               (rep.PendingForLazer > 0 ? $"剩下 {rep.PendingForLazer} 個圖譜會在 lazer 關閉後繼續匯入" : "分數和收藏夾會在 lazer 關閉後同步"));
                }
            }
            else if (plan.ImportFolders.Count + plan.UpdateSets.Count > 0)
            {
                rep.PendingForLazer = s2l.FeedLazer(plan, GameFeeder.ForLazer(p.StableDir));
                if (rep.PendingForLazer > 0)
                    rep.Notice($"stable 有 {rep.PendingForLazer} 個新圖譜要等 lazer 關閉才匯入，之後重開 lazer 就會出現");
            }

            if (!stableRunning) l2s.DedupeFed();
        }

        if (rep.ScoresAdded > 0) rep.Event($"[lazer → stable] 新增 {rep.ScoresAdded} 筆分數");
        if (rep.ScoresRemoved > 0) rep.Event($"[stable] 移除 {rep.ScoresRemoved} 筆分數（lazer 已刪除）");
        if (rep.ScoresImported > 0) rep.Event($"[stable → lazer] 新增 {rep.ScoresImported} 筆分數");
        if (rep.ScoresSkippedMods > 0) rep.Event($"{rep.ScoresSkippedMods} 筆 lazer 分數用了 stable 沒有的 mod，沒有同步到 stable");
        if (rep.CollectionsChanged) rep.Event("[收藏夾] 兩邊已合併");
        rep.FinishEvents();

        st.SavedBytes += rep.Linker.BytesByKind[LinkKind.Hardlink] + rep.Linker.BytesByKind[LinkKind.Reflink];
        if (rep.ChangeSummary() is { } change)
        {
            st.LastChangeAt = DateTime.Now;
            st.LastChange = change;
        }
        rep.LastChangeAt = st.LastChangeAt;
        rep.LastChange = st.LastChange;
        rep.TotalSavedBytes = st.SavedBytes;

        // Saved only after everything succeeded: on an exception the next run recomputes from the last good state.
        st.Save(p.StatePath);
        return rep;
    }
}
