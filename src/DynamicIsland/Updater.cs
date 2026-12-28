using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicIsland;

/// <summary>A newer version that can be downloaded.</summary>
public sealed record Update(Version Version, string Sha256, string Notes);

/// <summary>
/// New versions come from the releases of the repository of the app. Each has DynamicIsland.exe and latest.json
/// (app, version, sha256, notes), signed in latest.json.sig with a key that is not on GitHub (tools/release.ps1): whoever gets into
/// the account still cannot send out a version that this app takes. Nothing about the user or the PC is sent, and nothing is installed without a click.
///
/// A running exe must not be renamed or replaced: it still reads parts of itself from that path. So this copy starts the
/// new one from the temporary folder and closes; the new one waits for that, takes the place of the old file, and starts from there.
/// </summary>
public static class Updater
{
    public const string Repo = "jailamg/dynamic-island-windows", Page = $"https://github.com/{Repo}/releases/latest";
    private const string App = "DynamicIsland", Product = "Dynamic Island";
    /// <summary>The public half of the key: where it lies on the curve P-256, X and Y. It also signs Fluid Dock; the name in latest.json keeps the two apart.</summary>
    internal const string Maker = "IJ64a7SgFDwY3XVKCCKeUJi5HcafoVLIpm617YUuieiyEOCS8UDfZ0pQFfflyLZtvVpKtc9IpL9RQGLxS9o+zQ==";
    private const string Install = "--install";
    /// <summary>Told to the app when it starts again after an update.</summary>
    public const string Done = "--updated", NotDone = "--not-updated";

    private const long Largest = 600L << 20;

