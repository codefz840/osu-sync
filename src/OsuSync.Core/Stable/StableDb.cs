using osu.Game.IO.Legacy;

namespace OsuSync.Core.Stable;

// Formats: https://github.com/ppy/osu/wiki/Legacy-database-file-structure

/// <summary>The few osu!.db fields sync needs.</summary>
public record StableBeatmap(string Md5, string Artist, string Title, string Creator, string Difficulty,
    string OsuFile, string Folder, int BeatmapId, int SetId, byte Mode);

/// <summary>Everything an osu!.db entry holds that stable can't fill in itself, for maps the tool adds while stable is closed.</summary>
public record NewOsuDbEntry(string Artist, string ArtistUnicode, string Title, string TitleUnicode, string Creator, string Difficulty,
    string AudioFile, string Md5, string OsuFile, byte RankedStatus, short Circles, short Sliders, short Spinners, long ModifiedTicks,
    float AR, float CS, float HP, float OD, double SliderVelocity, float StarRating, int DrainSeconds, int TotalMs, int PreviewMs,
    IReadOnlyList<(double BeatLength, double Offset, bool Uninherited)> TimingPoints, int BeatmapId, int SetId, float StackLeniency,
    byte Mode, string Source, string Tags, string Folder);

public static class OsuDb
{
    /// <summary>Oldest format <see cref="Patch"/> writes: no per-entry size, float star ratings.</summary>
    public const int MinPatchVersion = 20250107;

    public static (int Version, List<StableBeatmap> Beatmaps) Read(string path)
    {
        using var fs = File.OpenRead(path);
        var maps = new List<StableBeatmap>();
        int version = walk(fs, (m, _, _) => maps.Add(m)).Version;
        return (version, maps);
    }

    record Layout(int Version, long CountPos, long EntriesEnd);

    /// <summary>Parses the whole file, reporting each entry with its byte range. Throws unless it ends exactly at EOF.</summary>
    static Layout walk(Stream s, Action<StableBeatmap, long, long> entry)
    {
        var r = new SerializationReader(s);
        int version = r.ReadInt32();
        r.ReadInt32(); // folder count
        r.ReadBoolean(); // account unlocked
        r.ReadInt64(); // unlock date
        r.ReadString(); // player name
        long countPos = s.Position;
        int count = r.ReadInt32();

        for (int i = 0; i < count; i++)
        {
            long start = s.Position;
            if (version < 20191106) r.ReadInt32(); // entry size
            string artist = r.ReadString(); r.ReadString();
            string title = r.ReadString(); r.ReadString();
            string creator = r.ReadString(), diff = r.ReadString();
            r.ReadString(); // audio file
            string md5 = r.ReadString(), osuFile = r.ReadString();
            r.ReadByte(); // ranked status
            r.ReadBytes(2 * 3 + 8); // object counts, mtime
            r.ReadBytes(version < 20140609 ? 4 : 16); // AR CS HP OD
            r.ReadDouble(); // slider velocity

            if (version >= 20140609)
            {
                for (int mode = 0; mode < 4; mode++)
                {
                    int pairs = r.ReadInt32();
                    // pair: 0x08 int mods, then 0x0d double (0x0c float since 20250107)
                    r.ReadBytes(pairs * (version >= 20250107 ? 1 + 4 + 1 + 4 : 1 + 4 + 1 + 8));
                }
            }

            r.ReadBytes(4 * 3); // drain, total, preview
            r.ReadBytes(r.ReadInt32() * (8 + 8 + 1)); // timing points
            int beatmapId = r.ReadInt32(), setId = r.ReadInt32();
            r.ReadBytes(4 + 4 + 2 + 4); // thread id, grades, local offset, stack leniency
            byte mode0 = r.ReadByte();
            r.ReadString(); r.ReadString(); // source, tags
            r.ReadInt16(); // online offset
            r.ReadString(); // title font
            r.ReadBytes(1 + 8 + 1); // unplayed, last played, osz2
            string folder = r.ReadString();
            r.ReadBytes(8 + 5); // last repo check, 5 override flags
            if (version < 20140609) r.ReadInt16();
            r.ReadBytes(4 + 1); // last modification, mania scroll speed

            entry(new StableBeatmap(md5, artist, title, creator, diff, osuFile, folder, beatmapId, setId, mode0), start, s.Position);
        }

        long entriesEnd = s.Position;
        r.ReadInt32(); // user permissions
        if (s.Position != s.Length) throw new InvalidDataException($"osu!.db v{version}: {s.Length - s.Position} unparsed bytes, format changed?");
        return new Layout(version, countPos, entriesEnd);
    }

