using System.Runtime.InteropServices;

namespace DynamicIsland;

public static class Hotkeys
{
    public const string Default = "Ctrl+Alt+D";
    private const uint Alt = 1, Ctrl = 2, Shift = 4, NoRepeat = 0x4000;

    public static IReadOnlyDictionary<string, (uint Modifiers, uint Key)> All { get; } = new Dictionary<string, (uint, uint)>
    {
        ["Ctrl+Alt+D"] = (Ctrl | Alt | NoRepeat, 0x44),
        ["Ctrl+Alt+I"] = (Ctrl | Alt | NoRepeat, 0x49),
        ["Ctrl+Shift+Space"] = (Ctrl | Shift | NoRepeat, 0x20),
        ["Alt+Space"] = (Alt | NoRepeat, 0x20),
    };
}

internal static partial class Native
{
    public const int WmHotkey = 0x0312;
    private const int ExStyle = -20, ToolWindow = 0x80;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(nint hwnd, int id);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    /// <summary>Keeps the island out of Alt+Tab.</summary>
    public static void HideFromAltTab(nint hwnd) =>
        SetWindowLongPtr(hwnd, ExStyle, GetWindowLongPtr(hwnd, ExStyle) | ToolWindow);

    /// <summary>True while a game, video or presentation fills the screen.</summary>
    public static bool FullScreenAppRunning() =>
        SHQueryUserNotificationState(out var state) == 0 && state is (2 or 3 or 4);
}
