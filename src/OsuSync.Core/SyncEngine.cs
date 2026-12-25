using System.Text.Json;
using System.Text.Json.Serialization;
using osu.Game.Collections;
using OsuSync.Core.Stable;

namespace OsuSync.Core;

/// <summary>The categories the user can turn on and off.</summary>
[Flags, JsonConverter(typeof(JsonStringEnumConverter<SyncItems>))]
public enum SyncItems { None = 0, Beatmaps = 1, Scores = 2, Collections = 4, Skins = 8, All = 15 }

/// <summary>What the first sync of a folder pair (or turning categories back on) would do, for all categories; <see cref="For"/> narrows it to a choice.</summary>
/// <param name="SharedScoresToStable">Scores whose map the other side already has: all that syncs while beatmaps are off.</param>
/// <param name="Items">The categories proposed.</param>
/// <param name="Review">Turning categories back on, not a first sync.</param>
public record FirstSyncPreview(string PairId, int ToStable, int ToLazer, bool CanLink, long BytesToStable, long BytesToLazer, long FreeStable, long FreeLazer,
    int ScoresToStable = 0, int ScoresToLazer = 0, CollectionResult? Collections = null, int SkinsToLazer = 0, IReadOnlyList<SkinConflict>? SkinConflicts = null,
    int SharedScoresToStable = 0, int SharedScoresToLazer = 0, SyncItems Items = SyncItems.All, bool Review = false)
{
    /// <summary>Only what the chosen categories would do.</summary>
    public FirstSyncPreview For(SyncItems s)
    {
        bool maps = s.HasFlag(SyncItems.Beatmaps), scores = s.HasFlag(SyncItems.Scores), skins = s.HasFlag(SyncItems.Skins);
        return this with
        {
            ToStable = maps ? ToStable : 0,
            ToLazer = maps ? ToLazer : 0,
            BytesToStable = maps ? BytesToStable : 0,
            BytesToLazer = maps ? BytesToLazer : 0,
            ScoresToStable = !scores ? 0 : maps ? ScoresToStable : SharedScoresToStable,
            ScoresToLazer = !scores ? 0 : maps ? ScoresToLazer : SharedScoresToLazer,
            Collections = s.HasFlag(SyncItems.Collections) ? Collections : null,
            SkinsToLazer = skins ? SkinsToLazer : 0,
            SkinConflicts = skins ? SkinConflicts : null,
            Items = s,
        };
    }

    const long headroom = 1L << 30; // leave the games room to run

    // shortcut: each direction is checked against its own drive; one drive without links (FAT/exFAT) shares its space between both copies. Sum them if that comes up.
    public bool Fits => CanLink || (BytesToStable + headroom <= FreeStable && BytesToLazer + headroom <= FreeLazer);

    /// <summary>The first pass would change nothing in either game.</summary>
    public bool Nothing => ToStable + ToLazer + ScoresToStable + ScoresToLazer + SkinsToLazer + (SkinConflicts?.Count ?? 0) == 0
                           && Collections is not { LazerChanged: true } and not { StableChanged: true };
}

/// <summary>One full sync pass. Each game's databases are only written while that game is closed.</summary>
public class SyncEngine(SyncPaths p)
{
    /// <summary>What a first pass would add each way, without changing the games (state is not saved).</summary>
    /// <param name="progress">Fraction done; sizing the sets is most of the time.</param>
    public FirstSyncPreview Preview(Action<double>? progress = null)
    {
        var st = SyncState.Load(p.StatePath);
        var rep = new SyncReport();
        bool canLink = CanLink(p.LazerDir, p.StableDir);
        using var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir);
        var (_, stableMaps) = File.Exists(p.OsuDb) ? OsuDb.Read(p.OsuDb) : (0, new List<StableBeatmap>());
        var l2s = new LazerToStable(p, st, lz, new Trash(p.StableDir), rep);
        var toStable = l2s.PendingAdds(stableMaps);
        l2s.Scores(write: false);
        int scoresToStable = rep.ScoresWaiting;
        rep.ScoresWaiting = 0;
        l2s.Scores(write: false, onlyMaps: stableMaps.Select(m => m.Md5).ToHashSet());
        var stableScores = File.Exists(p.ScoresDb) ? ScoresDb.Read(p.ScoresDb).ByBeatmap : null;
        var (_, stableCols) = File.Exists(p.CollectionDb) ? CollectionDb.Read(p.CollectionDb) : (0, new List<StableCollection>());
        var cols = CollectionSync.Merge(st, lz.Realm.All<BeatmapCollection>().ToList().Select(c => (c.Name, (IEnumerable<string>)c.BeatmapMD5Hashes.ToList())), stableCols);
        var plan = new StableToLazer(p, st, rep).Plan(lz, stableMaps, stableScores, cols, false);
        var skins = new SkinSync(p, st, rep);
        skins.Run(lz, null, false, null, write: false);
        var toLazer = plan.ImportFolders.Concat(plan.UpdateSets.Select(u => u.Folder))
                          .Select(f => new DirectoryInfo(Path.Combine(p.Songs, f)).EnumerateFiles("*", SearchOption.AllDirectories).Select(fi => fi.FullName).ToList()).ToList();

