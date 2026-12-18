using osu.Framework.Platform;
using osu.Game.Beatmaps;
using osu.Game.Collections;
using osu.Game.Database;
using osu.Game.Scoring;
using Realms;

var dir = args[0];
int Count(string type) { using var r = Realm.GetInstance(new RealmConfiguration(Path.Combine(dir, "client.realm")) { IsReadOnly = true, IsDynamic = true }); return r.DynamicApi.All(type).Count(); }
Console.WriteLine($"before: sets={Count("BeatmapSet")} scores={Count("Score")}");
using (var realm = new RealmAccess(new NativeStorage(dir), "client.realm"))
{
    realm.Run(r =>
    {
        Console.WriteLine($"sets={r.All<BeatmapSetInfo>().Count()} pendingDelete={r.All<BeatmapSetInfo>().Count(s => s.DeletePending)} protected={r.All<BeatmapSetInfo>().Count(s => s.Protected)}");
        var s = r.All<BeatmapSetInfo>().First(x => !x.Protected);
        Console.WriteLine($"sample set: {s.OnlineID} {s.Metadata.Artist} - {s.Metadata.Title}, files={s.Files.Count}, first={s.Files[0].Filename} -> {s.Files[0].File.Hash}");
        foreach (var c in r.All<BeatmapCollection>()) Console.WriteLine($"collection '{c.Name}': {c.BeatmapMD5Hashes.Count}");
        var sc = r.All<ScoreInfo>().First();
        Console.WriteLine($"sample score: {sc.TotalScore} legacy={sc.LegacyTotalScore} ver={sc.TotalScoreVersion} mods={sc.ModsJson} files={sc.Files.Count} ruleset={sc.Ruleset.ShortName}");
        Console.WriteLine($"scores legacy-total-present={r.All<ScoreInfo>().Count(x => x.LegacyTotalScore != null)} with-replay={r.All<ScoreInfo>().ToList().Count(x => x.Files.Count > 0)}");
    });
}
Console.WriteLine($"after: sets={Count("BeatmapSet")} scores={Count("Score")}");
