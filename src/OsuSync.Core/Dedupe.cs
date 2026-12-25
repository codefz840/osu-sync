using System.Diagnostics;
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
    /// <param name="Modified">The file's write time (UTC) when it was compared: changed since, it is left alone.</param>
    public record Candidate(string StablePath, string LazerBlob, long Size, DateTime Modified, bool Skin = false);

    /// <param name="Share">Part of the work done, 0 to 1 (by bytes while scanning, as reading is what takes the time).</param>
    public record struct Step(int Done, int Total, double Share);

    static Action<int, double> reporter(IProgress<Step>? progress, int total)
    {
        var since = Stopwatch.StartNew();
        return (done, share) =>
        {
            if (since.ElapsedMilliseconds < 200) return; // there can be 100,000 files
            since.Restart();
            progress?.Report(new Step(done, total, share));
        };
    }

    public static List<Candidate> Scan(SyncPaths p, IProgress<Step>? progress = null, CancellationToken ct = default)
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
                         .Select(f => (f.Path, f.Skin, Info: new FileInfo(f.Path)))
                         .Where(f => f.Info.Exists && f.Info.Length >= 4096) // under a block linking saves nothing (btrfs even keeps such files inline, unshareable)
                         .ToList();

        var result = new List<Candidate>();
        var report = reporter(progress, files.Count);
        long read = 0, all = files.Sum(f => f.Info.Length);
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (path, skin, info) = files[i];
            report(i, read / (double)all);
            read += info.Length;
            string hash;
            try
            {
                using var fs = File.OpenRead(path);
                hash = Convert.ToHexStringLower(SHA256.HashData(fs));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } // deleted meanwhile, or locked by the game
            if (!lazerHashes.Contains(hash)) continue;

            string blob = LazerSnapshot.BlobPath(p.LazerDir, hash);
            if (File.Exists(blob) && !Linker.Shares(blob, path) && Linker.LinkCount(blob) < Linker.MaxLinks)
                result.Add(new Candidate(path, blob, info.Length, info.LastWriteTimeUtc, skin));
        }
        return result;
    }

    /// <summary>
    /// Swaps each file for a link to lazer's identical copy. The link is made beside it first, then renamed over it, so a file never goes missing.
    /// Cancelling stops between two files; Done is how many candidates were dealt with, the rest can be passed in again.
    /// </summary>
    public static (long Saved, int Done) Apply(SyncPaths p, IReadOnlyList<Candidate> candidates, IProgress<Step>? progress = null, CancellationToken ct = default)
    {
        var result = Swap(new Linker(), candidates, progress, ct);
        var st = SyncState.Load(p.StatePath);
        st.SavedBytes += result.Saved;
        st.Save(p.StatePath);
        return result;
    }

    public static (long Saved, int Done) Swap(Linker linker, IReadOnlyList<Candidate> candidates, IProgress<Step>? progress = null, CancellationToken ct = default)
    {
        long saved = 0;
        var report = reporter(progress, candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (ct.IsCancellationRequested) return (saved, i);
            report(i, i / (double)candidates.Count);
            var c = candidates[i];
            // The user may confirm (or resume) long after the scan: a file edited or deleted since must not be overwritten or brought back.
            if (new FileInfo(c.StablePath) is not { Exists: true } now || now.Length != c.Size || now.LastWriteTimeUtc != c.Modified || !File.Exists(c.LazerBlob)) continue;
            string tmp = c.StablePath + ".osusync-tmp";
            try
            {
                File.Delete(tmp);
                if (linker.Link(c.LazerBlob, tmp, allowHardlink: !c.Skin) == LinkKind.Copy) continue; // no space saved by a copy
                File.Move(tmp, c.StablePath, overwrite: true);
                saved += c.Size;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // e.g. in use by the running game: it keeps its own copy
            finally { File.Delete(tmp); }
        }
        return (saved, candidates.Count);
    }
}
