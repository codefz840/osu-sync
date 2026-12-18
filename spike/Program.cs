using System.Diagnostics;
using OsuSync.Core;

// Manual e2e harness. Usage: spike <lazerDir> <stableDir> <dataDir> [lazerRunning] [stableRunning]
var p = new SyncPaths(args[0], args[1], args[2]);
var sw = Stopwatch.StartNew();
var rep = new SyncEngine(p).Run(args.Length > 3 && bool.Parse(args[3]), args.Length > 4 && bool.Parse(args[4]));
Console.WriteLine($"{sw.ElapsedMilliseconds}ms");
Console.WriteLine($"L→S: linked={rep.SetsLinked} fed={rep.SetsFed} removed={rep.SetsRemoved} scores+={rep.ScoresAdded} scores-={rep.ScoresRemoved} skippedMods={rep.ScoresSkippedMods} change={rep.ChangeSummary()}");
Console.WriteLine($"S→L: imported={rep.SetsImported} deleted={rep.SetsDeletedInLazer} scores+={rep.ScoresImported} collections={rep.CollectionsChanged}");
foreach (var (k, v) in rep.Linker.BytesByKind) Console.WriteLine($"{k}: {v / 1048576.0:F1} MB");
foreach (var l in rep.Events.Take(15)) Console.WriteLine("EVENT " + l);
