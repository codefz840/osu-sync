using osu.Game.Collections;
using osu.Game.Database;
using OsuSync.Core.Stable;

namespace OsuSync.Core;

/// <summary>Merge outcome for one collection name. A side is deleted only when it ends up empty and the tool created it.</summary>
public record MergedCollection(HashSet<string> Lazer, HashSet<string> Stable, bool DeleteInLazer, bool DeleteInStable);

public class CollectionResult
{
    public readonly Dictionary<string, MergedCollection> ByName = new();
    public bool LazerChanged, StableChanged;
    /// <summary>Collections each side gains, and existing ones whose maps change, for the user.</summary>
    public int LazerNew, LazerUpdated, StableNew, StableUpdated;
    /// <summary>Collections that change on either side.</summary>
    public int Changed;
}

/// <summary>Merges same-named collections across both games. Only run when both are closed (each side is written).</summary>
public static class CollectionSync
{
    public static CollectionResult Merge(SyncState st, IEnumerable<(string Name, IEnumerable<string> Md5s)> lazer, IReadOnlyList<StableCollection> stable)
    {
        var l = new Dictionary<string, HashSet<string>>();
        foreach (var (name, md5s) in lazer) l.TryAdd(name, md5s.ToHashSet());
        var s = new Dictionary<string, HashSet<string>>();
        foreach (var c in stable.Where(c => c.Name != null)) s.TryAdd(c.Name!, c.Md5s.OfType<string>().Where(m => m != "").ToHashSet());

        var result = new CollectionResult();
        foreach (string name in l.Keys.Union(s.Keys).ToList())
        {
            if (!st.Collections.TryGetValue(name, out var cs)) st.Collections[name] = cs = new CollectionState();
            bool inL = l.TryGetValue(name, out var curL), inS = s.TryGetValue(name, out var curS);
            curL ??= new();
            curS ??= new();

            var (newL, newS) = CollectionMerge.Merge(cs, curL, curS);
            if (!inL && newL.Count > 0) cs.CreatedInLazer = true;
            if (!inS && newS.Count > 0) cs.CreatedInStable = true;

            var m = new MergedCollection(newL, newS, inL && newL.Count == 0 && cs.CreatedInLazer, inS && newS.Count == 0 && cs.CreatedInStable);
            result.ByName[name] = m;
            if (!inL && newL.Count > 0) result.LazerNew++;
            else if (inL && !newL.SetEquals(curL)) result.LazerUpdated++;
            if (!inS && newS.Count > 0) result.StableNew++;
            else if (inS && !newS.SetEquals(curS)) result.StableUpdated++;
            bool lc = !newL.SetEquals(curL) || m.DeleteInLazer, sc = !newS.SetEquals(curS) || m.DeleteInStable;
            result.LazerChanged |= lc;
            result.StableChanged |= sc;
            if (lc || sc) result.Changed++;
        }

        // Collections gone from both games need no state.
        foreach (string name in st.Collections.Keys.Except(result.ByName.Keys).ToList()) st.Collections.Remove(name);
        return result;
    }

    public static void WriteLazer(RealmAccess realm, CollectionResult res) => realm.Write(r =>
    {
        foreach (var (name, m) in res.ByName)
        {
            var col = r.All<BeatmapCollection>().FirstOrDefault(c => c.Name == name);
            if (m.DeleteInLazer)
            {
                if (col != null) r.Remove(col);
                continue;
            }

            if (col == null)
            {
                if (m.Lazer.Count == 0) continue;
                col = r.Add(new BeatmapCollection(name));
            }

            if (setInOrder(col.BeatmapMD5Hashes, m.Lazer)) col.LastModified = DateTimeOffset.UtcNow;
        }
    });

    public static void WriteStable(string path, int version, List<StableCollection> stable, CollectionResult res, Trash trash)
    {
        foreach (var (name, m) in res.ByName)
        {
            var col = stable.FirstOrDefault(c => c.Name == name);
            if (m.DeleteInStable)
            {
                if (col != null) stable.Remove(col);
                continue;
            }

            if (col == null)
            {
                if (m.Stable.Count == 0) continue;
                stable.Add(col = new StableCollection { Name = name });
            }

            var md5s = col.Md5s.OfType<string>().Where(x => x != "").ToList();
            setInOrder(md5s, m.Stable);
            col.Md5s = md5s.Cast<string?>().ToList();
        }

        if (File.Exists(path)) trash.Backup(path);
        CollectionDb.Write(path, version, stable);
    }

    /// <summary>Makes list hold exactly want: keeps existing order, appends new entries. Returns whether anything changed.</summary>
    static bool setInOrder(IList<string> list, HashSet<string> want)
    {
        bool changed = false;
        for (int i = list.Count - 1; i >= 0; i--)
            if (!want.Contains(list[i])) { list.RemoveAt(i); changed = true; }
        var have = list.ToHashSet();
        foreach (string x in want.Order())
            if (have.Add(x)) { list.Add(x); changed = true; }
        return changed;
    }
}
