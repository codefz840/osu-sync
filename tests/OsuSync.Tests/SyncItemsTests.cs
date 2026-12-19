using System.Text.Json;
using OsuSync.Core;
using Xunit;

public class SyncItemsTests
{
    static readonly FirstSyncPreview all = new("pair", ToStable: 10, ToLazer: 5, CanLink: false, BytesToStable: 3L << 40, BytesToLazer: 100, FreeStable: 1L << 40, FreeLazer: 1L << 40,
        ScoresToStable: 7, ScoresToLazer: 4, Collections: new CollectionResult { LazerChanged = true }, SkinsToLazer: 2, SkinConflicts: [new SkinConflict("x", null, null, 0, 0)],
        SharedScoresToStable: 3, SharedScoresToLazer: 1);

    [Fact]
    public void UntickedBeatmapsCountOnlyScoresOnSharedMapsAndNeedNoSpace()
    {
        Assert.False(all.Fits);
        var f = all.For(SyncItems.Scores | SyncItems.Collections | SyncItems.Skins);
        Assert.Equal((0, 0, 0L, 0L), (f.ToStable, f.ToLazer, f.BytesToStable, f.BytesToLazer));
        Assert.Equal((3, 1), (f.ScoresToStable, f.ScoresToLazer));
        Assert.True(f.Fits);
        Assert.Equal((7, 4), (all.For(SyncItems.All).ScoresToStable, all.For(SyncItems.All).ScoresToLazer));
    }

    [Fact]
    public void UntickedCategoriesAddNothing()
    {
        var f = all.For(SyncItems.None);
        Assert.True(f.Nothing);
        Assert.Null(f.Collections);
        Assert.Null(f.SkinConflicts);
        Assert.Equal(SyncItems.None, f.Items);
        Assert.False(all.For(SyncItems.Skins).Nothing); // the skin conflict still needs a pick
    }

    [Fact]
    public void ConfigKeepsTheChoiceAndDefaultsToAll()
    {
        Assert.Equal(SyncItems.All, JsonSerializer.Deserialize<AppConfig>("{}")!.Sync);
        string json = JsonSerializer.Serialize(new AppConfig { Sync = SyncItems.Beatmaps | SyncItems.Skins });
        Assert.Contains("\"Beatmaps, Skins\"", json);
        Assert.Equal(SyncItems.Beatmaps | SyncItems.Skins, JsonSerializer.Deserialize<AppConfig>(json)!.Sync);
    }
}
