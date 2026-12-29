using System.IO;

namespace Jester;

/// <summary>What <c>crash.log</c> says of an unexpected error.</summary>
internal static class CrashLog
{
    public static string DefaultPath => Path.Combine(AppPaths.DataDirectory, "crash.log");

    /// <summary>Adds an error at the end of the log.</summary>
    internal static void Append(string path, string source, Exception ex)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, $"[{DateTime.Now:O}] ({source})\n{ex}\n\n");
    }

    /// <summary>Takes the times out of a log an older Jester wrote.</summary>
    internal static void DropTimes(string path)
    {
    }
}
