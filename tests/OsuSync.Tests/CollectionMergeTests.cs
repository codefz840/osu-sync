using OsuSync.Core;
using Xunit;

public class CollectionMergeTests
{
    static HashSet<string> S(params string[] x) => [..x];

    [Fact]
    public void FirstMergeUnionsBothWays()
    {
        var st = new CollectionState();
        var (l, s) = CollectionMerge.Merge(st, S("a", "b"), S("b", "c"));
        Assert.Equal(S("a", "b", "c"), l);
        Assert.Equal(S("a", "b", "c"), s);
        Assert.Equal(S("a"), st.AddedToStable);
        Assert.Equal(S("c"), st.AddedToLazer);
    }

    [Fact]
    public void RemovalOnlyDropsToolAddedEntries()
    {
        var st = new CollectionState();
        CollectionMerge.Merge(st, S("a", "b"), S("b", "c"));

        // lazer user removes "a" (tool copied it to stable) and "b" (stable's own): only "a" leaves stable.
        var (l, s) = CollectionMerge.Merge(st, S("c"), S("a", "b", "c"));
        Assert.Equal(S("b", "c"), s);
        Assert.Equal(S("c"), l); // "b" is not re-added to lazer

        // Stable stays diverged on "b" across further runs without ping-pong.
        (l, s) = CollectionMerge.Merge(st, l, s);
        Assert.Equal(S("c"), l);
        Assert.Equal(S("b", "c"), s);
    }

    [Fact]
    public void StableRemovalOfToolAddedEntryRemovesFromLazer()
    {
        var st = new CollectionState();
        CollectionMerge.Merge(st, S("a"), S("c"));
        var (l, s) = CollectionMerge.Merge(st, S("a", "c"), S("a"));
        Assert.Equal(S("a"), l);
        Assert.Equal(S("a"), s);
    }

    [Fact]
    public void ReAddAfterRemovalPropagates()
    {
        var st = new CollectionState();
        CollectionMerge.Merge(st, S("a"), S());
        CollectionMerge.Merge(st, S(), S("a")); // removed in lazer → removed from stable
        var (l, s) = CollectionMerge.Merge(st, S("a"), S()); // re-added in lazer
        Assert.Equal(S("a"), s);
    }
}

public class CollectionCountTests
{
    [Fact]
    public void CountsNewAndUpdatedPerSide()
    {
        var lazer = new (string, IEnumerable<string>)[] { ("both", ["a", "b"]), ("lazerOnly", ["c"]) };
        var stable = new List<OsuSync.Core.Stable.StableCollection>
        {
            new() { Name = "both", Md5s = { "a" } },
            new() { Name = "stableOnly", Md5s = { "d" } },
        };
        var r = OsuSync.Core.CollectionSync.Merge(new OsuSync.Core.SyncState(), lazer, stable);
        Assert.Equal((1, 0, 1, 1), (r.LazerNew, r.LazerUpdated, r.StableNew, r.StableUpdated)); // lazer gains stableOnly; stable gains lazerOnly and "b" in both
        Assert.Equal(3, r.Changed); // each collection counted once, though "both" changes only on one side
    }
}

public class SkinDiffTests
{
    static Dictionary<string, string> d(params (string, string)[] kv) => kv.ToDictionary(x => x.Item1, x => x.Item2);
    static readonly Func<string, OsuSync.Core.SkinSide> stableNewer = _ => OsuSync.Core.SkinSide.Stable;

    [Fact]
    public void ChangedSideWinsAndDeletionsCarryOver()
    {
        var b = d(("a", "1"), ("b", "1"), ("c", "1"), ("d", "1"));
        var s = d(("a", "2"), ("b", "1"), ("d", "1"), ("e", "1"));            // a edited, c deleted, e added in stable
        var l = d(("a", "1"), ("b", "3"), ("c", "1"), ("f", "1"));            // b edited, d deleted, f added in lazer
        var c = OsuSync.Core.SkinSync.Diff(b, s, l, stableNewer).OrderBy(x => x.Key).Select(x => (x.Key, x.Target, x.Delete)).ToList();
        Assert.Equal(new[]
        {
            ("a", OsuSync.Core.SkinSide.Lazer, false), ("b", OsuSync.Core.SkinSide.Stable, false), ("c", OsuSync.Core.SkinSide.Lazer, true),
            ("d", OsuSync.Core.SkinSide.Stable, true), ("e", OsuSync.Core.SkinSide.Lazer, false), ("f", OsuSync.Core.SkinSide.Stable, false),
        }, c);
    }

    [Fact]
    public void BothChangedNewerWinsButEditBeatsDeletion()
    {
        var b = d(("a", "1"), ("b", "1"));
        var c = OsuSync.Core.SkinSync.Diff(b, d(("a", "2")), d(("a", "3"), ("b", "4")), _ => OsuSync.Core.SkinSide.Lazer)
                    .OrderBy(x => x.Key).Select(x => (x.Key, x.Target, x.Delete)).ToList();
        // a: both edited, lazer newer → stable gets it; b: stable deleted, lazer edited → the edit is kept
        Assert.Equal(new[] { ("a", OsuSync.Core.SkinSide.Stable, false), ("b", OsuSync.Core.SkinSide.Stable, false) }, c);
    }

    [Fact]
    public void SkinIniDoesNotMakeSkinsDiffer()
    {
        Assert.Null(OsuSync.Core.SkinSync.Differs(d(("skin.ini", "1"), ("a", "1")), d(("skin.ini", "2"), ("a", "1"))));
        Assert.Equal(["b"], OsuSync.Core.SkinSync.Differs(d(("a", "1")), d(("a", "1"), ("b", "1")))!);
    }
}
