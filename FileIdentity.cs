using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Jester;

/// <summary>
/// Tells whether two paths name the same file, by the volume and file number Windows gives an
/// open handle: a short 8.3 name, a mapped drive and its network path are one file, while two
/// names that differ only in capitals are two files in a folder that tells them apart.
/// </summary>
internal static class FileIdentity
{
    // A share that does not answer is not waited for; its paths are compared as text instead.
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(500);

    /// <summary>The identity of each path, looked up side by side, or null for a file that is
    /// missing, cannot be opened or did not answer in time.</summary>
    public static (ulong Volume, ulong File)?[] Of(IReadOnlyList<string> paths)
    {
        var lookups = paths.Select(path => Task.Run(() => Read(path))).ToArray();
        Task.WaitAll(lookups, Patience);
        return lookups.Select(lookup => lookup.IsCompletedSuccessfully ? lookup.Result : null).ToArray();
    }

    /// <summary>Whether two paths are one file: by identity when both are known, by the path when not.</summary>
    public static bool Same(string a, (ulong Volume, ulong File)? idA, string b, (ulong Volume, ulong File)? idB) =>
        idA is not null && idB is not null
            ? idA == idB
            : string.Equals(FullPath(a), FullPath(b), StringComparison.OrdinalIgnoreCase);

    private static string FullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    /// <summary>The file a path names in the end: the last target of a symbolic link, else the full path,
    /// also for a reparse point that is no link, like a placeholder of a cloud folder. A link that leads
    /// back to itself throws <see cref="LinkCycleException"/>; a link whose file the system opens but that
    /// cannot be named for sure throws <see cref="LinkUnresolvedException"/>.</summary>
    public static string Target(string path)
    {
        string full = Path.GetFullPath(path);
        string current = full;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var info = new FileInfo(current);
            // Most files are no reparse point at all, which their attributes tell without opening them.
            if (info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                break;
            string? link;
            // A target that cannot be reached is where the save goes, and fails, not a circle.
            try { link = info.LinkTarget; }
            catch { break; }
            if (link is null)
                break;
            if (!seen.Add(current) || seen.Count > MaxLinks)
                throw new LinkCycleException();
            link = Qualified(link);
            // The system follows a relative link from the folder a folder link leads to, but from a junction's own place.
            current = Path.IsPathFullyQualified(link) ? Path.GetFullPath(link)
                : Path.GetFullPath(link, RealFolder(Path.GetDirectoryName(current)!, keepJunctions: true));
        }
        // A path without a link stays as it was written, so a mapped drive keeps its letter.
        if (seen.Count == 0)
            return current;
        // Looked up on this thread, as the links were: a look that runs within a patience of its own waits for no other.
        var opened = Read(full);
        return Settle(current, opened, opened is null ? null : Read(current), () => FinalPath(full)) ?? throw new LinkUnresolvedException();
    }

    /// <summary>The file a path through a link names, once the file the system opens by it is known: the answer
    /// worked out from the links when that is the same file or cannot be told, else the path Windows gives the
    /// open file, or null when there is none.</summary>
    internal static string? Settle(string answer, (ulong Volume, ulong File)? opened, (ulong Volume, ulong File)? answered, Func<string?> finalPath) =>
        opened is null || opened == answered ? answer : finalPath();

    // Windows follows no more links than this in one path either.
    private const int MaxLinks = 63;

    /// <summary>The folder with each link in it replaced by where it leads, from the top down, as the system walks it; as
    /// written when that fails. Windows says that a folder link is there also when the folder it leads to is not, so
    /// whether a folder or its drive is there is asked of this one. With <paramref name="keepJunctions"/> a junction stays as
    /// written, as it does in the name the system follows a relative link from.</summary>
    internal static string RealFolder(string folder, bool keepJunctions = false)
    {
        try
        {
            string real = Path.GetPathRoot(folder)!;
            var parts = new Stack<string>(Parts(folder[real.Length..]).Reverse());
            int hops = 0;
            while (parts.TryPop(out string? part))
            {
                if (part == ".")
                    continue;
                if (part == "..")
                {
                    real = Path.GetDirectoryName(real) ?? real;
                    continue;
                }
                string next = Path.Combine(real, part);
                string? link = new DirectoryInfo(next).LinkTarget is { } target ? Qualified(target) : null;
                if (link is null || keepJunctions && IsJunction(next))
                {
                    real = next;
                    continue;
                }
                if (++hops > MaxLinks)
                    throw new LinkCycleException();
                if (Path.IsPathFullyQualified(link))
                {
                    link = Path.GetFullPath(link);
                    real = Path.GetPathRoot(link)!;
                    link = link[real.Length..];
                }
                else if (Path.GetPathRoot(link) is { Length: 1 })
                {
                    // Written from the root of a drive without naming one: the drive the link is on.
                    real = Path.GetPathRoot(real)!;
                }
                foreach (string linked in Parts(link).Reverse())
                    parts.Push(linked);
            }
            return real;
        }
        catch (LinkCycleException)
        {
            throw;
        }
        catch
        {
            return folder;
        }
    }

    /// <summary>A link's target as a path: a folder that is a mounted disk leads to the volume itself, which .NET
    /// names without the \\?\ in front.</summary>
    internal static string Qualified(string link) =>
        link.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) ? @"\\?\" + link : link;

    // A junction or a mounted disk; .NET gives the target of these and of a folder link alike.
    private static bool IsJunction(string folder)
    {
        using var find = FindFirstFileW(folder, out var found);
        return !find.IsInvalid && (found.Attributes & (uint)FileAttributes.ReparsePoint) != 0 && found.ReparseTag == MountPointTag;
    }

    private static string[] Parts(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

    // The path Windows gives the open file; null when it gives none.
    private static string? FinalPath(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new char[32768];
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            return length == 0 || length >= buffer.Length ? null : WithoutPrefix(new string(buffer, 0, (int)length));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A final path without its \\?\ prefix, unless Windows would then trim a name that ends in a dot or
    /// a space, which would be another file.</summary>
    internal static string WithoutPrefix(string final)
    {
        string plain = final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + final[8..]
            : final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..]
            : final;
        return Path.GetFullPath(plain) == plain ? plain : final;
    }

    /// <summary>How many names the file has, or null when that cannot be told.</summary>
    public static uint? Names(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var info) ? info.NumberOfLinks : null;
        }
        catch
        {
            return null;
        }
    }

    private static (ulong Volume, ulong File)? Read(string path)
    {
        try { return WindowsIdentity(path); }
        catch { return null; }
    }

    private static (ulong Volume, ulong File)? WindowsIdentity(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandle(handle, out var info))
            return null;
        ulong file = (ulong)info.FileIndexHigh << 32 | info.FileIndexLow;
        // A file system that gives every file the number 0 cannot tell files apart this way.
        return file != 0 ? (info.VolumeSerialNumber, file) : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    private const uint MountPointTag = 0xA0000003;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern FindHandle FindFirstFileW(string path, out FindData found);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr find);

    private sealed class FindHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public uint CreationTimeLow, CreationTimeHigh;
        public uint LastAccessTimeLow, LastAccessTimeHigh;
        public uint LastWriteTimeLow, LastWriteTimeHigh;
        public uint FileSizeHigh, FileSizeLow;
        public uint ReparseTag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string ShortName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow, CreationTimeHigh;
        public uint LastAccessTimeLow, LastAccessTimeHigh;
        public uint LastWriteTimeLow, LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }
}
