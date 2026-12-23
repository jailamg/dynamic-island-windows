using Microsoft.Win32;

namespace DynamicIsland;

/// <summary>Opens the app when the user signs in to Windows, through the user's own list of startup apps. Needs no administrator.</summary>
public static class Startup
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    /// <summary>Where Windows keeps what was turned off in Task Manager or in its settings. An odd first byte is off.</summary>
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
#if DEBUG
    private const string Name = "DynamicIsland.Debug";
#else
    private const string Name = "DynamicIsland";
#endif

    /// <summary>In quotes: without them, Windows could start another program whose path begins the same.</summary>
    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsOn
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(Run);
            using var approved = Registry.CurrentUser.OpenSubKey(Approved);
            return string.Equals(run?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase)
                && !(approved?.GetValue(Name) is byte[] { Length: > 0 } state && state[0] % 2 == 1);
        }
    }

    /// <summary>Throws when Windows does not allow it.</summary>
    public static void Set(bool on)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        if (on) run.SetValue(Name, Command); else run.DeleteValue(Name, throwOnMissingValue: false);
        using var approved = Registry.CurrentUser.OpenSubKey(Approved, writable: true);
        approved?.DeleteValue(Name, throwOnMissingValue: false);
    }
}
