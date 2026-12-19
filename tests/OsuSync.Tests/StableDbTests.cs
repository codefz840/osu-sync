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

    [Fact]
    public void OsuDbPatchAddsAndRemovesEntriesKeepingTheRest()
    {
        string path = Tmp("osu!.db");
        using (var w = new osu.Game.IO.Legacy.SerializationWriter(File.Create(path)))
        {
            w.Write(20261118); w.Write(3); w.Write(true); w.Write(0L); w.Write("玩家");
            w.Write(0); // no entries
            w.Write(7); // user permissions
        }

        NewOsuDbEntry entry(string folder, string md5, byte mode) => new("A", "A", "T", "標題", "C", "Hard", "audio.mp3", md5, "x.osu", 4, 10, 5, 1, 1,
            9, 4, 5, 8, 1.4, 5.5f, 60, 61000, 1000, [(500, 0, true)], 123, 45, 0.7f, mode, "src", "tags", folder);

        OsuDb.Patch(path, _ => false, [entry("f1", "m1", 0), entry("f2", "m2", 3)], 5);
        var (v, maps) = OsuDb.Read(path);
        Assert.Equal(20261118, v);
        Assert.Equal(["m1", "m2"], maps.Select(m => m.Md5));
        Assert.Equal(new StableBeatmap("m2", "A", "T", "C", "Hard", "x.osu", "f2", 123, 45, 3), maps[1]);

        OsuDb.Patch(path, m => m.Folder == "f1", [], 4);
        Assert.Equal(["m2"], OsuDb.Read(path).Beatmaps.Select(m => m.Md5));
        using var r = new osu.Game.IO.Legacy.SerializationReader(File.OpenRead(path));
        Assert.Equal((20261118, 4, true, 0L, "玩家"), (r.ReadInt32(), r.ReadInt32(), r.ReadBoolean(), r.ReadInt64(), r.ReadString()));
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

public class SyncedOutputCheck
{
    /// <summary>Checks a sync output dir (OSU_SYNC_TEST_STABLE): scores.db parses, every tool replay parses to EOF with stable's version.</summary>
    [Fact]
    public void ReplaysAreStableFormat()
    {
        string? dir = Environment.GetEnvironmentVariable("OSU_SYNC_TEST_STABLE");
        if (dir == null) return;
        var (v, db) = ScoresDb.Read(Path.Combine(dir, "scores.db"));
        int checkedCount = 0;
        foreach (var s in db.Values.SelectMany(l => l))
        {
            string f = Path.Combine(dir, "Data", "r", StableScoreFiles.ReplayFileName(s));
            Assert.True(File.Exists(f), f);
            using var r = new osu.Game.IO.Legacy.SerializationReader(File.OpenRead(f));
            var h = StableScore.ReadHeader(r);
            r.ReadBytes(r.ReadInt32());
            r.ReadInt64();
            if (h.Version != v) continue; // stable's own replays keep their original version
            Assert.Equal(0, r.RemainingBytes);
            Assert.Equal(s.Score, h.Score);
            Assert.Equal(s.Mods, h.Mods);
            checkedCount++;
        }
        Console.WriteLine($"tool-written replays verified: {checkedCount}");
        Assert.True(checkedCount > 0);
    }
}

public class LinkerTests
{
    [Fact]
    public void HardlinkIsSameFileAndCopyIsNot()
    {
        string dir = Directory.CreateTempSubdirectory("osusync-link").FullName;
        string src = Path.Combine(dir, "a.bin");
        File.WriteAllBytes(src, [1, 2, 3]);

        var kind = new OsuSync.Core.Linker().Link(src, Path.Combine(dir, "sub", "b.bin"));
        Assert.NotEqual(OsuSync.Core.LinkKind.Copy, kind); // tmp is on a local fs that supports links
        Assert.Equal(kind == OsuSync.Core.LinkKind.Hardlink, OsuSync.Core.Linker.SameFile(src, Path.Combine(dir, "sub", "b.bin")));

        File.Copy(src, Path.Combine(dir, "c.bin"));
        Assert.False(OsuSync.Core.Linker.SameFile(src, Path.Combine(dir, "c.bin")));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(dir, "sub", "b.bin")));
        if (kind == OsuSync.Core.LinkKind.Hardlink) Assert.Equal(2, OsuSync.Core.Linker.LinkCount(src));
    }
}

