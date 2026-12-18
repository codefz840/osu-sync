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

        if (allowHardlink && !hardlinkFailed)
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