    /// <summary>
    /// Drops entries matching <paramref name="remove"/> and appends <paramref name="add"/>, keeping every other byte as is.
    /// The result is parsed back in full before it replaces the original.
    /// </summary>
    public static void Patch(string path, Func<StableBeatmap, bool> remove, IReadOnlyList<NewOsuDbEntry> add, int folderCount)
    {
        byte[] old = File.ReadAllBytes(path);
        var keep = new List<(long Start, long End)>();
        var layout = walk(new MemoryStream(old), (m, a, b) => { if (!remove(m)) keep.Add((a, b)); });
        if (layout.Version < MinPatchVersion) throw new InvalidDataException(L.T($"osu!.db v{layout.Version} 太舊，不寫入", $"osu!.db v{layout.Version} 太旧，不写入", $"osu!.db v{layout.Version} is too old to write"));

        string tmp = path + ".osusync-tmp";
        using (var fs = File.Create(tmp))
        {
            var w = new SerializationWriter(fs);
            w.Write(layout.Version);
            w.Write(folderCount);
            w.Flush();
            fs.Write(old, 8, (int)layout.CountPos - 8); // account flag, unlock date, player name
            w.Write(keep.Count + add.Count);
            w.Flush();
            foreach (var (a, b) in keep) fs.Write(old, (int)a, (int)(b - a));
            foreach (var e in add) writeEntry(w, e);
            w.Flush();
            fs.Write(old, (int)layout.EntriesEnd, old.Length - (int)layout.EntriesEnd); // user permissions
        }

        int n = 0;
        using (var check = File.OpenRead(tmp)) walk(check, (_, _, _) => n++);
        if (n != keep.Count + add.Count) throw new InvalidDataException(L.T("osu!.db 寫入後驗證失敗", "osu!.db 写入后验证失败", "osu!.db failed verification after writing"));
        File.Move(tmp, path, overwrite: true);
    }

    static void writeEntry(SerializationWriter w, NewOsuDbEntry e)
    {
        w.Write(e.Artist); w.Write(e.ArtistUnicode);
        w.Write(e.Title); w.Write(e.TitleUnicode);
        w.Write(e.Creator); w.Write(e.Difficulty);
        w.Write(e.AudioFile); w.Write(e.Md5); w.Write(e.OsuFile);
        w.Write(e.RankedStatus);
        w.Write(e.Circles); w.Write(e.Sliders); w.Write(e.Spinners);
        w.Write(e.ModifiedTicks);
        w.Write(e.AR); w.Write(e.CS); w.Write(e.HP); w.Write(e.OD);
        w.Write(e.SliderVelocity);
        for (int mode = 0; mode < 4; mode++)
        {
            // Only the nomod rating of the map's own mode; stable computes the rest when it needs them.
            if (mode != e.Mode) { w.Write(0); continue; }
            w.Write(1);
            w.Write((byte)0x08); w.Write(0);
            w.Write((byte)0x0c); w.Write(e.StarRating);
        }
        w.Write(e.DrainSeconds); w.Write(e.TotalMs); w.Write(e.PreviewMs);
        w.Write(e.TimingPoints.Count);
        foreach (var (beatLength, offset, uninherited) in e.TimingPoints)
        {
            w.Write(beatLength); w.Write(offset); w.Write(uninherited);
        }
        w.Write(e.BeatmapId); w.Write(e.SetId);
        w.Write(0); // thread id
        for (int i = 0; i < 4; i++) w.Write((byte)9); // grades: none
        w.Write((short)0); // local offset
        w.Write(e.StackLeniency);
        w.Write(e.Mode);
        w.Write(e.Source); w.Write(e.Tags);
        w.Write((short)0); // online offset
        w.Write(""); // title font
        w.Write(true); // unplayed
        w.Write(0L); // last played
        w.Write(false); // osz2
        w.Write(e.Folder);
        w.Write(0L); // last repo check
        for (int i = 0; i < 5; i++) w.Write(false); // ignore sound/skin, disable storyboard/video, visual override
        w.Write(0); // last modification
        w.Write((byte)0); // mania scroll speed
    }
}

public class StableCollection
{
    public string? Name;
    public List<string?> Md5s = new();
}

public static class CollectionDb
{
    public static (int Version, List<StableCollection> Collections) Read(string path)
    {
        using var r = new SerializationReader(File.OpenRead(path));
        int version = r.ReadInt32();
        var list = new List<StableCollection>();
        for (int i = r.ReadInt32(); i > 0; i--)
        {
            var c = new StableCollection { Name = r.ReadString() };
            for (int j = r.ReadInt32(); j > 0; j--) c.Md5s.Add(r.ReadString());
            list.Add(c);
        }
        if (r.RemainingBytes != 0) throw new InvalidDataException("collection.db: trailing bytes");
        return (version, list);
    }

    public static void Write(string path, int version, IReadOnlyList<StableCollection> collections) => AtomicFile.Write(path, w =>
    {
        w.Write(version);
        w.Write(collections.Count);
        foreach (var c in collections)
        {
            w.Write(c.Name);
            w.Write(c.Md5s.Count);
            foreach (string? m in c.Md5s) w.Write(m);
        }
    });
}

public class StableScore
{
    public byte Mode;
    public int Version;
    public string? BeatmapMd5, Player, ReplayMd5, Lifebar;
    public short Count300, Count100, Count50, CountGeki, CountKatu, CountMiss, MaxCombo;
    public int Score, Mods;
    public bool Perfect;
    public long Timestamp; // DateTime ticks (UTC)
    public long OnlineId;
    public double? TargetPracticeAccuracy;