[Collection("L.Lang")] // shares the static language with LangTests
public class ActivityTests
{
    [Fact]
    public void ManyMapsFoldIntoOneLineAndFewAreListed()
    {
        OsuSync.Core.L.Lang = "zh-Hant"; // the folded line is worded per language
        var rep = new OsuSync.Core.SyncReport();
        for (int i = 0; i < 31; i++) rep.SetEvent("[lazer → stable] 新增", $"map {i}");
        rep.SetEvent("[stable] 移到回收區", "old map");
        rep.Event("other");
        rep.FinishEvents();
        Assert.Equal(["[lazer → stable] 新增 31 個圖譜", "[stable] 移到回收區：old map", "other"], rep.Events);
    }

    [Fact]
    public void ActivityLogKeepsRecentAndDropsOld()
    {
        string dir = Directory.CreateTempSubdirectory("osusync-test").FullName;
        File.WriteAllLines(OsuSync.Core.ActivityLog.Path(dir), [$"{DateTime.Now.AddDays(-40):yyyy-MM-dd HH:mm}\told", $"{DateTime.Now.AddDays(-1):yyyy-MM-dd HH:mm}\tkept"]);
        OsuSync.Core.ActivityLog.Append(dir, ["new"], ["debug detail"]);
        Assert.Equal(["new", "kept"], OsuSync.Core.ActivityLog.Recent(dir, 10).Select(x => x.Text));
        Assert.DoesNotContain("old", File.ReadAllText(OsuSync.Core.ActivityLog.Path(dir)));
        Assert.Contains("debug detail", File.ReadAllText(Path.Combine(dir, "debug.log")));
    }
}

public class StatePathTests
{
    [Fact]
    public void EachPathPairHasItsOwnStateAndTheOldFileMovesToTheCurrentPair()
    {
        string data = Directory.CreateTempSubdirectory("osusync-test").FullName;
        File.WriteAllText(Path.Combine(data, "state.json"), "{}");
        var a = new OsuSync.Core.SyncPaths("/games/lazer", "/games/stable", data);
        var aSlash = new OsuSync.Core.SyncPaths("/games/lazer/", "/games/stable/", data);
        var b = new OsuSync.Core.SyncPaths("/games/lazer", "/other/stable", data);

        Assert.Equal(a.StatePath, aSlash.StatePath);
        Assert.True(File.Exists(a.StatePath));
        Assert.False(File.Exists(Path.Combine(data, "state.json")));
        Assert.NotEqual(a.StatePath, b.StatePath);
        Assert.False(File.Exists(b.StatePath));
    }
}

public class FirstSyncPreviewTests
{
    const long GB = 1L << 30;

    [Fact]
    public void CopiesMustFitEachDriveWithRoomToSpareWhileLinksAlwaysFit()
    {
        var p = new OsuSync.Core.FirstSyncPreview("x", 10, 1, false, 40 * GB, 1 * GB, 50 * GB, 3 * GB);
        Assert.True(p.Fits);
        Assert.False((p with { FreeStable = 40 * GB }).Fits); // no headroom left
        Assert.False((p with { FreeLazer = GB }).Fits);
        Assert.True((p with { CanLink = true, FreeStable = 0 }).Fits);
    }

    [Fact]
    public void CanLinkWithinOneFolderTreeAndLeavesNoProbeBehind()
    {
        string root = Directory.CreateTempSubdirectory("osusync-test").FullName;
        Directory.CreateDirectory(Path.Combine(root, "a"));
        Directory.CreateDirectory(Path.Combine(root, "b"));
        Assert.True(OsuSync.Core.SyncEngine.CanLink(Path.Combine(root, "a"), Path.Combine(root, "b")));
        Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
    }
}

