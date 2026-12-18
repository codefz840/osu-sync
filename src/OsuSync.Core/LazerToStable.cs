using osu.Game.Beatmaps;
using osu.Game.Rulesets.Scoring;
using osu.Game.Scoring;
using osu.Game.Scoring.Legacy;
using OsuSync.Core.Stable;

namespace OsuSync.Core;

public class LazerToStable(SyncPaths p, SyncState st, LazerSnapshot lz, Trash trash, SyncReport rep)
{
    /// <summary>Refuse to delete more than this share of what we synced in one run: a broken snapshot must not wipe stable.</summary>
    const double max_delete_share = 0.5;

    /// <summary>Links lazer beatmap sets stable doesn't have into Songs; trashes tool-made folders whose lazer set is gone.</summary>
    public void Beatmaps(IReadOnlyList<StableBeatmap> stableMaps)
    {
        var ours = st.LazerSetsInStable.Values.Select(x => x.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var theirs = stableMaps.Where(m => !ours.Contains(m.Folder)).ToList(); // osu!.db also lists our folders once stable scanned them
        var md5s = theirs.Select(m => m.Md5).ToHashSet();
        var setIds = theirs.Where(m => m.SetId > 0).Select(m => m.SetId).ToHashSet();
        var fromStable = st.StableFoldersInLazer.Values.ToHashSet();

        var sets = lz.Realm.All<BeatmapSetInfo>().Where(s => !s.DeletePending && !s.Protected).ToList();
        var live = sets.Select(s => s.ID).ToHashSet();

        // Deletions first, so an updated map (new set ID, same folder name) can take the old folder's place.
        var gone = st.LazerSetsInStable.Where(kv => !live.Contains(kv.Key)).ToList();
        if (gone.Count > 20 && gone.Count > st.LazerSetsInStable.Count * max_delete_share)
            rep.Add($"⚠ lazer 少了 {gone.Count} 個已同步的圖組，數量異常，本次不刪除 stable 的對應資料夾");
        else
        {
            foreach (var (id, (folder, _)) in gone)
            {
                trash.Move(Path.Combine(p.Songs, folder));
                st.LazerSetsInStable.Remove(id);
                rep.SetsRemoved++;
                rep.Add($"移到回收區：{folder}");
            }
        }

        detectEditedOsuFiles(sets);

        string staging = Path.Combine(p.StableDir, "osu-sync-staging");
        foreach (var set in sets)
        {
            if (st.LazerSetsInStable.ContainsKey(set.ID) || fromStable.Contains(set.ID) || st.KnownLazerSets.Contains(set.ID)) continue;
            if (set.Beatmaps.Any(b => md5s.Contains(b.MD5Hash)) || (set.OnlineID > 0 && setIds.Contains(set.OnlineID)))
            {
                st.KnownLazerSets.Add(set.ID);
                continue;
            }

            string folder = FolderName(set);
            string dir = Path.Combine(p.Songs, folder);
            if (Directory.Exists(dir))
            {
                rep.Add($"跳過（stable 已有同名資料夾）：{folder}");
                continue;
            }

            // Build outside Songs, then move in, so stable never sees a half-linked folder.
            string stage = Path.Combine(staging, folder);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            var linkedAt = DateTime.UtcNow;
            foreach (var f in set.Files)
                rep.Linker.Link(lz.FilePath(f.File.Hash), Path.Combine(stage, f.Filename));
            Directory.Move(stage, dir);

            st.LazerSetsInStable[set.ID] = new SyncedSet(folder, linkedAt);
            rep.SetsLinked++;
        }

        if (Directory.Exists(staging)) Directory.Delete(staging, true);
    }

    /// <summary>
    /// .osu files are hardlinked too (user's choice, saves ~0.8 GB). If stable's editor rewrote one in place, lazer's copy changed with it:
    /// give stable its own copy of the edit and tell the user lazer's map needs a re-download.
    /// </summary>
    void detectEditedOsuFiles(List<BeatmapSetInfo> sets)
    {
        foreach (var set in sets)
        {
            if (!st.LazerSetsInStable.TryGetValue(set.ID, out var synced)) continue;
            foreach (var f in set.Files.Where(f => f.Filename.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) && !synced.Detached.Contains(f.Filename)))
            {
                var file = new FileInfo(Path.Combine(p.Songs, synced.Folder, f.Filename));
                if (!file.Exists || file.LastWriteTimeUtc <= synced.LinkedAt) continue;

                string hash;
                using (var fs = file.OpenRead()) hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(fs));
                if (hash == f.File.Hash) continue;

                string tmp = file.FullName + ".osusync-tmp";
                File.Copy(file.FullName, tmp);
                File.Move(tmp, file.FullName, overwrite: true); // replaces the link with an independent copy
                synced.Detached.Add(f.Filename);
                rep.Add($"⚠ stable 編輯器改過 {synced.Folder}/{f.Filename}，已斷開連結；lazer 裡這張圖的檔案也被改到，請在 lazer 重新下載此圖");
            }
        }
    }

    /// <summary>Adds stable-representable lazer scores to scores.db + Data/r; removes tool-added ones lazer deleted. Stable must be closed.</summary>
    public void Scores()
    {
        if (!File.Exists(p.ScoresDb)) return;
        var (version, db) = ScoresDb.Read(p.ScoresDb);
        bool changed = false;
        var existing = db.Values.SelectMany(l => l).Select(s => (s.BeatmapMd5, s.Timestamp / TimeSpan.TicksPerSecond)).ToHashSet();
        var fromStable = st.StableScoresInLazer.Values.ToHashSet();

        var scores = lz.Realm.All<ScoreInfo>().Where(s => !s.DeletePending).ToList();
        var live = scores.Select(s => s.ID).ToHashSet();

        foreach (var (id, name) in st.LazerScoresInStable.Where(kv => !live.Contains(kv.Key)).ToList())
        {
            foreach (var list in db.Values)
                changed |= list.RemoveAll(s => StableScoreFiles.ReplayFileName(s) == name) > 0;
            trash.Move(Path.Combine(p.ReplayDir, name));
            st.LazerScoresInStable.Remove(id);
            rep.ScoresRemoved++;
        }

        foreach (var s in scores)
        {
            if (st.LazerScoresInStable.ContainsKey(s.ID) || fromStable.Contains(s.ID)) continue;
            if (s.BeatmapInfo == null || s.Ruleset.OnlineID is < 0 or > 3) continue;

            string md5 = s.BeatmapInfo.MD5Hash;
            long ticks = s.Date.UtcTicks;
            if (existing.Contains((md5, ticks / TimeSpan.TicksPerSecond))) continue; // e.g. originally imported from stable

            var replay = s.Files.FirstOrDefault(f => f.Filename.EndsWith(".osr", StringComparison.OrdinalIgnoreCase));
            if (replay == null) continue;

            int? mods = LegacyMods(s);
            if (mods == null)
            {
                rep.ScoresSkippedMods++;
                continue;
            }

            long classic = s.LegacyTotalScore ?? s.GetDisplayScore(ScoringMode.Classic);
            string name = StableScoreFiles.ReplayFileName(new StableScore { BeatmapMd5 = md5, Timestamp = ticks });
            Directory.CreateDirectory(p.ReplayDir);
            var header = Osr.ToStable(lz.FilePath(replay.File.Hash), Path.Combine(p.ReplayDir, name), version,
                (int)Math.Min(classic, int.MaxValue), mods.Value, ticks);

            if (!db.TryGetValue(md5, out var list)) db[md5] = list = new();
            list.Add(header);
            existing.Add((md5, ticks / TimeSpan.TicksPerSecond));
            st.LazerScoresInStable[s.ID] = name;
            rep.ScoresAdded++;
            changed = true;
        }

        if (!changed) return;
        trash.Backup(p.ScoresDb);
        ScoresDb.Write(p.ScoresDb, version, db);
    }

    /// <summary>stable's mod bitmask, or null if a mod has no stable equivalent or non-default settings (classic mod ignored).</summary>
    public static int? LegacyMods(ScoreInfo s)
    {
        var ruleset = s.Ruleset.CreateInstance();
        var mods = s.Mods.Where(m => m.Acronym != "CL").ToArray();
        if (mods.Any(m => !m.UsesDefaultConfiguration)) return null;

        var legacy = ruleset.ConvertToLegacyMods(mods);
        var roundTrip = ruleset.ConvertFromLegacyMods(legacy).Select(m => m.Acronym).ToHashSet();
        return roundTrip.SetEquals(mods.Select(m => m.Acronym)) ? (int)legacy : null;
    }

    /// <summary>stable's folder convention: "{setId} {artist} - {title}", stripped of characters Windows refuses.</summary>
    public static string FolderName(BeatmapSetInfo set)
    {
        var m = set.Metadata;
        string name = $"{(set.OnlineID > 0 ? set.OnlineID + " " : "")}{m.Artist} - {m.Title}";
        name = string.Concat(name.Where(c => !"<>:\"/\\|?*".Contains(c) && !char.IsControl(c)));
        return name.TrimEnd('.', ' ');
    }
}
