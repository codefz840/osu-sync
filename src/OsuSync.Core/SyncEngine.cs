using osu.Game.Collections;
using OsuSync.Core.Stable;

namespace OsuSync.Core;

/// <summary>One full sync pass. Each game's databases are only written while that game is closed.</summary>
public class SyncEngine(SyncPaths p)
{
    public SyncReport Run(bool lazerRunning, bool stableRunning)
    {
        var rep = new SyncReport();
        var st = SyncState.Load(p.StatePath);
        var stableTrash = new Trash(p.StableDir);
        var lazerTrash = new Trash(p.LazerDir);
        stableTrash.Purge();
        lazerTrash.Purge();

        using (var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir))
        {
            var (osuDbVersion, stableMaps) = File.Exists(p.OsuDb) ? OsuDb.Read(p.OsuDb) : (20150203, new List<StableBeatmap>());
            var l2s = new LazerToStable(p, st, lz, stableTrash, rep);
            l2s.Beatmaps(stableMaps);
            if (stableRunning && rep.SetsLinked > 0)
                rep.Add($"已把 {rep.SetsLinked} 個 lazer 新圖組放進 stable 的 Songs。stable 執行中：在選歌畫面按 F5（或重開 stable）就會出現");

            Dictionary<string, List<StableScore>>? stableScores = null;
            CollectionResult? collections = null;
            if (!stableRunning)
            {
                l2s.RegisterInOsuDb(stableMaps);
                l2s.Scores();
                if (File.Exists(p.ScoresDb)) stableScores = ScoresDb.Read(p.ScoresDb).ByBeatmap;

                if (!lazerRunning)
                {
                    var (cv, stableCols) = File.Exists(p.CollectionDb) ? CollectionDb.Read(p.CollectionDb) : (osuDbVersion, new List<StableCollection>());
                    var lazerCols = lz.Realm.All<BeatmapCollection>().ToList().Select(c => (c.Name, (IEnumerable<string>)c.BeatmapMD5Hashes.ToList()));
                    collections = CollectionSync.Merge(st, lazerCols, stableCols);
                    if (collections.StableChanged) CollectionSync.WriteStable(p.CollectionDb, cv, stableCols, collections, stableTrash);
                    rep.CollectionsChanged = collections.LazerChanged || collections.StableChanged;
                }
            }

            var s2l = new StableToLazer(p, st, rep);
            var plan = s2l.Plan(lz, stableMaps, stableScores, collections);
            if (!lazerRunning)
            {
                if (plan.Any) s2l.Apply(plan, lazerTrash);
            }
            else if (plan.ImportFolders.Count + plan.UpdateSets.Count > 0)
                rep.PendingForLazer = plan.ImportFolders.Count + plan.UpdateSets.Count;
        }

        st.SavedBytes += rep.Linker.BytesByKind[LinkKind.Hardlink] + rep.Linker.BytesByKind[LinkKind.Reflink];
        rep.TotalSavedBytes = st.SavedBytes;

        // Saved only after everything succeeded: on an exception the next run recomputes from the last good state.
        st.Save(p.StatePath);
        return rep;
    }
}
