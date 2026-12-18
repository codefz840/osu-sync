namespace OsuSync.Core;

/// <summary>
/// activity.log: what the user sees in the activity list, kept <see cref="KeepDays"/> days so "where did this map go?" can be answered
/// after a restart. debug.log: everything, for troubleshooting, trimmed by size.
/// </summary>
public static class ActivityLog
{
    public const int KeepDays = 30;
    const long max_debug = 2 << 20;

    public static string Path(string dataDir) => System.IO.Path.Combine(dataDir, "activity.log");

    public static void Append(string dataDir, IEnumerable<string> events, IEnumerable<string> debug)
    {
        Directory.CreateDirectory(dataDir);
        string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        var lines = events.Select(e => $"{now}\t{e}").ToList();
        if (lines.Count > 0)
        {
            prune(dataDir);
            File.AppendAllLines(Path(dataDir), lines);
        }

        string dbg = System.IO.Path.Combine(dataDir, "debug.log");
        File.AppendAllLines(dbg, debug.Select(l => $"{DateTime.Now:yyyy-MM-dd} {l}"));
        if (new FileInfo(dbg).Length > max_debug)
        {
            var all = File.ReadAllLines(dbg);
            File.WriteAllLines(dbg, all.Skip(all.Length / 2));
        }
    }

    /// <summary>Newest first: (time, text).</summary>
    public static List<(DateTime At, string Text)> Recent(string dataDir, int max)
    {
        if (!File.Exists(Path(dataDir))) return new();
        return File.ReadLines(Path(dataDir)).Select(parse).Where(x => x != null).Select(x => x!.Value)
                   .Reverse().Take(max).ToList();
    }

    static (DateTime, string)? parse(string line)
    {
        int tab = line.IndexOf('\t');
        return tab > 0 && DateTime.TryParse(line[..tab], out var at) ? (at, line[(tab + 1)..]) : null;
    }

    static void prune(string dataDir)
    {
        string f = Path(dataDir);
        if (!File.Exists(f)) return;
        var first = File.ReadLines(f).Select(parse).FirstOrDefault(x => x != null);
        if (first == null || first.Value.Item1 >= DateTime.Now.AddDays(-KeepDays)) return;
        File.WriteAllLines(f, File.ReadLines(f).Where(l => parse(l) is { } x && x.Item1 >= DateTime.Now.AddDays(-KeepDays)).ToList());
    }
}
