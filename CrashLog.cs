using System.IO;
using System.Text.RegularExpressions;

namespace Jester;

/// <summary>What <c>crash.log</c> says of an unexpected error: where it came from and the error, never when.</summary>
internal static class CrashLog
{
    // How an older Jester began an entry: the time, then where the error came from.
    private static readonly Regex OldTime = new(@"^\[\d{4}-\d{2}-\d{2}T[^\]\r\n]*\] (?=\()", RegexOptions.Multiline);

    public static string DefaultPath => Path.Combine(AppPaths.DataDirectory, "crash.log");

    /// <summary>Adds an error at the end of the log.</summary>
    internal static void Append(string path, string source, Exception ex)
    {
        string folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        File.AppendAllText(path, $"({source})\n{ex}\n\n");
        OwnFiles.HideTimes(path, folder);
    }

    /// <summary>Takes the times out of a log an older Jester wrote.</summary>
    internal static void DropTimes(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;
            string text = File.ReadAllText(path);
            string without = OldTime.Replace(text, "");
            if (without.Length != text.Length)
                File.WriteAllText(path, without);
            OwnFiles.HideTimes(path);
        }
        catch
        {
            // The log is no reason not to start.
        }
    }
}