public class ShareTests
{
    [Fact]
    public void ACopySharesNothingButAHardlinkOrReflinkShares()
    {
        string dir = Directory.CreateTempSubdirectory("osusync-test").FullName;
        string a = Path.Combine(dir, "a"), copy = Path.Combine(dir, "copy"), linked = Path.Combine(dir, "linked");
        var data = new byte[64 * 1024]; // big enough not to be stored inline
        new Random(1).NextBytes(data);
        File.WriteAllBytes(a, data);
        File.WriteAllBytes(copy, data); // not File.Copy: on btrfs that reflinks
        var kind = new OsuSync.Core.Linker().Link(a, linked);
        Assert.False(OsuSync.Core.Linker.Shares(a, copy));
        Assert.Equal(kind != OsuSync.Core.LinkKind.Copy, OsuSync.Core.Linker.Shares(a, linked));
    }
}

public class RunningFolderTests
{
    [Theory]
    [InlineData("Z:\\home\\me\\osu!\\osu!.exe\0", "/home/me/osu!")]
    [InlineData("/usr/bin/wine\0Z:\\home\\me\\games\\osu!\\OSU!.EXE\0-devserver\0", "/home/me/games/osu!")]
    [InlineData("C:\\osu!\\osu!.exe\0", null)] // another Wine drive: left to the working directory
    [InlineData("/usr/bin/osu-lazer\0", null)]
    public void StableFolderComesFromWinesZDrivePath(string cmdline, string? expected) =>
        Assert.Equal(expected, OsuSync.Core.GameDetector.StableFolderFromCmdline(cmdline));
}

public class FeedLazerTests
{
    [Fact]
    public void UpdatesAreFedToRunningLazerToo()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var p = new OsuSync.Core.SyncPaths(Path.Combine(root, "lazer"), Path.Combine(root, "stable"), Path.Combine(root, "data"));
            foreach (string f in new[] { "new map", "new version" })
            {
                Directory.CreateDirectory(Path.Combine(p.Songs, f));
                File.WriteAllText(Path.Combine(p.Songs, f, "a.osu"), f);
            }
            var st = new OsuSync.Core.SyncState();
            var plan = new OsuSync.Core.StableToLazerPlan();
            plan.ImportFolders.Add("new map");
            plan.FolderMd5s["new map"] = ["m1"];
            plan.UpdateSets.Add(("new version", Guid.NewGuid()));
            plan.FolderMd5s["new version"] = ["m2"];
            var handed = new List<string>();

            int pending = new OsuSync.Core.StableToLazer(p, st, new OsuSync.Core.SyncReport()).FeedLazer(plan, osz => { handed.Add(Path.GetFileNameWithoutExtension(osz)); return true; });

            Assert.Equal(0, pending);
            Assert.Equal(["new map", "new version"], handed);
            Assert.Equal(["m2"], st.FedToLazer["new version"]);
        }
        finally { Directory.Delete(root, true); }
    }
}

[Collection("L.Lang")]
public class LangTests
{
    [Theory]
    [InlineData("zh-TW", "", "zh-Hant")]
    [InlineData("zh-HK", "", "zh-Hant")]
    [InlineData("zh-CN", "", "zh-Hans")]
    [InlineData("en-US", "", "en")]
    [InlineData("ja-JP", "", "en")]
    [InlineData("en-US", "zh-Hans", "zh-Hans")]
    [InlineData("zh-TW", "bogus", "zh-Hant")]
    public void ConfiguredLanguageWinsElseTheSystems(string culture, string configured, string expected)
    {
        var was = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new(culture);
        try
        {
            OsuSync.Core.L.Set(configured);
            Assert.Equal(expected, OsuSync.Core.L.Lang);
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = was; }
    }
}