    public const int TargetPracticeMod = 1 << 23;

    /// <summary>Fields shared by a scores.db entry and the start of an .osr file.</summary>
    public static StableScore ReadHeader(SerializationReader r) => new()
    {
        Mode = r.ReadByte(), Version = r.ReadInt32(),
        BeatmapMd5 = r.ReadString(), Player = r.ReadString(), ReplayMd5 = r.ReadString(),
        Count300 = r.ReadInt16(), Count100 = r.ReadInt16(), Count50 = r.ReadInt16(),
        CountGeki = r.ReadInt16(), CountKatu = r.ReadInt16(), CountMiss = r.ReadInt16(),
        Score = r.ReadInt32(), MaxCombo = r.ReadInt16(), Perfect = r.ReadBoolean(), Mods = r.ReadInt32(),
        Lifebar = r.ReadString(), Timestamp = r.ReadInt64(),
    };

    public void WriteHeader(SerializationWriter w)
    {
        w.Write(Mode); w.Write(Version);
        w.Write(BeatmapMd5); w.Write(Player); w.Write(ReplayMd5);
        w.Write(Count300); w.Write(Count100); w.Write(Count50);
        w.Write(CountGeki); w.Write(CountKatu); w.Write(CountMiss);
        w.Write(Score); w.Write(MaxCombo); w.Write(Perfect); w.Write(Mods);
        w.Write(Lifebar); w.Write(Timestamp);
    }
}

public static class Osr
{
    /// <summary>
    /// Rewrites a lazer-encoded replay as a stable one: stable's version number, the given (classic) score,
    /// and without lazer's trailing score-info block. Returns the header (with the patched values).
    /// </summary>
    public static StableScore ToStable(string lazerOsr, string stableOsr, int stableVersion, int classicScore, int legacyMods, long timestamp)
    {
        using var r = new SerializationReader(File.OpenRead(lazerOsr));
        var h = StableScore.ReadHeader(r);
        byte[] frames = r.ReadBytes(r.ReadInt32());
        h.OnlineId = r.ReadInt64();
        h.Version = stableVersion;
        h.Score = classicScore;
        h.Mods = legacyMods;
        h.Timestamp = timestamp;

        AtomicFile.Write(stableOsr, w =>
        {
            h.WriteHeader(w);
            w.WriteByteArray(frames); // length-prefixed
            w.Write(h.OnlineId);
        });
        return h;
    }
}

public static class StableScoreFiles
{
    /// <summary>stable's local replay path, relative to Data/r: {beatmapMd5}-{timestamp as Windows FILETIME}.osr</summary>
    public static string ReplayFileName(StableScore s) => $"{s.BeatmapMd5}-{new DateTime(s.Timestamp, DateTimeKind.Utc).ToFileTimeUtc()}.osr";
}

public static class ScoresDb
{
    public static (int Version, Dictionary<string, List<StableScore>> ByBeatmap) Read(string path)
    {
        using var r = new SerializationReader(File.OpenRead(path));
        int version = r.ReadInt32();
        var map = new Dictionary<string, List<StableScore>>();
        for (int i = r.ReadInt32(); i > 0; i--)
        {
            string md5 = r.ReadString();
            var scores = new List<StableScore>();
            for (int j = r.ReadInt32(); j > 0; j--)
            {
                var s = StableScore.ReadHeader(r);
                if (r.ReadInt32() != -1) throw new InvalidDataException("scores.db: expected -1 marker");
                s.OnlineId = r.ReadInt64();
                if ((s.Mods & StableScore.TargetPracticeMod) != 0) s.TargetPracticeAccuracy = r.ReadDouble();
                scores.Add(s);
            }
            map[md5] = scores;
        }
        if (r.RemainingBytes != 0) throw new InvalidDataException("scores.db: trailing bytes");
        return (version, map);
    }

    public static void Write(string path, int version, IReadOnlyDictionary<string, List<StableScore>> byBeatmap) => AtomicFile.Write(path, w =>
    {
        w.Write(version);
        w.Write(byBeatmap.Count);
        foreach (var (md5, scores) in byBeatmap)
        {
            w.Write(md5);
            w.Write(scores.Count);
            foreach (var s in scores)
            {
                s.WriteHeader(w);
                w.Write(-1);
                w.Write(s.OnlineId);
                if ((s.Mods & StableScore.TargetPracticeMod) != 0) w.Write(s.TargetPracticeAccuracy ?? 0);
            }
        }
    });
}

public static class AtomicFile
{
    /// <summary>Write to a temp file next to the target, then swap it in, so a crash never leaves a half-written db.</summary>
    public static void Write(string path, Action<SerializationWriter> write)
    {
        string tmp = path + ".osusync-tmp";
        using (var w = new SerializationWriter(File.Create(tmp)))
            write(w);
        File.Move(tmp, path, overwrite: true);
    }
}
