using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

/// <summary>Gets the text selected in whatever app is in front, by asking that app to copy it.</summary>
public static class SelectedText
{
    /// <summary>Returns null if nothing was copied. The user's clipboard is put back afterwards.</summary>
    public static async Task<string?> CopyAsync()
    {
        // The shortcut's own keys must be up first, or the app would see Ctrl+Alt+Insert.
        for (var i = 0; Native.ModifierKeyDown(); i++)
        {
            if (i == 60) return null;
            await Task.Delay(25);
        }

        var before = await Retry(Snapshot);
        var number = Native.GetClipboardSequenceNumber();
        Native.SendCtrlInsert();
        for (var i = 0; i < 32 && Native.GetClipboardSequenceNumber() == number; i++) await Task.Delay(25);
        if (Native.GetClipboardSequenceNumber() == number) return null;

        await Task.Delay(60); // some apps write the clipboard in several steps
        var text = await Retry(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);
        await Retry(() => { Restore(before); return ""; });
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    public static void Restore(DataObject? before)
    {
        if (before is null) Clipboard.Clear(); else Clipboard.SetDataObject(before, copy: true);
    }

    /// <summary>A copy of what is on the clipboard now, or null if it is empty.</summary>
    public static DataObject? Snapshot()
    {
        if (Clipboard.GetDataObject() is not { } current) return null;
        var copy = new DataObject();
        var any = false;
        foreach (var format in current.GetFormats(autoConvert: false))
        {
            object? data;
            try { data = current.GetData(format, autoConvert: false); }
            catch (Exception e) when (e is COMException or OutOfMemoryException or NotSupportedException or IOException) { continue; }
            if (data is not (string or string[] or MemoryStream or BitmapSource)) continue;
            copy.SetData(format, data, autoConvert: true);
            any = true;
        }
        return any ? copy : null;
    }

    /// <summary>Another program may be holding the clipboard for a moment. Patient, because giving up could lose what the user had copied.</summary>
    public static async Task<T?> Retry<T>(Func<T?> work) where T : class
    {
        for (var i = 0; ; i++)
        {
            try { return work(); }
            catch (COMException) when (i < 40) { await Task.Delay(40); }
            catch (COMException) { return null; }
        }
    }
}
