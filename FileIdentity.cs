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
        string? answer;
        try { answer = Follow(full); }
        catch (LinkUnresolvedException) { answer = null; }
        // A path without a link stays as it was written, so a mapped drive keeps its letter.
        if (answer == full)
            return full;
        // Looked up on this thread, as the links were: a look that runs within a patience of its own waits for no other.
        var opened = Read(full);
        string? named = answer is not null ? Settle(answer, opened, opened is null ? null : Read(answer), () => FinalPath(full))
            : opened is not null ? FinalPath(full) : null;
        return named ?? throw new LinkUnresolvedException();
    }

    // The path at the end of the links, worked out one by one; the path itself when it is no link.
    private static string Follow(string full)
    {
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
            catch when (!info.Exists) { break; }
            catch { throw new LinkUnresolvedException(); }
            if (link is null)
                break;
            if (!seen.Add(current) || seen.Count > MaxLinks)
                throw new LinkCycleException();
            link = Qualified(link);
            current = Path.IsPathFullyQualified(link) ? Path.GetFullPath(link) : Path.GetFullPath(link, BaseFolder(Path.GetDirectoryName(current)!));
        }
        return current;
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
    /// whether a folder or its drive is there is asked of this one.</summary>
    internal static string RealFolder(string folder)
    {
        try
        {
            // The folder links first, as only the name with its junctions says where a relative one leads.
            return Walk(Walk(folder, keepJunctions: true, out _), keepJunctions: false, out _);
        }
        catch (Exception ex) when (ex is not (LinkCycleException or LinkUnresolvedException))
        {
            return folder;
        }
    }

    // The folder the system follows a relative link from; a look that fails tells nothing, so nothing is saved by it.
    private static string BaseFolder(string folder)
    {
        string name;
        bool unsure;
        try { name = Walk(folder, keepJunctions: true, out unsure); }
        catch (Exception ex) when (ex is not LinkCycleException) { throw new LinkUnresolvedException(); }
        return unsure ? throw new LinkUnresolvedException() : name;
    }

    /// <summary>Whether a path is on a share, by its root: a network path, also with \\?\ in front, or a mapped drive.</summary>
    internal static bool OnShare(string path)
    {
        string root = Path.GetPathRoot(path)!;
        return root.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
            || (root.StartsWith(@"\\", StringComparison.Ordinal) ? !root.StartsWith(@"\\?\", StringComparison.Ordinal)
                : new DriveInfo(root).DriveType == DriveType.Network);
    }

    private static string Walk(string folder, bool keepJunctions, out bool unsure)
    {
        int hops = 0;
        unsure = false;
        return Walk(folder, keepJunctions, inJunction: false, ref hops, ref unsure, out _);
    }

    // In the name the system goes by, a folder link gives way to where it leads. A junction stays as written, unless its own
    // target runs through a folder link. Unsure says that the name cannot be told: on a share the server follows the
    // junctions, by a name that is not known here, and a relative folder link in a junction's target moves the name differently.
    private static string Walk(string folder, bool keepJunctions, bool inJunction, ref int hops, ref bool unsure, out bool followed)
    {
        followed = false;
        string real = Path.GetPathRoot(folder)!;
        unsure |= OnShare(real);
        var parts = new Stack<string>(Parts(folder[real.Length..]).Reverse());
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
            if (link is null)
            {
                real = next;
                continue;
            }
            if (++hops > MaxLinks)
                throw new LinkCycleException();
            if (keepJunctions && IsJunction(ReparseTag(next)))
            {
                string through = Walk(Path.GetFullPath(link), true, inJunction: true, ref hops, ref unsure, out bool moved);
                real = moved ? through : next;
                followed |= moved;
                continue;
            }
            followed = true;
            unsure |= inJunction && !Path.IsPathFullyQualified(link);
            if (Path.IsPathFullyQualified(link))
            {
                link = Path.GetFullPath(link);
                real = Path.GetPathRoot(link)!;
                unsure |= OnShare(real);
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

    /// <summary>A link's target as a path: a folder that is a mounted disk leads to the volume itself, which .NET
    /// names without the \\?\ in front.</summary>
    internal static string Qualified(string link) =>
        link.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) ? @"\\?\" + link : link;

    /// <summary>Whether a reparse tag is that of a junction or a mounted disk, and not of a folder link. Any other tag, or
    /// none because the look failed, does not say how the system goes on.</summary>
    internal static bool IsJunction(uint? tag) => tag switch
    {
        MountPointTag => true,
        FolderLinkTag => false,
        _ => throw new LinkUnresolvedException(),
    };

    // .NET gives the target of a junction and of a folder link alike. Opening the folder itself needs no right to list the one it is in.
    private static uint? ReparseTag(string folder)
    {
        string path = folder.StartsWith(@"\\?\", StringComparison.Ordinal) ? folder
            : folder.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + folder[2..]
            : @"\\?\" + folder;
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open,
            BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        return !handle.IsInvalid && GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out var info, Marshal.SizeOf<AttributeTag>())
            ? info.ReparseTag
            : null;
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

    /// <summary>Whether no file is at the path; a folder there is no file. One that is there but may not be looked at is
    /// not missing, which <see cref="File.Exists(string)"/> would say of it.</summary>
    public static bool IsMissing(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.Directory); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch { return false; }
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
    private const uint FolderLinkTag = 0xA000000C;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileAttributeTagInfo = 9;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, FileMode mode,
        uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out AttributeTag information, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        public uint Attributes;
        public uint ReparseTag;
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
