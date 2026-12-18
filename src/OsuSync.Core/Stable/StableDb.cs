using osu.Game.IO.Legacy;

namespace OsuSync.Core.Stable;

// Formats: https://github.com/ppy/osu/wiki/Legacy-database-file-structure

/// <summary>The few osu!.db fields sync needs. osu!.db is only read: stable adds new Songs folders by itself.</summary>
public record StableBeatmap(string Md5, string Artist, string Title, string Creator, string Difficulty,
    string OsuFile, string Folder, int BeatmapId, int SetId, byte Mode);

public static class OsuDb
{
    public static (int Version, List<StableBeatmap> Beatmaps) Read(string path)
    {
        using var r = new SerializationReader(File.OpenRead(path));
        int version = r.ReadInt32();
        r.ReadInt32(); // folder count
        r.ReadBoolean(); // account unlocked
        r.ReadInt64(); // unlock date
        r.ReadString(); // player name
        int count = r.ReadInt32();
        var maps = new List<StableBeatmap>(count);

        for (int i = 0; i < count; i++)
        {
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

            maps.Add(new StableBeatmap(md5, artist, title, creator, diff, osuFile, folder, beatmapId, setId, mode0));
        }

        r.ReadInt32(); // user permissions
        if (r.RemainingBytes != 0) throw new InvalidDataException($"osu!.db v{version}: {r.RemainingBytes} unparsed bytes, format changed?");
        return (version, maps);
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
