using OsuSync.Core.Stable;
using Xunit;

public class StableDbTests
{
    static string Tmp(string name) => Path.Combine(Directory.CreateTempSubdirectory("osusync-test").FullName, name);

    [Fact]
    public void CollectionDbRoundTrip()
    {
        string a = Tmp("collection.db"), b = Tmp("collection.db");
        CollectionDb.Write(a, 20261118, [new StableCollection { Name = "練習", Md5s = { "abc", null, "" } }, new StableCollection { Name = null }]);
        var (v, cols) = CollectionDb.Read(a);
        Assert.Equal("練習", cols[0].Name);
        Assert.Equal(new string?[] { "abc", null, "" }, cols[0].Md5s);
        CollectionDb.Write(b, v, cols);
        Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(b));
    }

    [Fact]
    public void ScoresDbRoundTripIncludingTargetPractice()
    {
        string a = Tmp("scores.db"), b = Tmp("scores.db");
        var tp = new StableScore { BeatmapMd5 = "m1", Player = "p", Mods = StableScore.TargetPracticeMod | 8, TargetPracticeAccuracy = 0.97, Score = 123, Timestamp = 638_000_000_000_000_000 };
        var plain = new StableScore { BeatmapMd5 = "m1", Player = "p", ReplayMd5 = "r", Count300 = 5, MaxCombo = 7, Perfect = true, OnlineId = 42 };
        ScoresDb.Write(a, 20261118, new Dictionary<string, List<StableScore>> { ["m1"] = [tp, plain], ["m2"] = [] });
        var (v, read) = ScoresDb.Read(a);
        Assert.Equal(0.97, read["m1"][0].TargetPracticeAccuracy);
        Assert.Equal(42, read["m1"][1].OnlineId);
        ScoresDb.Write(b, v, read);
        Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(b));
    }

    /// <summary>Real-file check, only when OSU_STABLE_DIR is set. Reads the user's files, writes copies to temp.</summary>
    [Fact]
    public void RealStableFilesRoundTrip()
    {
        string? dir = Environment.GetEnvironmentVariable("OSU_STABLE_DIR");
        if (dir == null) return;

        var (osuVersion, maps) = OsuDb.Read(Path.Combine(dir, "osu!.db"));
        Assert.NotEmpty(maps);
        Assert.All(maps, m => Assert.Equal(32, m.Md5.Length));
        Console.WriteLine($"osu!.db v{osuVersion}: {maps.Count} beatmaps, {maps.Select(m => m.Folder).Distinct().Count()} folders");

        string col = Path.Combine(dir, "collection.db"), colOut = Tmp("collection.db");
        var (cv, cols) = CollectionDb.Read(col);
        CollectionDb.Write(colOut, cv, cols);
        Assert.Equal(File.ReadAllBytes(col), File.ReadAllBytes(colOut));
        Console.WriteLine($"collection.db v{cv}: {cols.Count} collections, byte-identical");

        string sc = Path.Combine(dir, "scores.db"), scOut = Tmp("scores.db");
        var (sv, scores) = ScoresDb.Read(sc);
        ScoresDb.Write(scOut, sv, scores);
        Assert.Equal(File.ReadAllBytes(sc), File.ReadAllBytes(scOut));
        Console.WriteLine($"scores.db v{sv}: {scores.Values.Sum(l => l.Count)} scores, byte-identical");

        // stable names local replays Data/r/{beatmapMd5}-{timestamp as Windows FILETIME}.osr
        var all = scores.Values.SelectMany(l => l).ToList();
        int found = all.Count(s => File.Exists(Path.Combine(dir, "Data", "r", StableScoreFiles.ReplayFileName(s))));
        Console.WriteLine($"replays found by naming rule: {found}/{all.Count}");
        Assert.True(found > 0);
    }
}
