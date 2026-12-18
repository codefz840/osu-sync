using System.Runtime.InteropServices;

namespace OsuSync.Core;

public enum LinkKind { Reflink, Hardlink, Copy }

/// <summary>
/// Places a file at dst sharing src's data when the filesystem allows: reflink (CoW, safe) > hardlink > copy.
/// One instance per sync run: it remembers what the destination filesystem refused so it doesn't retry per file.
/// </summary>
public class Linker
{
    bool reflinkFailed = !OperatingSystem.IsLinux(); // shortcut: no ReFS block clone on Windows; add it if anyone runs osu on ReFS
    bool hardlinkFailed;

    public readonly Dictionary<LinkKind, long> BytesByKind = new() { [LinkKind.Reflink] = 0, [LinkKind.Hardlink] = 0, [LinkKind.Copy] = 0 };

    /// <param name="allowHardlink">false for files a game may edit in place (.osu): a hardlink would let one game corrupt the other's copy.</param>
    public LinkKind Link(string src, string dst, bool allowHardlink = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        long size = new FileInfo(src).Length;
        var kind = place(src, dst, allowHardlink);
        BytesByKind[kind] += size;
        return kind;
    }

    LinkKind place(string src, string dst, bool allowHardlink)
    {
        if (!reflinkFailed)
        {
            if (tryReflink(src, dst)) return LinkKind.Reflink;
            reflinkFailed = true;
        }

        if (allowHardlink && !hardlinkFailed && LinkCount(src) < MaxLinks)
        {
            if (tryHardlink(src, dst)) return LinkKind.Hardlink;
            // Only give up on hardlinks for filesystem-wide reasons; e.g. NTFS's 1024-links-per-file limit
            // (shared hitsound blobs hit it) must only make that one file a copy.
            hardlinkFailed = Marshal.GetLastPInvokeError() is EXDEV or EPERM or ENOTSUP or ENOSYS
                or ERROR_INVALID_FUNCTION or ERROR_NOT_SAME_DEVICE or ERROR_NOT_SUPPORTED;
        }

        File.Copy(src, dst);
        return LinkKind.Copy;
    }

    static bool tryHardlink(string src, string dst) => OperatingSystem.IsWindows()
        ? CreateHardLinkW(dst, src, IntPtr.Zero)
        : link(src, dst) == 0;

    static bool tryReflink(string src, string dst)
    {
        using var s = File.OpenHandle(src, FileMode.Open, FileAccess.Read);
        bool ok;
        using (var d = File.OpenHandle(dst, FileMode.CreateNew, FileAccess.Write))
            ok = ioctl((int)d.DangerousGetHandle(), FICLONE, (int)s.DangerousGetHandle()) == 0;
        if (!ok) File.Delete(dst);
        return ok;
    }

    /// <summary>
    /// Windows refuses to create more than 1024 hardlinks to one NTFS file (ntfs-3g allows ~8000, which Windows then sees).
    /// Shared blobs like blank hitsounds reach that, so past this they get copied (they're tiny).
    /// </summary>
    public const int MaxLinks = 1000;

    /// <summary>Whether two paths are the same file on disk (already hardlinked).</summary>
    public static bool SameFile(string a, string b) => fileInfo(a).Id == fileInfo(b).Id;

    public static long LinkCount(string path) => fileInfo(path).Links;

    static ((ulong, ulong) Id, long Links) fileInfo(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var info = new byte[52]; // BY_HANDLE_FILE_INFORMATION
            if (!GetFileInformationByHandle(h, info)) throw new IOException($"cannot stat {path}");
            return ((BitConverter.ToUInt32(info, 28), (ulong)BitConverter.ToUInt32(info, 44) << 32 | BitConverter.ToUInt32(info, 48)),
                BitConverter.ToUInt32(info, 40));
        }

        var buf = new byte[256]; // struct stat: st_dev, st_ino lead everywhere; st_nlink is 8 bytes at 16 on x86_64, 4 bytes at 20 on arm64
        if (stat(path, buf) != 0) throw new IOException($"cannot stat {path}");
        long links = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? BitConverter.ToUInt32(buf, 20) : (long)BitConverter.ToUInt64(buf, 16);
        return ((BitConverter.ToUInt64(buf, 0), BitConverter.ToUInt64(buf, 8)), links);
    }

    [DllImport("libc", SetLastError = true)]
    static extern int stat(string path, byte[] buf);

    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] info);

    const ulong FICLONE = 0x40049409;
    const int EPERM = 1, EXDEV = 18, ENOSYS = 38, ENOTSUP = 95; // Linux errno
    const int ERROR_INVALID_FUNCTION = 1, ERROR_NOT_SAME_DEVICE = 17, ERROR_NOT_SUPPORTED = 50; // Win32

    [DllImport("libc", SetLastError = true)]
    static extern int ioctl(int fd, ulong request, int srcFd);

    [DllImport("libc", SetLastError = true)]
    static extern int link(string oldpath, string newpath);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