    /// <summary>No answer or no more data for this long is a failure; a slow download is not.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(45);
    private static readonly HttpClient Http = Client();
    private static readonly string Temporary = Path.Combine(Path.GetTempPath(), "DynamicIsland-update");

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1 << 20 }; // Patience instead; the limit is for latest.json, the exe is written to disk
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DynamicIsland");
        return http;
    }

    private static string? Test
    {
        get
        {
#if DEBUG
            return Environment.GetEnvironmentVariable("ISLAND_FEED");
#else
            return null;
#endif
        }
    }

    private static string Key
    {
        get
        {
#if DEBUG
            return Environment.GetEnvironmentVariable("ISLAND_KEY") ?? Maker;
#else
            return Maker;
#endif
        }
    }

    private static string Releases => Test ?? $"https://github.com/{Repo}/releases/";
    private static string FileOf(Version version, string name) => $"{Releases}download/v{version}/{name}";

    public static Version Current => typeof(Updater).Assembly.GetName().Version is { } v ? new(v.Major, v.Minor, Math.Max(0, v.Build)) : new(0, 0, 0);

    // ---- What Settings and the menu show; used on the thread of the windows only ----

    public static Update? Found { get; private set; }
    public static string Status { get; private set; } = "";
    public static bool Busy { get; private set; }
    public static event Action? Changed;

    private static void Say(string status, bool busy) { (Status, Busy) = (status, busy); Changed?.Invoke(); }

    /// <summary>Quiet: when it goes wrong nothing is said, because nobody asked.</summary>
    public static async Task CheckAsync(bool quiet)
    {
        if (Busy) return;
        var (before, known) = (Status, Found);
        Say("Looking for a new version…", true);
        try
        {
            Found = await LatestAsync();
            Say(quiet && Found is not null && Found == known ? before : Found is { } f ? $"Version {f.Version} is ready to download." : "This is the newest version.", false);
        }
        catch (InvalidDataException) { Found = null; Say("A new version was found, but it is not signed by the maker of Dynamic Island, so it is not offered.", false); }
        catch (Exception e) when (IsExpected(e)) { Say(quiet ? before : "Could not look for a new version. Check the internet connection and try again.", false); }
    }

    /// <summary>Downloads and checks it, then hands over to it. True when this copy has to close now.</summary>
    public static async Task<bool> InstallAsync()
    {
        if (Busy || Found is not { } update || Environment.ProcessPath is not { } here) return false;
        Say("Downloading…", true);
        try
        {
            await _cleaning; // that of the start must not take the new download with it
            if (!CanWriteBeside(here)) { Say($"Dynamic Island may not change files in {Path.GetDirectoryName(here)}. Move DynamicIsland.exe to a folder of your own, or download the new version yourself.", false); return false; }
            var file = await DownloadAsync(update, percent => Say($"Downloading… {percent}%", true));
            Say("Starting the new version…", true);
            Run(file, Install, here, Environment.ProcessId.ToString());
            return true;
        }
        catch (InvalidDataException) { Clean(); Say("The download was damaged, so it was not used. Nothing was changed.", false); }
        catch (Exception e) when (IsExpected(e))
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("ISLAND_TRACE") is { } trace) File.AppendAllText(trace + ".update", $"{e}\n");
#endif
            Clean();
            Say("The download did not finish. Nothing was changed.", false);
        }
        return false;
    }

    private static bool IsExpected(Exception e) =>
        e is HttpRequestException or IOException or OperationCanceledException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    // ---- From the internet ----

    private static async Task<Update?> LatestAsync()
    {
        var feed = $"{Releases}latest/download/latest.json";
        // GitHub's API knows a new release at once; the other address can be some minutes behind, but has no limit on use.
        if (Test is null)
            try
            {
                var name = JsonNode.Parse(await BytesAsync($"https://api.github.com/repos/{Repo}/releases/latest"))?["tag_name"]?.ToString();
                if (Version.TryParse(name?.TrimStart('v'), out var newest)) feed = FileOf(newest, "latest.json");
            }
            catch (Exception e) when (IsExpected(e)) { }
        var latest = await BytesAsync(feed);
        if (Read(System.Text.Encoding.UTF8.GetString(latest), Current) is not { } update) return null;
        byte[] signature = [];
        try { signature = await BytesAsync(feed + ".sig"); }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { } // not signed at all
        return IsSigned(latest, System.Text.Encoding.ASCII.GetString(signature), Key) ? update : throw new InvalidDataException();
    }

    /// <summary>The whole of latest.json is signed, and with the sum in it the exe too.</summary>
    internal static bool IsSigned(byte[] what, string signature, string key)
    {
        try
        {
            var q = Convert.FromBase64String(key);
            using var maker = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = q[..32], Y = q[32..] } });
            return maker.VerifyData(what, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
    }

    /// <summary>Null when it is not newer. Throws when it is not what it should be.</summary>
    internal static Update? Read(string json, Version current)
    {
        try
        {
            var latest = JsonNode.Parse(json);
            var sha = latest?["sha256"]?.ToString().ToLowerInvariant() ?? "";
            if (latest?["app"]?.ToString() != App || !Version.TryParse(latest?["version"]?.ToString(), out var version) || version.Build < 0 || version.Revision >= 0 || sha.Length != 64 || !sha.All(char.IsAsciiHexDigit)) throw new JsonException();
            return version > current ? new(version, sha, latest?["notes"]?.ToString().Trim() ?? "") : null;
        }
        catch (InvalidOperationException) { throw new JsonException(); } // JSON, but of another shape
    }

    private static async Task<byte[]> BytesAsync(string address)
    {
        using var stop = new CancellationTokenSource(Patience);
        return await Http.GetByteArrayAsync(address, stop.Token);
    }

    private static async Task<string> DownloadAsync(Update update, Action<int> progress)
    {
        Clean();
        Directory.CreateDirectory(Temporary);
        var file = Path.Combine(Temporary, $"DynamicIsland-{update.Version}.exe");
        using var stop = new CancellationTokenSource(Patience);
        using (var answer = await Http.GetAsync(FileOf(update.Version, "DynamicIsland.exe"), HttpCompletionOption.ResponseHeadersRead, stop.Token))
        {
            answer.EnsureSuccessStatusCode();
            var (total, done, last) = (answer.Content.Headers.ContentLength ?? 0, 0L, -1);
            await using var from = await answer.Content.ReadAsStreamAsync(stop.Token);
            await using var to = File.Create(file);
            var part = new byte[1 << 17];
            for (int n; (n = await from.ReadAsync(part, stop.Token)) > 0;)
            {
                stop.CancelAfter(Patience);
                await to.WriteAsync(part.AsMemory(0, n), stop.Token);
                if ((done += n) > Largest) throw new InvalidDataException();
                if (total > 0 && (int)(done * 100 / total) is var percent && percent != last) progress(last = percent);
            }
        }
        if (!await Task.Run(() => IsRight(file, update))) throw new InvalidDataException();
        return file;
    }

    private static bool IsRight(string file, Update update)
    {
        using (var read = File.OpenRead(file)) if (!Convert.ToHexString(SHA256.HashData(read)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
        var inside = FileVersionInfo.GetVersionInfo(file);
        return inside.ProductName == Product && new Version(inside.FileMajorPart, inside.FileMinorPart, inside.FileBuildPart) == update.Version;
    }

    // ---- On this PC ----

    private static bool CanWriteBeside(string exe)
    {
        try { using var _ = new FileStream(exe + ".try", FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void Run(string exe, params string[] arguments) =>
        Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose();

    /// <summary>In the new copy in the temporary folder. True when it was started for this, and has to close now.</summary>
    public static async Task<bool> TakePlaceAsync(string[] arguments)
    {
        if (arguments is not [Install, var target, var process]) return false;
        if (!File.Exists(target) || FileVersionInfo.GetVersionInfo(target).ProductName != Product || !int.TryParse(process, out var id)) return true;
        await Task.Run(() =>
        {
            try { using var old = Process.GetProcessById(id); if (!old.WaitForExit(30_000)) return; } // it is still there, and stays
            catch (ArgumentException) { } // closed already
            Run(target, Replace(target, Environment.ProcessPath!) ? Done : NotDone);
        });
        return true;
    }

    /// <summary>The file it takes the place of comes back when that goes wrong.</summary>
    internal static bool Replace(string target, string with, int tries = 40)
    {
        var old = target + ".old";
        for (var moved = false; ; Thread.Sleep(250)) // a virus scanner can hold a file for a moment
            try
            {
                if (!moved) { File.Move(target, old, overwrite: true); moved = true; }
                File.Copy(with, target, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (--tries > 0) continue;
                if (moved) try { File.Move(old, target, overwrite: true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                return false;
            }
    }

    private static Task _cleaning = Task.CompletedTask;

    /// <summary>What an update leaves behind, once the new version runs.</summary>
    public static async Task CleanUpAsync()
    {
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(3000);
            if (Busy) continue; // a download is using the folder
            var cleaning = Task.Run(() => Clean() && Remove(Environment.ProcessPath + ".old"));
            _cleaning = cleaning;
            if (await cleaning) return;
        }
    }

    private static bool Clean()
    {
        try { if (Directory.Exists(Temporary)) Directory.Delete(Temporary, true); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Remove(string file)
    {
        try { File.Delete(file); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
