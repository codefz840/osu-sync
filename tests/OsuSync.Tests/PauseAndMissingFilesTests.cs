using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets;
using OsuSync.Core;
using Xunit;

public class PauseAndMissingFilesTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("osusync-test").FullName;
    readonly SyncPaths p;
    readonly SyncState st = new();

    public PauseAndMissingFilesTests()
    {
        p = new SyncPaths(Path.Combine(root, "lazer"), Path.Combine(root, "stable"), Path.Combine(root, "data"));
        Directory.CreateDirectory(p.LazerDir);
        Directory.CreateDirectory(p.Songs);
    }

    public void Dispose() => Directory.Delete(root, true);

    static string osu(string title) => $"osu file format v14\n\n[General]\nAudioFilename: audio.mp3\n\n[Metadata]\nTitle:{title}\nArtist:a\nCreator:c\nVersion:v\n\n[Difficulty]\nCircleSize:4\n\n[TimingPoints]\n0,500,4,2,0,50,1,0\n\n[HitObjects]\n100,100,1000,1,0\n";

    void stableMap(string folder, string content)
    {
        Directory.CreateDirectory(Path.Combine(p.Songs, folder));
        File.WriteAllText(Path.Combine(p.Songs, folder, "a.osu"), content);
    }

    /// <summary>One stable → lazer pass, with lazer taken as closed.</summary>
    SyncReport toLazer(CancellationTokenSource? pause = null)
    {
        SynchronizationContext.SetSynchronizationContext(null); // realm would post to xunit's context, on another thread, and abort
        if (!File.Exists(p.Realm))
        {
            var storage = new NativeStorage(p.LazerDir);
            using var realm = new RealmAccess(storage, "client.realm");
            new RealmRulesetStore(realm, storage).Dispose(); // registers the rulesets, as lazer's first start does
        }
        var rep = new SyncReport { Pause = pause?.Token ?? default, Progress = (_, _, _) => pause?.Cancel() };
        var s2l = new StableToLazer(p, st, rep);
        using var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir);
        var plan = s2l.Plan(lz, [], null, null, false);
        if (plan.Any) Assert.True(s2l.Apply(plan, new Trash(p.LazerDir), () => false));
        rep.FinishEvents();
        return rep;
    }

    SyncReport toStable(CancellationTokenSource? pause = null)
    {
        var rep = new SyncReport { Pause = pause?.Token ?? default, Progress = (_, _, _) => pause?.Cancel() };
        using var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir);
        new LazerToStable(p, st, lz, new Trash(p.StableDir), rep).Beatmaps([], false);
        rep.FinishEvents();
        return rep;
    }

    /// <summary>Fills lazer with maps stable then doesn't have.</summary>
    void onlyInLazer(params string[] titles)
    {
        foreach (string t in titles) stableMap(t, osu(t));
        toLazer();
        foreach (string t in titles) Directory.Delete(Path.Combine(p.Songs, t), true);
        st.StableFoldersInLazer.Clear();
        st.KnownLazerSets.Clear();
    }

    [Fact]
    public void ABrokenStableMapIsSkippedWarnedOnceAndRetriedWhenItChanges()
    {
        stableMap("1 broken", "");
        stableMap("2 good", osu("good"));

        var first = toLazer();
        Assert.Equal(1, first.SetsImported);
        Assert.Single(first.Events, e => e.StartsWith('⚠') && e.Contains("1 broken"));
        Assert.Empty(toLazer().Events);

        stableMap("1 broken", osu("fixed"));
        File.SetLastWriteTimeUtc(Path.Combine(p.Songs, "1 broken", "a.osu"), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(1, toLazer().SetsImported);
    }

    [Fact]
    public void ALazerMapWithALostFileIsSkippedWarnedOnceAndSyncedOnceItIsBack()
    {
        onlyInLazer("one", "two", "three");
        string blob;
        using (var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir))
            blob = lz.FilePath(lz.Realm.All<BeatmapSetInfo>().ToList().Single(s => s.Metadata.Title == "two").Files.Single().File.Hash);
        File.Move(blob, blob + ".lost");

        var first = toStable();
        Assert.Equal(2, first.SetsLinked);
        Assert.Single(first.Events, e => e.StartsWith('⚠') && e.Contains("two"));
        Assert.False(Directory.Exists(Path.Combine(p.Songs, "a - two")));
        Assert.Empty(toStable().Events);

        File.Move(blob + ".lost", blob);
        Assert.Equal(1, toStable().SetsLinked);
        Assert.Empty(st.IncompleteLazerSets);
    }

    [Fact]
    public void PausingStopsAfterTheMapAtHandAndTheNextPassDoesTheRest()
    {
        onlyInLazer("one", "two", "three");
        var paused = toStable(new CancellationTokenSource());
        Assert.True(paused.Paused);
        Assert.Equal(1, paused.SetsLinked);
        Assert.Single(st.LazerSetsInStable);
        var rest = toStable();
        rest.Include(paused);
        Assert.Equal(3, rest.SetsLinked);
        Assert.Equal(3, Directory.GetDirectories(p.Songs).Length);

        foreach (string t in new[] { "x", "y", "z" }) stableMap(t, osu(t));
        Assert.Equal(1, toLazer(new CancellationTokenSource()).SetsImported);
        Assert.Equal(2, toLazer().SetsImported);
    }

    [Fact]
    public void FreeingSpaceCanBePausedAndLeavesChangedOrDeletedFilesAlone()
    {
        var found = new List<Dedupe.Candidate>();
        foreach (string n in new[] { "a", "edited", "deleted", "b" })
        {
            string stable = Path.Combine(p.Songs, n, "f"), blob = Path.Combine(p.LazerDir, n);
            Directory.CreateDirectory(Path.GetDirectoryName(stable)!);
            File.WriteAllText(stable, "same" + n);
            File.WriteAllText(blob, "same" + n);
            found.Add(new Dedupe.Candidate(stable, blob, new FileInfo(stable).Length, File.GetLastWriteTimeUtc(stable)));
        }
        File.WriteAllText(found[1].StablePath, "sameEDITED"); // same length
        File.SetLastWriteTimeUtc(found[1].StablePath, DateTime.UtcNow.AddMinutes(1));
        Directory.Delete(Path.GetDirectoryName(found[2].StablePath)!, true);

        var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Equal((0, 0), Dedupe.Swap(new Linker(), found, ct: stop.Token));

        var (saved, done) = Dedupe.Swap(new Linker(), found);
        Assert.Equal((found[0].Size + found[3].Size, 4), (saved, done));
        Assert.True(Linker.SameFile(found[0].StablePath, found[0].LazerBlob) || File.ReadAllText(found[0].StablePath) == "samea");
        Assert.Equal("sameEDITED", File.ReadAllText(found[1].StablePath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(found[2].StablePath)));
        Assert.Empty(Directory.EnumerateFiles(p.Songs, "*.osusync-tmp", SearchOption.AllDirectories));
    }
}
