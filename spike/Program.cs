using System.Diagnostics;
using OsuSync.Core;
using OsuSync.Core.Stable;

// Manual e2e harness: lazer -> a test stable dir. Usage: spike <lazerDir> <stableDir> <dataDir>
var p = new SyncPaths(args[0], args[1], args[2]);
var st = SyncState.Load(p.StatePath);
var rep = new SyncReport();
var sw = Stopwatch.StartNew();
using (var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir))
{
    Console.WriteLine($"snapshot {sw.ElapsedMilliseconds}ms");
    var sync = new LazerToStable(p, st, lz, new Trash(p.StableDir), rep);
    sync.Beatmaps(OsuDb.Read(p.OsuDb).Beatmaps);
    Console.WriteLine($"beatmaps {sw.ElapsedMilliseconds}ms");
    sync.Scores();
    Console.WriteLine($"scores {sw.ElapsedMilliseconds}ms");
}
st.Save(p.StatePath);
Console.WriteLine($"linked={rep.SetsLinked} removed={rep.SetsRemoved} scores+={rep.ScoresAdded} scores-={rep.ScoresRemoved} skippedMods={rep.ScoresSkippedMods}");
foreach (var (k, v) in rep.Linker.BytesByKind) Console.WriteLine($"{k}: {v / 1048576.0:F1} MB");
foreach (var l in rep.Log.Take(20)) Console.WriteLine(l);
