using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicIsland;

public sealed record CalendarLink(string Name, string EncryptedLink);

/// <summary>User settings in %APPDATA%\DynamicIsland. API keys are encrypted for this Windows user (DPAPI).</summary>
public sealed class Settings
{
    public string Provider { get; set; } = "claude";
    /// <summary>A second AI that answers beside the first, or empty.</summary>
    public string CompareWith { get; set; } = "";
    public string BarColour { get; set; } = "#000000";
    public string BarShape { get; set; } = "Pill";
    public string BarFinish { get; set; } = "Solid";
    public string Hotkey { get; set; } = Hotkeys.Default;
    public string SelectionHotkey { get; set; } = "Ctrl+Alt+S";
    public string ScreenshotHotkey { get; set; } = "Ctrl+Alt+A";
    public Dictionary<string, string> Models { get; set; } = [];
    public Dictionary<string, string> EncryptedKeys { get; set; } = [];
    /// <summary>Anyone with a private calendar link can read the calendar, so links are encrypted like keys.</summary>
    public List<CalendarLink> Calendars { get; set; } = [];
    /// <summary>Minutes before an event; 0 is off.</summary>
    public int RemindBefore { get; set; } = 10;

    /// <summary>Looks once a day for a new version on GitHub.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>A new version is told once.</summary>
    public string ToldOfVersion { get; set; } = "";

    private static string Folder
    {
        get
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("ISLAND_SETTINGS") is { Length: > 0 } test) return test;
#endif
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DynamicIsland");
        }
    }

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try { return Parse(File.ReadAllText(FilePath)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>Parts that are missing or damaged go back to how they start, so they cannot stop the app from opening.</summary>
    public static Settings Parse(string json)
    {
        var (s, start) = (JsonSerializer.Deserialize<Settings>(json) ?? new(), new Settings());
        s.Provider ??= start.Provider;
        s.CompareWith ??= "";
        s.BarColour ??= start.BarColour;
        s.BarShape ??= start.BarShape;
        s.BarFinish ??= start.BarFinish;
        s.Hotkey ??= start.Hotkey;
        s.SelectionHotkey ??= start.SelectionHotkey;
        s.ScreenshotHotkey ??= start.ScreenshotHotkey;
        s.ToldOfVersion ??= "";
        s.Models = (s.Models ?? []).Where(m => m.Value is not null).ToDictionary();
        s.EncryptedKeys = (s.EncryptedKeys ?? []).Where(k => k.Value is not null).ToDictionary();
        s.Calendars = (s.Calendars ?? []).Where(c => c is { Name: not null, EncryptedLink: not null }).ToList();
        return s;
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FilePath, overwrite: true);
    }

    public string ModelFor(Ai.IChatProvider p) =>
        Models.TryGetValue(p.Id, out var m) && m.Length > 0 ? m : p.DefaultModel;

    public bool IsReady(Ai.IChatProvider p) => !p.NeedsKey || KeyFor(p.Id) is not null;

    public string? KeyFor(string provider)
    {
        return EncryptedKeys.TryGetValue(provider, out var stored) ? Decrypt(stored) : null;
    }

    public IReadOnlyList<string> CalendarLinks() => Calendars.Select(c => Decrypt(c.EncryptedLink)).OfType<string>().ToList();

    public static string Encrypt(string text) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));

    public static string? Decrypt(string stored)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }

    public void SetKey(string provider, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) EncryptedKeys.Remove(provider);
        else EncryptedKeys[provider] = Encrypt(key.Trim());
    }
}