        // The sizes are shown even when the files will be shared: they say how much sharing saves.
        int done = 0, total = toStable.Count + toLazer.Count;
        long size(List<List<string>> sets) => sets.Sum(files =>
        {
            progress?.Invoke(++done / (double)total);
            return files.Sum(f => new FileInfo(f) is { Exists: true } fi ? fi.Length : 0);
        });
        var incoming = plan.ImportFolders.SelectMany(f => plan.FolderMd5s[f]).ToHashSet();
        return new FirstSyncPreview(p.PairId, toStable.Count, toLazer.Count, canLink, size(toStable), size(toLazer),
            new DriveInfo(p.StableDir).AvailableFreeSpace, new DriveInfo(p.LazerDir).AvailableFreeSpace, scoresToStable, plan.ImportScores.Count, cols, skins.NewForLazer, rep.SkinConflicts,
            rep.ScoresWaiting, plan.ImportScores.Count(s => !incoming.Contains(s.BeatmapMd5!)));
    }

    /// <summary>Whether files can be shared between the two folders (same filesystem with reflinks or hardlinks), by trying it on a scratch file.</summary>
    /// <param name="reflinkOnly">Only reflinks count (for files a game may edit in place, which must never be hardlinked).</param>
    public static bool CanLink(string lazerDir, string stableDir, bool reflinkOnly = false)
    {
        string src = Path.Combine(lazerDir, ".osu-sync-linktest"), dst = Path.Combine(stableDir, ".osu-sync-linktest");
        try
        {
            File.Delete(dst);
            File.WriteAllText(src, "x");
            var kind = new Linker().Link(src, dst, allowHardlink: !reflinkOnly);
            return reflinkOnly ? kind == LinkKind.Reflink : kind != LinkKind.Copy;
        }
        finally
        {
            File.Delete(src);
            File.Delete(dst);
        }
    }

    /// <param name="skinChoices">The user's picks for skins that differed (true: keep stable's), kept in the state until applied.</param>
    /// <param name="items">Categories turned off are skipped whole, deletions included.</param>
    /// <param name="pause">Cancelled: stops after the item at hand, keeps what is done, and leaves the rest to the next pass.</param>
    public SyncReport Run(bool lazerRunning, bool stableRunning, Action<string, int, int>? progress = null, IReadOnlyDictionary<string, bool>? skinChoices = null,
                          SyncItems items = SyncItems.All, CancellationToken pause = default)
    {
        bool maps = items.HasFlag(SyncItems.Beatmaps), scores = items.HasFlag(SyncItems.Scores), cols = items.HasFlag(SyncItems.Collections), skins = items.HasFlag(SyncItems.Skins);
        var rep = new SyncReport { Progress = progress, Pause = pause };
        var st = SyncState.Load(p.StatePath);
        foreach (var (folder, stableWins) in skinChoices ?? new Dictionary<string, bool>()) st.SkinChoices[folder] = stableWins;
        var stableTrash = new Trash(p.StableDir);
        var lazerTrash = new Trash(p.LazerDir);
        stableTrash.Purge();
        GameFeeder.CleanOld(Path.Combine(p.DataDir, "feed"));
        lazerTrash.Purge();

        using (var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir))
        {
            var (osuDbVersion, stableMaps) = File.Exists(p.OsuDb) ? OsuDb.Read(p.OsuDb) : (20150203, new List<StableBeatmap>());
            var l2s = new LazerToStable(p, st, lz, stableTrash, rep);
            if (maps) l2s.Beatmaps(stableMaps, stableRunning, stableRunning ? GameFeeder.ForStable(p.StableDir) : null);
            var sharedOnly = maps ? null : stableMaps.Select(m => m.Md5).ToHashSet(); // without beatmaps, scores only for maps stable has

            bool register = maps; // also when paused: maps already added should show up in stable
            if (rep.Paused) maps = scores = cols = skins = false;

            Dictionary<string, List<StableScore>>? stableScores = null;
            CollectionResult? collections = null;
            Dictionary<string, CollectionState>? collectionBase = null;
            // Linking can take a while: a game opened meanwhile must not have its databases written under it.
            if (!stableRunning && GameDetector.Detect(p.StableDir).Stable)
            {
                stableRunning = rep.Interrupted = true;
                rep.Notice(L.T("stable 在同步途中被開啟，已暫停寫入 stable：新圖譜在選歌畫面按 F5（或重開 stable）就會出現，分數和收藏夾等 stable 關閉後再同步", "stable 在同步途中被打开，已暂停写入 stable：新谱面在选歌画面按 F5（或重开 stable）就会出现，分数和收藏夹等 stable 关闭后再同步", "stable was opened during the sync, writing to stable is paused: new maps show up after F5 in song select (or restarting stable); scores and collections sync once stable closes"));
            }
            if (!stableRunning)
            {
                if (register) l2s.RegisterInOsuDb(stableMaps);
                if (scores)
                {
                    l2s.Scores(onlyMaps: sharedOnly);
                    if (File.Exists(p.ScoresDb)) stableScores = ScoresDb.Read(p.ScoresDb).ByBeatmap;
                }

                if (!lazerRunning && cols)
                {
                    var (cv, stableCols) = File.Exists(p.CollectionDb) ? CollectionDb.Read(p.CollectionDb) : (osuDbVersion, new List<StableCollection>());
                    collectionBase = JsonSerializer.Deserialize<Dictionary<string, CollectionState>>(JsonSerializer.Serialize(st.Collections));
                    var lazerCols = lz.Realm.All<BeatmapCollection>().ToList().Select(c => (c.Name, (IEnumerable<string>)c.BeatmapMD5Hashes.ToList()));
                    collections = rep.Collections = CollectionSync.Merge(st, lazerCols, stableCols);
                    if (collections.StableChanged) CollectionSync.WriteStable(p.CollectionDb, cv, stableCols, collections, stableTrash);
                    rep.CollectionsChanged = collections.LazerChanged || collections.StableChanged;
                }
            }
            else if (scores) l2s.Scores(write: false, onlyMaps: sharedOnly); // counted for the status only

            if (collections == null && cols) // a game is running: count what will merge once both are closed, then put the state back
            {
                var saved = JsonSerializer.Deserialize<Dictionary<string, CollectionState>>(JsonSerializer.Serialize(st.Collections))!;
                var (_, stableCols) = File.Exists(p.CollectionDb) ? CollectionDb.Read(p.CollectionDb) : (0, new List<StableCollection>());
                rep.CollectionsWaiting = CollectionSync.Merge(st, lz.Realm.All<BeatmapCollection>().ToList().Select(c => (c.Name, (IEnumerable<string>)c.BeatmapMD5Hashes.ToList())), stableCols).Changed;
                st.Collections = saved;
            }

            var s2l = new StableToLazer(p, st, rep);
            // While stable runs its scores.db is read only to count: it may be stale, so nothing is imported from it.
            var plan = s2l.Plan(lz, stableMaps, stableScores ?? (scores && stableRunning && File.Exists(p.ScoresDb) ? ScoresDb.Read(p.ScoresDb).ByBeatmap : null), collections, lazerRunning, maps);
            int scoresToLazer = stableRunning || lazerRunning ? plan.ImportScores.Count : 0;
            if (stableRunning) plan.ImportScores.Clear();
            if (skins)
            {
                plan.Skins = new SkinSync(p, st, rep);
                plan.Skins.Run(lz, stableTrash, lazerRunning, lazerRunning ? GameFeeder.ForLazer(p.StableDir) : null);
            }
            if (!lazerRunning)
            {
                if (plan.Any && !s2l.Apply(plan, lazerTrash, () => GameDetector.Detect(p.StableDir).Lazer))
                {
                    // lazer didn't get the merged collections: keep the old merge base, or the next pass reads their absence as deletions.
                    if (collectionBase != null) st.Collections = collectionBase;
                    rep.Interrupted = true;
                    rep.Notice(L.T("lazer 在同步途中被開啟，已暫停寫入 lazer：", "lazer 在同步途中被打开，已暂停写入 lazer：", "lazer was opened during the sync, writing to lazer is paused: ") +
                               (rep.PendingForLazer > 0 ? L.T($"剩下 {rep.PendingForLazer} 個圖譜會在 lazer 關閉後繼續匯入", $"剩下 {rep.PendingForLazer} 个谱面会在 lazer 关闭后继续导入", $"the remaining {rep.PendingForLazer} maps are imported once lazer closes") : L.T("分數和收藏夾會在 lazer 關閉後同步", "分数和收藏夹会在 lazer 关闭后同步", "scores and collections sync once lazer closes")));
                }
            }
            else if (plan.ImportFolders.Count + plan.UpdateSets.Count > 0)
            {
                rep.PendingForLazer = s2l.FeedLazer(plan, GameFeeder.ForLazer(p.StableDir));
                if (rep.PendingForLazer > 0)
                    rep.Notice(L.T($"stable 有 {rep.PendingForLazer} 個新圖譜要等 lazer 關閉才匯入，之後重開 lazer 就會出現", $"stable 有 {rep.PendingForLazer} 个新谱面要等 lazer 关闭才导入，之后重开 lazer 就会出现", $"{rep.PendingForLazer} new stable maps wait for lazer to close before import; they show up the next time lazer opens"));
            }

            if (!stableRunning && maps) l2s.DedupeFed();

            rep.ScoresWaiting += scoresToLazer;
            rep.WaitsForLazer = rep.PendingForLazer + rep.SkinsWaiting > 0 || lazerRunning && scoresToLazer + rep.CollectionsWaiting > 0;
            rep.WaitsForStable = stableRunning && rep.ScoresWaiting + rep.CollectionsWaiting > 0;
        }

        if (rep.ScoresAdded > 0) rep.Event(L.T($"[lazer → stable] 新增 {rep.ScoresAdded} 筆分數", $"[lazer → stable] 添加 {rep.ScoresAdded} 条分数", $"[lazer → stable] Added {rep.ScoresAdded} scores"));
        if (rep.ScoresRemoved > 0) rep.Event(L.T($"[stable] 移除 {rep.ScoresRemoved} 筆分數（lazer 已刪除）", $"[stable] 移除 {rep.ScoresRemoved} 条分数（lazer 已删除）", $"[stable] Removed {rep.ScoresRemoved} scores (deleted in lazer)"));
        if (rep.ScoresImported > 0) rep.Event(L.T($"[stable → lazer] 新增 {rep.ScoresImported} 筆分數", $"[stable → lazer] 添加 {rep.ScoresImported} 条分数", $"[stable → lazer] Added {rep.ScoresImported} scores"));
        if (rep.ScoresSkippedMods > 0) rep.Event(L.T($"{rep.ScoresSkippedMods} 筆 lazer 分數用了 stable 沒有的 mod，沒有同步到 stable", $"{rep.ScoresSkippedMods} 条 lazer 分数用了 stable 没有的 mod，没有同步到 stable", $"{rep.ScoresSkippedMods} lazer scores use mods stable doesn't have and weren't synced to stable"));
        if (rep.CollectionsChanged) rep.Event(L.T("[收藏夾] 兩邊已合併", "[收藏夹] 两边已合并", "[collections] Merged both sides"));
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
