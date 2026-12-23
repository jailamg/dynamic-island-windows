using System.Runtime.InteropServices;

// Windows functions come from Windows itself, never from a file someone placed beside the exe.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace DynamicIsland;

public static class Hotkeys
{
    public const string Default = "Ctrl+Alt+D", Off = "Off";
    private const uint Alt = 1, Ctrl = 2, Shift = 4, NoRepeat = 0x4000;

    public static IReadOnlyDictionary<string, (uint Modifiers, uint Key)> All { get; } = new Dictionary<string, (uint, uint)>
    {
        ["Ctrl+Alt+D"] = (Ctrl | Alt | NoRepeat, 0x44),
        ["Ctrl+Alt+I"] = (Ctrl | Alt | NoRepeat, 0x49),
        ["Ctrl+Shift+Space"] = (Ctrl | Shift | NoRepeat, 0x20),
        ["Alt+Space"] = (Alt | NoRepeat, 0x20),
        ["Ctrl+Alt+S"] = (Ctrl | Alt | NoRepeat, 0x53),
        ["Ctrl+Alt+A"] = (Ctrl | Alt | NoRepeat, 0x41),
        ["Ctrl+Alt+Q"] = (Ctrl | Alt | NoRepeat, 0x51),
        ["Ctrl+Alt+X"] = (Ctrl | Alt | NoRepeat, 0x58),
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

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte key, byte scan, uint flags, nuint extra);

    [LibraryImport("user32.dll")]
    public static partial uint GetClipboardSequenceNumber();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    public static void PlaceWindow(nint hwnd, int x, int y, int width, int height) => SetWindowPos(hwnd, -1, x, y, width, height, 0);

    /// <summary>Shift, Ctrl, Alt or a Windows key is held.</summary>
    public static bool ModifierKeyDown() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(k => GetAsyncKeyState(k) < 0);

    /// <summary>Copies in nearly every app. Unlike Ctrl+C, it cannot stop a command running in a terminal.</summary>
    public static void SendCtrlInsert()
    {
        const byte ctrl = 0x11, insert = 0x2D;
        const uint extended = 1, up = 2;
        keybd_event(ctrl, 0, 0, 0);
        keybd_event(insert, 0, extended, 0);
        keybd_event(insert, 0, extended | up, 0);
        keybd_event(ctrl, 0, up, 0);
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    /// <summary>A dark title bar, where Windows supports it.</summary>
    public static void DarkTitleBar(nint hwnd)
    {
        var on = 1;
        _ = DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    /// <summary>Keeps the island out of Alt+Tab.</summary>
    public static void HideFromAltTab(nint hwnd) =>
        SetWindowLongPtr(hwnd, ExStyle, GetWindowLongPtr(hwnd, ExStyle) | ToolWindow);

    /// <summary>True while a game, video or presentation fills the screen.</summary>
    public static bool FullScreenAppRunning() =>
        SHQueryUserNotificationState(out var state) == 0 && state is (2 or 3 or 4);
}
