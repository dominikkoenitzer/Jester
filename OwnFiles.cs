using Microsoft.Win32.SafeHandles;

namespace Jester;

/// <summary>The file times of what Jester keeps for itself, which would say when someone used it.</summary>
internal static class OwnFiles
{
    /// <summary>The one time every own file and folder shows.</summary>
    public static readonly DateTime Fixed = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Gives each file or folder the fixed time; one that is missing or held keeps its own.</summary>
    public static void HideTimes(params string[] paths)
    {
    }

    /// <summary>As the other, for a file this window holds open.</summary>
    public static void HideTimes(SafeFileHandle file)
    {
    }
}
