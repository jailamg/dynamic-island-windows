using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;

/// <summary>A whole update from a small server on this PC. Both exes are Debug builds, which can be pointed at it. Uses no mouse.</summary>
static class Updates
{
    private const string Url = "http://localhost:47832/", Unsigned = "A new version was found, but it is not signed by the maker of Dynamic Island, so it is not offered.",
        Damaged = "The download was damaged, so it was not used. Nothing was changed.";
    private static readonly string Temporary = Path.Combine(Path.GetTempPath(), "DynamicIsland-update");
    private static int _failed;
    private static Process _app = null!;

    private static void Tell(string name, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}"); if (!ok) _failed++; }

    public static int Run(string older, string newer, string folder)
    {
        var info = FileVersionInfo.GetVersionInfo(newer);
        var version = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
        var (wrong, sign) = (true, "no");
        using var maker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var q = maker.ExportParameters(false).Q;
        using var server = new HttpListener { Prefixes = { Url } };
        server.Start();
        var hash = Hash(newer);
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
                try
                {
                    var one = await server.GetContextAsync();
                    var path = one.Request.Url!.AbsolutePath;
                    var latest = Encoding.UTF8.GetBytes($$"""{"app":"DynamicIsland","version":"{{version}}","sha256":"{{(wrong ? new string('0', 64) : hash)}}","notes":"What is new"}""");
                    if (path == "/latest/download/latest.json") one.Response.OutputStream.Write(latest);
                    else if (path == "/latest/download/latest.json.sig" && sign != "no") one.Response.OutputStream.Write(Encoding.ASCII.GetBytes(Convert.ToBase64String((sign == "stranger" ? stranger : maker).SignData(latest, HashAlgorithmName.SHA256))));
                    else if (path == $"/download/v{version}/DynamicIsland.exe") { using var file = File.OpenRead(newer); one.Response.ContentLength64 = file.Length; file.CopyTo(one.Response.OutputStream); }
                    else one.Response.StatusCode = 404;
                    one.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { }
        });

        var app = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "app")).FullName, "DynamicIsland.exe");
        var settings = Directory.CreateDirectory(Path.Combine(folder, "settings")).FullName;
        File.Copy(older, app, true);
        File.WriteAllText(Path.Combine(settings, "settings.json"), """{"BarColour":"#0B5A7A","CheckForUpdates":false}""");
        foreach (var (name, value) in new[] { ("ISLAND_FEED", Url), ("ISLAND_KEY", Convert.ToBase64String([.. q.X!, .. q.Y!])), ("ISLAND_SETTINGS", settings), ("ISLAND_PAGE", "General") }) Environment.SetEnvironmentVariable(name, value);
        void Start() => _app = Process.Start(new ProcessStartInfo(app) { UseShellExecute = false })!;
        try
        {
            Start();
            foreach (var by in new[] { "no", "stranger" })
            {
                sign = by;
                Push("Check for updates");
                Tell(by == "no" ? "a version without a signature is refused" : "and one signed with another key", Part(Unsigned, ControlType.Text) is not null && Part("Update to " + version, ControlType.Button, 1) is null);
                Thread.Sleep(300);
            }
            sign = "maker";
            Push("Check for updates");
            Tell("the new version is found", Part("Update to " + version, ControlType.Button) is not null);
            Tell("nothing is downloaded before a click", !Directory.Exists(Temporary));
            Push("Update to " + version);
            Tell("a damaged download is not used", Part(Damaged, ControlType.Text, 300) is not null && !_app.HasExited && Hash(app) == Hash(older));

            _app.Kill(); _app.WaitForExit(); // it still knows the wrong sum
            wrong = false;
            Start();
            Push("Check for updates");
            Push("Update to " + version);
            var old = _app;
            Tell("the old version closes", old.WaitForExit(60_000));
            var now = Running(app, old.Id);
            Tell("the new one starts from the same place, and is the file that was published", now is not null && Hash(app) == hash);
            if (now is null) return _failed;
            _app = now;
            Tell("Settings says the new version", Part("Dynamic Island " + version, ControlType.Text, 300) is not null);
            Tell("the user's settings stayed", File.ReadAllText(Path.Combine(settings, "settings.json")).Contains("#0B5A7A"));
            var tidy = false;
            for (var i = 0; i < 350 && !tidy; i++) { Thread.Sleep(100); tidy = !File.Exists(app + ".old") && !Directory.Exists(Temporary); }
            Tell("nothing is left behind", tidy && Directory.GetFiles(Path.GetDirectoryName(app)!).Length == 1);
        }
        finally
        {
            foreach (var left in Process.GetProcessesByName("DynamicIsland")) if (FileOf(left) is { } file && file.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) { left.Kill(); left.WaitForExit(5000); }
        }
        Console.WriteLine(_failed == 0 ? "The update works." : $"{_failed} check(s) FAILED.");
        return _failed;
    }

    private static string? FileOf(Process p) { try { return p.MainModule?.FileName; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; } }

    private static Process? Running(string app, int not)
    {
        for (var i = 0; i < 300; i++, Thread.Sleep(100))
            if (Process.GetProcessesByName("DynamicIsland").FirstOrDefault(p => p.Id != not && string.Equals(FileOf(p), app, StringComparison.OrdinalIgnoreCase)) is { } found) return found;
        return null;
    }

    private static AutomationElement? Part(string name, ControlType type, int tries = 150)
    {
        for (var i = 0; i < tries && !_app.HasExited; i++, Thread.Sleep(100))
            try
            {
                foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, _app.Id)))
                    if (window.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.ControlTypeProperty, type))) is { } part) return part;
            }
            catch (ElementNotAvailableException) { }
        return null;
    }

    private static void Push(string button)
    {
        for (var i = 0; i < 20; i++, Thread.Sleep(200))
            if (Part(button, ControlType.Button) is { } found && found.Current.IsEnabled) { ((InvokePattern)found.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); return; }
        Tell($"there is a button {button}", false);
    }

    private static string Hash(string file) { using var read = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(read)).ToLowerInvariant(); }
}
