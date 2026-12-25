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

    /// <summary>
    /// Puts lazer beatmap sets stable doesn't have into Songs: handed to a running stable as .osz when <paramref name="feedStable"/>
    /// is given (shows up at once), linked otherwise. Trashes tool-made folders whose lazer set is gone.
    /// </summary>
    public void Beatmaps(IReadOnlyList<StableBeatmap> stableMaps, bool stableRunning, Func<string, bool>? feedStable = null)
    {
        claimFedToStable(stableRunning);
        var own = stableOwn(stableMaps);
        var md5s = own.Md5s;
        var sets = liveSets();
        var live = sets.Select(s => s.ID).ToHashSet();

        // Deletions first, so an updated map (new set ID, same folder name) can take the old folder's place.
        var gone = st.LazerSetsInStable.Where(kv => !live.Contains(kv.Key)).ToList();
        if (gone.Count > 20 && gone.Count > st.LazerSetsInStable.Count * max_delete_share)
            rep.Event(L.T($"⚠ lazer 一次少了 {gone.Count} 個已同步的圖譜，數量異常，這次先不刪除 stable 裡對應的圖譜", $"⚠ lazer 一次少了 {gone.Count} 个已同步的谱面，数量异常，这次先不删除 stable 里对应的谱面", $"⚠ {gone.Count} synced maps vanished from lazer at once, which looks wrong; their copies in stable are kept this time"));
        else
        {
            foreach (var (id, (folder, _)) in gone)
            {
                trash.Move(Path.Combine(p.Songs, folder));
                st.LazerSetsInStable.Remove(id);
                st.StaleOsuDbFolders.Add(folder);
                rep.SetsRemoved++;
                rep.SetEvent(L.T("[stable] 移到回收區（lazer 已刪除）", "[stable] 移到回收站（lazer 已删除）", "[stable] Moved to trash (deleted in lazer)"), folder);
            }
        }

        // Same map downloaded in both games while both ran: stable's own copy wins, ours (links only) goes.
        foreach (var set in sets)
        {
            if (!st.LazerSetsInStable.TryGetValue(set.ID, out var synced) || set.Beatmaps.Count == 0 || !set.Beatmaps.All(b => md5s.Contains(b.MD5Hash))) continue;
            trash.Move(Path.Combine(p.Songs, synced.Folder));
            st.LazerSetsInStable.Remove(set.ID);
            st.StaleOsuDbFolders.Add(synced.Folder);
            st.KnownLazerSets.Add(set.ID);
            rep.SetEvent(L.T("[stable] 移到回收區（stable 自己已有相同的圖）", "[stable] 移到回收站（stable 自己已有相同的图）", "[stable] Moved to trash (stable already has the same map)"), synced.Folder);
        }

        detectEditedOsuFiles(sets);

        var toAdd = pendingAdds(own, sets);
        bool feed = stableRunning && feedStable != null && toAdd.Count <= GameFeeder.MaxPerPass;
        int linkedWhileRunning = 0;
        string staging = Path.Combine(p.StableDir, "osu-sync-staging");
        int done = 0;
        foreach (var (set, folder) in toAdd)
        {
            if (rep.Paused) break;
            rep.Progress?.Invoke(L.T("lazer → stable 新增圖譜", "lazer → stable 添加谱面", "lazer → stable adding maps"), done++, toAdd.Count);
            if (feed && feedOne(set, folder, feedStable!)) continue;
            feed = false; // stable didn't take it: link this and the rest

            string dir = Path.Combine(p.Songs, folder);
            // Build outside Songs, then move in, so stable never sees a half-linked folder.
            string stage = Path.Combine(staging, folder);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            var linkedAt = DateTime.UtcNow;
            foreach (var f in set.Files)
                rep.Linker.Link(lz.FilePath(f.File.Hash), Path.Combine(stage, f.Filename));
            Directory.Move(stage, dir);

            st.LazerSetsInStable[set.ID] = new SyncedSet(folder, linkedAt);
            rep.SetsLinked++;
            rep.SetEvent(L.T("[lazer → stable] 新增", "[lazer → stable] 添加", "[lazer → stable] Added"), folder);
            if (stableRunning) linkedWhileRunning++;
        }

        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        if (linkedWhileRunning > 0)
            rep.Notice(L.T($"已把 {linkedWhileRunning} 個 lazer 新圖譜放進 stable。stable 執行中：在選歌畫面按 F5（或重開 stable）就會出現", $"已把 {linkedWhileRunning} 个 lazer 新谱面放进 stable。stable 运行中：在选歌画面按 F5（或重开 stable）就会出现", $"Put {linkedWhileRunning} new lazer maps into stable. stable is running: press F5 in song select (or restart stable) to see them"));
    }

    /// <summary>The files of each lazer set the next pass would add to stable. Reads only (marks state the caller doesn't save).</summary>
    public List<List<string>> PendingAdds(IReadOnlyList<StableBeatmap> stableMaps) =>
        pendingAdds(stableOwn(stableMaps), liveSets()).Select(x => x.Set.Files.Select(f => lz.FilePath(f.File.Hash)).ToList()).ToList();

    List<BeatmapSetInfo> liveSets() => lz.Realm.All<BeatmapSetInfo>().Where(s => !s.DeletePending && !s.Protected).ToList();

    /// <summary>md5s and online set IDs of maps stable has itself (not the folders this tool put there).</summary>
    (HashSet<string> Md5s, HashSet<int> SetIds) stableOwn(IReadOnlyList<StableBeatmap> stableMaps)
    {
        var ours = st.LazerSetsInStable.Values.Select(x => x.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var theirs = stableMaps.Where(m => !ours.Contains(m.Folder)).ToList(); // osu!.db also lists our folders once stable scanned them
        return (theirs.Select(m => m.Md5).ToHashSet(), theirs.Where(m => m.SetId > 0).Select(m => m.SetId).ToHashSet());
    }

    /// <summary>lazer sets stable lacks, with the folder each gets; sets stable already has are marked known.</summary>
    List<(BeatmapSetInfo Set, string Folder)> pendingAdds((HashSet<string> Md5s, HashSet<int> SetIds) own, List<BeatmapSetInfo> sets)
    {
        var fromStable = st.StableFoldersInLazer.Values.ToHashSet();
        var fedToLazer = st.FedToLazer.Values.SelectMany(x => x).ToHashSet(); // claimed by stable→lazer once lazer has them
        var toAdd = new List<(BeatmapSetInfo Set, string Folder)>();
        st.IncompleteLazerSets.IntersectWith(sets.Select(s => s.ID));
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // two lazer sets can share a name (same set imported twice)
        foreach (var set in sets)
        {
            if (st.LazerSetsInStable.ContainsKey(set.ID) || fromStable.Contains(set.ID) || st.KnownLazerSets.Contains(set.ID)) continue;
            if (st.FedToStable.ContainsKey(set.ID) || set.Beatmaps.Any(b => fedToLazer.Contains(b.MD5Hash))) continue;
            if (set.Beatmaps.Any(b => own.Md5s.Contains(b.MD5Hash)) || (set.OnlineID > 0 && own.SetIds.Contains(set.OnlineID)))
            {
                st.KnownLazerSets.Add(set.ID);
                continue;
            }

            string folder = FolderName(set);
            if (Directory.Exists(Path.Combine(p.Songs, folder)) || !taken.Add(folder))
            {
                rep.Add(L.T($"跳過（stable 已有同名資料夾）：{folder}", $"跳过（stable 已有同名文件夹）：{folder}", $"Skipped (stable already has a folder with this name): {folder}"));
                continue;
            }
            if (set.Files.FirstOrDefault(f => !File.Exists(lz.FilePath(f.File.Hash))) is { } missing)
            {
                if (st.IncompleteLazerSets.Add(set.ID))
                {
                    rep.SetEvent(L.T("⚠ [lazer → stable] 未同步，lazer 缺少它的檔案（在 lazer 重新下載後會自動補上）", "⚠ [lazer → stable] 未同步，lazer 缺少它的文件（在 lazer 重新下载后会自动补上）", "⚠ [lazer → stable] Not synced, lazer lost some of its files (download it again in lazer and it syncs)"), folder);
                    rep.Add($"missing in lazer's store: {missing.Filename} ({missing.File.Hash})");
                }
                continue;
            }
            st.IncompleteLazerSets.Remove(set.ID);
            toAdd.Add((set, folder));
        }
        return toAdd;
    }

    string feedDir => Path.Combine(p.DataDir, "feed");

    bool feedOne(BeatmapSetInfo set, string folder, Func<string, bool> feedStable)
    {
        // stable extracts an .osz into Songs/{file name}, so the name picks the folder.
        string osz = Path.Combine(feedDir, folder + ".osz");
        GameFeeder.WriteOsz(osz, set.Files.Select(f => (f.Filename, lz.FilePath(f.File.Hash))));
        if (!feedStable(osz))
        {
            File.Delete(osz);
            return false;
        }
        st.FedToStable[set.ID] = folder;
        rep.SetsFed++;
        rep.Add(L.T($"已用 .osz 交給執行中的 stable：{folder}", $"已用 .osz 交给运行中的 stable：{folder}", $"Handed to the running stable as .osz: {folder}"));
        rep.SetEvent(L.T("[lazer → stable] 新增", "[lazer → stable] 添加", "[lazer → stable] Added"), folder);
        return true;
    }

    /// <summary>A fed set becomes the tool's once stable has extracted it; if stable closed without doing so, it's linked as usual.</summary>
    void claimFedToStable(bool stableRunning)
    {
        foreach (var (id, folder) in st.FedToStable.ToList())
        {
            string dir = Path.Combine(p.Songs, folder);
            if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.osu").Any())
            {
                st.LazerSetsInStable[id] = new SyncedSet(folder, DateTime.UtcNow);
                st.DedupePending[folder] = id;
                st.FedToStable.Remove(id);
            }
            else if (!stableRunning)
            {
                st.FedToStable.Remove(id);
                string osz = Path.Combine(feedDir, folder + ".osz");
                if (File.Exists(osz)) File.Delete(osz);
            }
        }
    }

    /// <summary>
    /// Fed folders hold the game's own copies: swap each file whose content lazer stores for a link to lazer's file.
    /// Stable must be closed (it may hold files open).
    /// </summary>
    public void DedupeFed()
    {
        foreach (var (folder, id) in st.DedupePending.ToList())
        {
            var set = lz.Realm.Find<BeatmapSetInfo>(id);
            if (set != null)
            {
                var candidates = new List<Dedupe.Candidate>();
                foreach (var f in set.Files)
                {
                    string path = Path.Combine(p.Songs, folder, f.Filename), blob = lz.FilePath(f.File.Hash);
                    var info = new FileInfo(path);
                    if (!info.Exists || !File.Exists(blob) || Linker.Shares(blob, path) || Linker.LinkCount(blob) >= Linker.MaxLinks) continue;
                    using (var fs = File.OpenRead(path))
                        if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(fs)) != f.File.Hash) continue;
                    candidates.Add(new Dedupe.Candidate(path, blob, info.Length, info.LastWriteTimeUtc));
                }
                long saved = Dedupe.Swap(rep.Linker, candidates).Saved;
                if (saved > 0) rep.Add(L.T($"去重：{folder}（省下 {saved / 1048576.0:0.0} MB）", $"去重：{folder}（省下 {saved / 1048576.0:0.0} MB）", $"Deduplicated: {folder} (saved {saved / 1048576.0:0.0} MB)"));
            }
            st.DedupePending.Remove(folder);
        }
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
                rep.Notice(L.T($"⚠ 你在 stable 編輯器改了「{synced.Folder}」的 {f.Filename}，lazer 裡同一張圖也被改到了。stable 保留你改的版本；lazer 那邊請重新下載這張圖", $"⚠ 你在 stable 编辑器改了“{synced.Folder}”的 {f.Filename}，lazer 里同一张图也被改到了。stable 保留你改的版本；lazer 那边请重新下载这张图", $"⚠ You edited {f.Filename} of \"{synced.Folder}\" in the stable editor, which changed the same map in lazer too. stable keeps your edit; please download the map again in lazer"));
            }
        }
    }

    /// <summary>
    /// Registers tool-made folders stable hasn't scanned yet straight in osu!.db, so they show up without F5, and drops entries of
    /// folders the tool trashed. Stable must be closed: it rewrites osu!.db from memory when it exits.
    /// </summary>
    public void RegisterInOsuDb(IReadOnlyList<StableBeatmap> stableMaps)
    {
        if (!File.Exists(p.OsuDb)) return;
        var listed = stableMaps.Select(m => m.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listedMd5 = stableMaps.Select(m => m.Md5).ToHashSet();
        // All of a trashed folder's entries go; if an updated set took over the folder name, it's re-added below.
        var stale = st.StaleOsuDbFolders.Where(listed.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var add = new List<NewOsuDbEntry>();
        foreach (var (id, synced) in st.LazerSetsInStable)
        {
            if (listed.Contains(synced.Folder) && !stale.Contains(synced.Folder)) continue;
            var set = lz.Realm.Find<BeatmapSetInfo>(id);
            if (set == null) continue;
            foreach (var b in set.Beatmaps)
            {
                var file = set.Files.FirstOrDefault(f => f.File.Hash == b.Hash);
                if (file == null || b.Ruleset.OnlineID is < 0 or > 3 || listedMd5.Contains(b.MD5Hash)) continue; // stable keeps one entry per md5
                string path = Path.Combine(p.Songs, synced.Folder, file.Filename);
                if (File.Exists(path)) add.Add(osuDbEntry(b, synced.Folder, file.Filename, path));
            }
        }

        if (add.Count > 0 || stale.Count > 0)
        {
            trash.Backup(p.OsuDb);
            OsuDb.Patch(p.OsuDb, m => stale.Contains(m.Folder), add, Directory.GetDirectories(p.Songs).Length);
            rep.Add(L.T($"已寫入 osu!.db：新增 {add.Count} 個難度{(stale.Count > 0 ? $"，移除 {stale.Count} 個資料夾" : "")}，stable 開啟後不用按 F5", $"已写入 osu!.db：添加 {add.Count} 个难度{(stale.Count > 0 ? $"，移除 {stale.Count} 个文件夹" : "")}，stable 打开后不用按 F5", $"Wrote osu!.db: added {add.Count} difficulties{(stale.Count > 0 ? $", removed {stale.Count} folders" : "")}; no F5 needed when stable opens"));
        }
        st.StaleOsuDbFolders.Clear();
    }

    static NewOsuDbEntry osuDbEntry(BeatmapInfo b, string folder, string osuFile, string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string md5 = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(bytes));
        short circles = 0, sliders = 0, spinners = 0;
        float stackLeniency = 0.7f;
        var timing = new List<(double, double, bool)>();
        double first = double.NaN, last = 0, breaks = 0;
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        string section = "";
        using (var reader = new StringReader(System.Text.Encoding.UTF8.GetString(bytes)))
        {
            for (string? line; (line = reader.ReadLine()) != null;)
            {
                line = line.Trim();
                if (line.Length == 0 || line.StartsWith("//")) continue;
                if (line.StartsWith('[')) { section = line; continue; }
                var f = line.Split(',');
                switch (section)
                {
                    case "[General]" when line.StartsWith("StackLeniency:"):
                        float.TryParse(line["StackLeniency:".Length..], inv, out stackLeniency);
                        break;
                    // stable only keeps uninherited (red) lines
                    case "[TimingPoints]" when f.Length >= 2 && (f.Length < 7 || f[6].Trim() != "0")
                                               && double.TryParse(f[0], inv, out double time) && double.TryParse(f[1], inv, out double beatLength):
                        timing.Add((beatLength, time, true));
                        break;
                    case "[Events]" when f.Length >= 3 && f[0] is "2" or "Break" && double.TryParse(f[1], inv, out double bs) && double.TryParse(f[2], inv, out double be):
                        breaks += be - bs;
                        break;
                    case "[HitObjects]" when f.Length >= 4 && int.TryParse(f[3], out int type) && double.TryParse(f[2], inv, out double t):
                        if (double.IsNaN(first)) first = t;
                        last = t;
                        if ((type & 1) != 0) circles++;
                        else if ((type & (2 | 128)) != 0) sliders++; // mania hold notes count as sliders in stable
                        else if ((type & 8) != 0) spinners++;
                        break;
                }
            }
        }

        var m = b.Metadata;
        var d = b.Difficulty;
        byte status = (int)b.Status switch
        {
            1 => 4, // ranked
            2 => 5, // approved
            3 => 6, // qualified
            4 => 7, // loved
            -2 or -1 or 0 => 2, // graveyard, WIP, pending
            -4 => 1, // locally modified: unsubmitted
            _ => 0, // unknown: stable asks the server
        };
        int length = (int)b.Length;
        int drain = double.IsNaN(first) ? 0 : (int)Math.Max(0, (last - first - breaks) / 1000);

        return new NewOsuDbEntry(m.Artist, m.ArtistUnicode, m.Title, m.TitleUnicode, m.Author.Username, b.DifficultyName,
            m.AudioFile, md5, osuFile, status, circles, sliders, spinners, File.GetLastWriteTimeUtc(path).Ticks,
            d.ApproachRate, d.CircleSize, d.DrainRate, d.OverallDifficulty, d.SliderMultiplier, (float)b.StarRating,
            drain, length, m.PreviewTime, timing, b.OnlineID, b.BeatmapSet!.OnlineID, stackLeniency,
            (byte)b.Ruleset.OnlineID, m.Source, m.Tags, folder);
    }

    /// <summary>
    /// Adds stable-representable lazer scores to scores.db + Data/r; removes tool-added ones lazer deleted. Stable must be closed.
    /// With <paramref name="write"/> false only counts the scores it would add (marks state the caller doesn't save).
    /// </summary>
    /// <param name="onlyMaps">When given, only scores on these maps (MD5s) are added.</param>
    public void Scores(bool write = true, IReadOnlySet<string>? onlyMaps = null)
    {
        if (!File.Exists(p.ScoresDb)) return;
        var (version, db) = ScoresDb.Read(p.ScoresDb);
        bool changed = false;
        var existing = db.Values.SelectMany(l => l).Select(s => (s.BeatmapMd5, s.Timestamp / TimeSpan.TicksPerSecond)).ToHashSet();
        var fromStable = st.StableScoresInLazer.Values.ToHashSet();

        var scores = lz.Realm.All<ScoreInfo>().Where(s => !s.DeletePending).ToList();
        var live = scores.Select(s => s.ID).ToHashSet();
        st.SkippedScores.IntersectWith(live);

        foreach (var (id, name) in write ? st.LazerScoresInStable.Where(kv => !live.Contains(kv.Key)).ToList() : [])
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
            if (s.BeatmapInfo == null || s.BeatmapInfo.BeatmapSet?.DeletePending == true || s.Ruleset.OnlineID is < 0 or > 3) continue; // a deleted map's scores go with it

            string md5 = s.BeatmapInfo.MD5Hash;
            if (onlyMaps?.Contains(md5) == false) continue;
            long ticks = s.Date.UtcTicks;
            if (existing.Contains((md5, ticks / TimeSpan.TicksPerSecond))) continue; // e.g. originally imported from stable

            var replay = s.Files.FirstOrDefault(f => f.Filename.EndsWith(".osr", StringComparison.OrdinalIgnoreCase));
            if (replay == null || !File.Exists(lz.FilePath(replay.File.Hash))) continue;
            if (write && rep.Paused) break;

            int? mods = LegacyMods(s);
            if (mods == null)
            {
                if (st.SkippedScores.Add(s.ID)) rep.ScoresSkippedMods++; // counted once, not every pass
                continue;
            }

            if (!write)
            {
                rep.ScoresWaiting++;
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

        if (!changed || !write) return;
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
