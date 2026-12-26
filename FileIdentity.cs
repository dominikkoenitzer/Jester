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
    /// back to itself throws <see cref="LinkCycleException"/>.</summary>
    public static string Target(string path)
    {
        string current = Path.GetFullPath(path);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var info = new FileInfo(current);
            // Most files are no reparse point at all, which their attributes tell without opening them.
            if (info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return current;
            string? link;
            // A target that cannot be reached is where the save goes, and fails, not a circle.
            try { link = info.LinkTarget; }
            catch { return current; }
            if (link is null)
                return current;
            if (!seen.Add(current) || seen.Count > MaxLinks)
                throw new LinkCycleException();
            current = Path.GetFullPath(link, Path.GetDirectoryName(current)!);
        }
    }

    // Windows follows no more links than this in one path either.
    private const int MaxLinks = 63;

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
