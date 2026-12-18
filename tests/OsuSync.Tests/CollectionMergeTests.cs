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
