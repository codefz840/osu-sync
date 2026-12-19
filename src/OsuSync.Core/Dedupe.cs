using System.Security.Cryptography;
using osu.Game.Models;

namespace OsuSync.Core;

/// <summary>
/// Finds files in stable's own Songs folders and its Skins whose content lazer already stores, and replaces them with links to lazer's copy.
/// .osu files are left alone: stable's editor may rewrite them in place, and these folders aren't covered by the tool's edit detection.
/// Skin files are edited in place too, so they are only taken where a reflink works (an in-place edit then splits the copies).
/// </summary>
public static class Dedupe
{
    public record Candidate(string StablePath, string LazerBlob, long Size, bool Skin = false);

    public static List<Candidate> Scan(SyncPaths p, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var st = SyncState.Load(p.StatePath);
        var ours = st.LazerSetsInStable.Values.Select(x => x.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);

        HashSet<string> lazerHashes;
        using (var lz = LazerSnapshot.Open(p.LazerDir, p.DataDir))
            lazerHashes = lz.Realm.All<RealmFile>().ToList().Select(f => f.Hash).ToHashSet();

        var songs = Directory.EnumerateDirectories(p.Songs)
                             .Where(d => !ours.Contains(Path.GetFileName(d)))
                             .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                             .Where(f => !f.EndsWith(".osu", StringComparison.OrdinalIgnoreCase))
                             .Select(f => (Path: f, Skin: false));
        var skins = Directory.Exists(p.Skins) && SyncEngine.CanLink(p.LazerDir, p.StableDir, reflinkOnly: true)
            ? Directory.EnumerateFiles(p.Skins, "*", SearchOption.AllDirectories).Select(f => (Path: f, Skin: true))
            : [];
        var files = songs.Concat(skins)
                         .Where(f => new FileInfo(f.Path).Length >= 4096) // under a block linking saves nothing (btrfs even keeps such files inline, unshareable)
                         .ToList();

        var result = new List<Candidate>();
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((i, files.Count));
            string hash;
            var (path, skin) = files[i];
            using (var fs = File.OpenRead(path)) hash = Convert.ToHexStringLower(SHA256.HashData(fs));
            if (!lazerHashes.Contains(hash)) continue;

            string blob = LazerSnapshot.BlobPath(p.LazerDir, hash);
            if (File.Exists(blob) && !Linker.Shares(blob, path) && Linker.LinkCount(blob) < Linker.MaxLinks)
                result.Add(new Candidate(path, blob, new FileInfo(path).Length, skin));
        }
        progress?.Report((files.Count, files.Count));
        return result;
    }

    /// <summary>Swaps each file for a link to lazer's identical copy. The link is made beside it first, then renamed over it, so a file never goes missing.</summary>
    public static long Apply(SyncPaths p, IEnumerable<Candidate> candidates)
    {
        long saved = Swap(new Linker(), candidates);
        var st = SyncState.Load(p.StatePath);
        st.SavedBytes += saved;
        st.Save(p.StatePath);
        return saved;
    }

    public static long Swap(Linker linker, IEnumerable<Candidate> candidates)
    {
        long saved = 0;
        foreach (var c in candidates)
        {
            string tmp = c.StablePath + ".osusync-tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            if (linker.Link(c.LazerBlob, tmp, allowHardlink: !c.Skin) == LinkKind.Copy)
            {
                File.Delete(tmp); // no space saved by a copy
                continue;
            }
            File.Move(tmp, c.StablePath, overwrite: true);
            saved += c.Size;
        }
        return saved;
    }
}
