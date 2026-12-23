using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicIsland;

/// <summary>User settings in %APPDATA%\DynamicIsland. API keys are encrypted for this Windows user (DPAPI).</summary>
public sealed class Settings
{
    public string Provider { get; set; } = "claude";
    public string Hotkey { get; set; } = Hotkeys.Default;
    public string SelectionHotkey { get; set; } = "Ctrl+Alt+S";
    public string ScreenshotHotkey { get; set; } = "Ctrl+Alt+A";
    public Dictionary<string, string> Models { get; set; } = [];
    public Dictionary<string, string> EncryptedKeys { get; set; } = [];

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
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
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
        if (!EncryptedKeys.TryGetValue(provider, out var stored)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }

    public void SetKey(string provider, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) EncryptedKeys.Remove(provider);
        else EncryptedKeys[provider] = Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser));
    }
}
