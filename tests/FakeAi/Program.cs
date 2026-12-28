// A local stand-in for the Claude, OpenAI, Gemini and Ollama APIs, so the app can be tested without keys or cost.
//   dotnet run          runs the checks
//   dotnet run -- player plays two silent test tracks, to try the media controls
//   dotnet run -- media  checks the media controls on those tracks, without opening a window
//   dotnet run -- clipboard  checks that the clipboard is put back (it uses the real one, then restores it)
//   dotnet run -- drop  checks the hover animation; add a .png name to draw it
//   dotnet run -- attack  tries to steal made-up keys and to stop the app with harmful calendars and files
//   dotnet run -- update <older exe> <newer exe> <empty folder>  goes through a whole update, with two Debug builds
//   dotnet run -- signed <latest.json>  checks a signature of tools/release.ps1
//   dotnet run -- serve keeps the server running for a debug build of the app (see README)
// The last user message picks the behaviour: "refuse", "cut", "drop", "slow", otherwise a normal answer.
// The key "bad" is rejected, "limit" gets a 429, "broke" gets OpenAI's no-credit error.
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using DynamicIsland;
using DynamicIsland.Ai;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

if (args.Contains("clipboard"))
{
    var result = 1;
    var sta = new Thread(() => result = CheckClipboard());
    sta.SetApartmentState(ApartmentState.STA);
    sta.Start();
    sta.Join();
    return result;
}
if (args.Contains("drop")) // checks the hover animation; "drop <file.png>" also draws it
{
    var bad = false;
    var painter = new Thread(() =>
    {
        foreach (var (name, ok) in DropFrames.Run(args.FirstOrDefault(a => a.EndsWith(".png")))) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}"); bad |= !ok; }
    });
    painter.SetApartmentState(ApartmentState.STA);
    painter.Start();
    painter.Join();
    return bad ? 1 : 0;
}
if (args.Contains("attack")) { var tried = await Attacks.RunAsync(); Console.WriteLine($"{tried.Count(t => t.Ok)} of {tried.Count} attacks stopped."); Environment.Exit(tried.All(t => t.Ok) ? 0 : 1); }
if (args is ["update", var older, var newer, var place]) return Updates.Run(older, newer, place);
if (args is ["signed", var signedFile]) { var right = Updater.IsSigned(File.ReadAllBytes(signedFile), File.ReadAllText(signedFile + ".sig"), Updater.Maker); Console.WriteLine($"{(right ? "ok  " : "FAIL")} the app takes this signature"); return right ? 0 : 1; }
if (args.Contains("media")) return await CheckMediaAsync();
if (args.Contains("player")) { await PlayAsync(); return 0; }

const string Url = "http://localhost:5599";
var lastBody = "";
var listener = new HttpListener();
listener.Prefixes.Add(Url + "/");
listener.Start();
_ = Task.Run(async () => { while (true) { var c = await listener.GetContextAsync(); _ = Task.Run(() => Handle(c)); } });

if (args.Contains("serve"))
{
    Console.WriteLine($"Fake AI server on {Url}. Press Ctrl+C to stop.");
    await Task.Delay(-1);
}

var failed = 0;
IChatProvider claude = new ClaudeProvider(Url), openai = new OpenAiProvider(Url + "/v1"), gemini = new GeminiProvider(Url + "/gemini"), ollama = new OllamaProvider(Url);
foreach (var p in new[] { claude, openai, gemini, ollama })
{
    await Check(p, "normal answer", "ok", "hello", text: "Hello from the fake server.");
    await Check(p, "cut off keeps text", "ok", "cut", text: "Hello from the fake server.", error: "cut off", keep: true);
    await Check(p, "lost connection", "ok", "drop", text: "Hello from the fake server.", error: "ended early", keep: true);
    if (p.NeedsKey) await Check(p, "bad key", "bad", "hello", error: "did not accept the API key");
    if (p.NeedsKey) await Check(p, "rate limit", "limit", "hello", error: "limit was reached");
    Report(p, "lists chat models", await p.ListModelsAsync("ok", default) is var models && (p == ollama ? models.SequenceEqual(["first", "x/SEA-LION:latest"]) : models.Contains(p.DefaultModel)));

    // Stop button
    using var stop = new CancellationTokenSource();
    var got = 0;
    try { await p.StreamAsync("ok", p.DefaultModel, [new(true, "slow")], _ => { if (++got == 2) stop.Cancel(); }, stop.Token); Report(p, "stop", false); }
    catch (OperationCanceledException) { Report(p, "stop", got == 2); }

    // Shared history reaches the service in order
    await p.StreamAsync("ok", p.DefaultModel, [new(true, "one"), new(false, "two"), new(true, "three")], _ => { }, default);
    using var sent = JsonDocument.Parse(lastBody);
    var turns = sent.RootElement.GetProperty(p == openai ? "input" : p == gemini ? "contents" : "messages").EnumerateArray()
        .Select(m => p == gemini
            ? m.GetProperty("role").GetString()!.Replace("model", "assistant") + ":" + m.GetProperty("parts")[0].GetProperty("text").GetString()
            : m.GetProperty("role").GetString() + ":" + m.GetProperty("content").GetString());
    Report(p, "history", string.Join(",", turns.Where(t => !t.StartsWith("system:"))) == "user:one,assistant:two,user:three");
}
Report(ollama, "picks the SEA-LION model", JsonDocument.Parse(lastBody).RootElement.GetProperty("model").GetString() == "x/SEA-LION:latest");
await Check(ollama, "error partway", "ok", "fail", error: "out of memory");
await Check(new OllamaProvider("http://localhost:5598"), "not running", "ok", "hello", error: "is not running");

// Pictures: each service has its own format
var picture = new FileAttachment([1, 2, 3], "image/jpeg");
foreach (var (p, wanted) in new[]
{
    (claude, """{"content":[{"source":{"data":"AQID","media_type":"image/jpeg","type":"base64"},"type":"image"},{"text":"what is this","type":"text"}]}"""),
    (openai, """{"content":[{"type":"input_text","text":"what is this"},{"type":"input_image","image_url":"data:image/jpeg;base64,AQID"}]}"""),
    (gemini, """{"parts":[{"inlineData":{"mimeType":"image/jpeg","data":"AQID"}},{"text":"what is this"}]}"""),
    (ollama, """{"content":"what is this","images":["AQID"]}"""),
})
{
    await p.StreamAsync("ok", p.DefaultModel, [new(true, "what is this", picture)], _ => { }, default);
    var sentPicture = SortKeys(lastBody).Contains(SortKeys(wanted)[1..^1]);
    Report(p, "sends a picture", sentPicture, sentPicture ? null : lastBody);
}
var scan = new FileAttachment([1, 2, 3], FileAttachment.Pdf);
foreach (var (p, wanted) in new[]
{
    (claude, """{"source":{"data":"AQID","media_type":"application/pdf","type":"base64"},"type":"document"}"""),
    (openai, """{"type":"input_file","filename":"document.pdf","file_data":"data:application/pdf;base64,AQID"}"""),
    (gemini, """{"inlineData":{"mimeType":"application/pdf","data":"AQID"}}"""),
})
{
    await p.StreamAsync("ok", p.DefaultModel, [new(true, "what is this", scan)], _ => { }, default);
    Report(p, "sends a scanned PDF", SortKeys(lastBody).Contains(SortKeys(wanted)));
}
foreach (var (model, level) in new (string, string?)[] { ("gemini-helium", "MINIMAL"), ("gemini-4-neon", "LOW"), ("gemini-3.8-flash", "LOW"), ("gemini-2.5-flash", null), ("gemini-3.5-flash-lite", null) })
{
    await gemini.StreamAsync("ok", model, [new(true, "hello")], _ => { }, default);
    Report(gemini, $"thinking on {model}: {level ?? "its own"}", level is null ? !lastBody.Contains("thinkingLevel") : lastBody.Contains($"\"thinkingLevel\":\"{level}\""));
}
// The server sends a word every 120 ms: the first must reach the app at once, not when the answer is complete.
var watch = System.Diagnostics.Stopwatch.StartNew();
long first = 0;
await gemini.StreamAsync("ok", "gemini-helium", [new(true, "slow")], _ => { if (first == 0) first = watch.ElapsedMilliseconds; }, default);
Report(gemini, $"shows text as it arrives (first after {first} ms, all after {watch.ElapsedMilliseconds} ms)", first < 500 && watch.ElapsedMilliseconds > 5000);
await Check(gemini, "refusal", "ok", "refuse", error: "declined");
await Check(new GeminiProvider("http://localhost:5598"), "server down", "ok", "hello", error: "Could not reach");
await Check(ollama, "text too long", "ok", new string('a', 20_000), error: "too long for Ollama");

// Cutting out part of the screen
var pixels = new byte[4000 * 1000 * 4];
for (var y = 0; y < 1000; y++) for (var x = 0; x < 4000; x++) pixels[(y * 4000 + x) * 4 + 2] = (byte)(x >= 1000 && x < 1100 && y >= 500 && y < 550 ? 255 : 0);
var screen = System.Windows.Media.Imaging.BitmapSource.Create(4000, 1000, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pixels, 16000);
screen.Freeze(); // used from other threads too
var cut = Decode(ScreenshotWindow.Encode(screen, new System.Windows.Rect(0.25, 0.5, 0.025, 0.05)));
var red = new byte[cut.PixelWidth * cut.PixelHeight * 4];
new System.Windows.Media.Imaging.FormatConvertedBitmap(cut, System.Windows.Media.PixelFormats.Bgr32, null, 0).CopyPixels(red, cut.PixelWidth * 4, 0);
Test("screenshot cut is exact", cut.PixelWidth == 100 && cut.PixelHeight == 50 && Enumerable.Range(0, 5000).All(i => red[i * 4 + 2] == 255));
var whole = Decode(ScreenshotWindow.Encode(screen, new System.Windows.Rect(0, 0, 1, 1)));
Test("large screenshot is made smaller", whole.PixelWidth == 2000 && whole.PixelHeight == 500);

await CheckFilesAsync();

var talk = new Conversation();
var second = new ChatTurn(true, "two");
talk.Add(new ChatTurn(true, "one"), [("a", "from a"), ("b", "from b")]);
talk.Add(new ChatTurn(true, "nobody answered"), []);
Test("side by side: each AI sees its own answers", string.Join("|", talk.For("b", second).Select(t => t.Text)) == "one|from b|two" && talk.For("a", second)[1].Text == "from a");
Test("side by side: a third AI sees the first answer", talk.For("c", second)[1] is { Text: "from a", FromUser: false } && talk.For("c", second).Count == 3);
var worst = 21.0;
for (var i = 0; i < 9 * 9 * 9; i++) // every kind of colour
{
    var body = System.Windows.Media.Color.FromRgb((byte)(i % 9 * 31), (byte)(i / 9 % 9 * 31), (byte)(i / 81 * 31));
    if (body == System.Windows.Media.Colors.Black) continue;
    var p = new Look(body, BarShape.Pill, BarFinish.Solid).Palette();
    foreach (var on in new[] { body, p["Raised"] })
        foreach (var words in new[] { "Text", "Muted", "Red", "Orange", "Green", "Blue" }) worst = Math.Min(worst, Look.Contrast(p[words], on));
    foreach (var (words, on) in new[] { ("Text", "Soft"), ("Text", "RaisedHover"), ("OnAccent", "Accent"), ("OnStrong", "Strong"), ("OnOrange", "Orange"), ("OnGreen", "Green") }) worst = Math.Min(worst, Look.Contrast(p[words], p[on]));
}
Test($"every bar colour is easy to read (lowest contrast {worst:0.0})", worst >= 4.5);
Test("a damaged look falls back to black", Look.From(new Settings { BarColour = "red!", BarShape = "9", BarFinish = "" }) == new Look(System.Windows.Media.Colors.Black, BarShape.Pill, BarFinish.Solid));
Test("Markdown is shown as text", PlainText.From("## Title\n**Bold:** a\n*   one\n  * two") == "Title\nBold: a\n• one\n  • two");
Test("the selection mark is not shown", PlainText.From("<selection>\na b\n</selection>") == "a b" && PlainText.From("use <selection> here") == "use <selection> here");
Test("code is left alone", PlainText.From("x = 2**3 * 4**2\n```\n* a **b**\n```") == "x = 2**3 * 4**2\n```\n* a **b**\n```");
await CheckCalendarAsync();

// Timer, with a clock the test controls
var clock = 0L;
var timer = new CountdownTimer(() => clock);
timer.Start(TimeSpan.FromMinutes(5));
Test("timer starts", timer.Text == "5:00" && timer.State == TimerState.Running);
Test("timer length", timer.Length == TimeSpan.FromMinutes(5));
clock += 60_500; Test("timer counts", timer.Text == "4:00" && !timer.CheckFinished());
timer.Pause(); clock += 999_000; Test("pause holds", timer.Text == "4:00" && !timer.CheckFinished());
timer.Resume(); timer.Add(TimeSpan.FromMinutes(1)); Test("resume and +1 min", timer.Text == "5:00");
clock += 299_499; Test("last moment", timer.Text == "0:01" && !timer.CheckFinished());
clock += 1; Test("finishes once", timer.CheckFinished() && !timer.CheckFinished() && timer.State == TimerState.Finished);
timer.Start(TimeSpan.FromMinutes(90)); Test("hours", timer.Text == "1:30:00");
timer.Cancel(); Test("cancel", timer.State == TimerState.Idle && !timer.CheckFinished());
Test("minutes typed", CountdownTimer.ParseMinutes(" 1,5 ") == TimeSpan.FromSeconds(90) && CountdownTimer.ParseMinutes("15") == TimeSpan.FromMinutes(15)
    && new[] { "", "0", "-5", "abc", "1000", "." }.All(s => CountdownTimer.ParseMinutes(s) is null));

// Updates: only a newer version of this app with a proper sum counts, and the old file comes back when a new one cannot be put in place.
{
    string Feed(string version, string sha, string app = "DynamicIsland") => $$"""{"app":"{{app}}","version":"{{version}}","sha256":"{{sha}}","notes":" New "}""";
    var (sum, now) = (new string('a', 64), new Version(1, 1, 0));
    bool Refused(string json) { try { Updater.Read(json, now); return false; } catch (JsonException) { return true; } }
    Test("a newer version counts", Updater.Read(Feed("1.10.0", sum), now) is { Notes: "New" });
    Test("the same or an older one does not", Updater.Read(Feed("1.1.0", sum), now) is null && Updater.Read(Feed("1.0.9", sum), now) is null);
    Test("a damaged feed is refused", new[] { Feed("1.6.0", "abc"), Feed("../1.6", sum), Feed("1.6", sum), "[]", "3", "null", "{}", "<html>" }.All(Refused));
    Test("the feed of another app is refused", Refused(Feed("9.0.0", sum, "FluidDock")));
    var folder = Directory.CreateTempSubdirectory("FakeAi").FullName;
    var (target, with) = (Path.Combine(folder, "app.exe"), Path.Combine(folder, "new.exe"));
    File.WriteAllText(target, "old"); File.WriteAllText(with, "new");
    using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read)) Test("a file in use is left alone", !Updater.Replace(target, with, 2) && File.ReadAllText(target) == "old" && !File.Exists(target + ".old"));
    using (new FileStream(with, FileMode.Open, FileAccess.Read, FileShare.None)) Test("the old one comes back", !Updater.Replace(target, with, 2) && File.ReadAllText(target) == "old" && !File.Exists(target + ".old"));
    Test("the new one takes its place", Updater.Replace(target, with, 2) && File.ReadAllText(target) == "new" && File.ReadAllText(target + ".old") == "old");
    Directory.Delete(folder, true);
}

await Check(claude, "refusal", "ok", "refuse", error: "declined");
await Check(openai, "no credit", "broke", "hello", error: "no API credit");
await Check(new OpenAiProvider("http://localhost:5598"), "server down", "ok", "hello", error: "Could not reach");
await Check(new ClaudeProvider("http://127.0.0.1:5598"), "server down", "ok", "hello", error: "Could not reach");

Console.WriteLine(failed == 0 ? "All checks passed." : $"{failed} check(s) FAILED.");
return failed;

async Task Check(IChatProvider p, string name, string key, string message, string? text = null, string? error = null, bool keep = false)
{
    var got = new StringBuilder();
    string? problem = null;
    try
    {
        await p.StreamAsync(key, p.DefaultModel, [new(true, message)], s => got.Append(s), new CancellationTokenSource(10_000).Token);
        if (error is not null) problem = "expected an error";
    }
    catch (ChatException e)
    {
        if (error is null || !e.Message.Contains(error) || e.KeepPartial != keep) problem = e.Message;
    }
    catch (Exception e) { problem = e.GetType().Name + ": " + e.Message; }
    if (problem is null && text is not null && got.ToString() != text) problem = $"text was '{got}'";
    Report(p, name, problem is null, problem);
}

void Test(string name, bool ok)
{
    if (!ok) failed++;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} App: {name}");
}

static System.Windows.Media.Imaging.BitmapSource Decode(FileAttachment image) =>
    System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(image.Data), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);

// The order of JSON fields does not matter to the services, so it must not matter here.
static string SortKeys(string json)
{
    using var doc = JsonDocument.Parse(json);
    return Write(doc.RootElement);
    static string Write(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", e.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"\"{p.Name}\":{Write(p.Value)}")) + "}",
        JsonValueKind.Array => "[" + string.Join(",", e.EnumerateArray().Select(Write)) + "]",
        _ => e.GetRawText(),
    };
}

static int CheckClipboard()
{
    var bad = 0;
    var users = SelectedText.Retry(SelectedText.Snapshot).GetAwaiter().GetResult();
    try
    {
        void RoundTrip(string name, Action<System.Windows.DataObject> fill, Func<bool> same)
        {
            var data = new System.Windows.DataObject();
            fill(data);
            T? Try<T>(Func<T?> work) where T : class => SelectedText.Retry(work).GetAwaiter().GetResult();
            Try(() => { System.Windows.Clipboard.SetDataObject(data, true); return ""; });
            var before = Try(SelectedText.Snapshot);
            Try(() => { System.Windows.Clipboard.SetText("selected text"); return ""; });
            Try(() => { SelectedText.Restore(before); return ""; });
            var ok = Try(() => same() ? "same" : null) is not null;
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} Clipboard: {name}");
        }

        const string html = "Version:0.9\r\nStartHTML:0\r\n<b>tebal é</b>";
        RoundTrip("text and HTML", d => { d.SetText("tebal é"); d.SetData(System.Windows.DataFormats.Html, html); },
            () => System.Windows.Clipboard.GetText() == "tebal é" && (string)System.Windows.Clipboard.GetData(System.Windows.DataFormats.Html) == html);

        var file = Environment.ProcessPath!;
        RoundTrip("files", d => d.SetFileDropList([file]), () => System.Windows.Clipboard.GetFileDropList() is { Count: 1 } l && l[0] == file);

        var pixels = Enumerable.Range(0, 40 * 30 * 4).Select(i => (byte)(i % 4 == 3 ? 255 : i * 7)).ToArray();
        var picture = System.Windows.Media.Imaging.BitmapSource.Create(40, 30, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pixels, 160);
        RoundTrip("picture", d => d.SetImage(picture), () =>
        {
            if (System.Windows.Clipboard.GetImage() is not { PixelWidth: 40, PixelHeight: 30 } back) return false;
            var got = new byte[pixels.Length];
            new System.Windows.Media.Imaging.FormatConvertedBitmap(back, System.Windows.Media.PixelFormats.Bgr32, null, 0).CopyPixels(got, 160, 0);
            return Enumerable.Range(0, got.Length).All(i => i % 4 == 3 || got[i] == pixels[i]);
        });
    }
    catch (Exception e) { bad++; Console.WriteLine($"FAIL Clipboard: {e.Message}"); } // caught, so that the user's clipboard is always put back
    SelectedText.Retry(() => { SelectedText.Restore(users); return ""; }).GetAwaiter().GetResult();
    return bad;
}

static async Task<int> CheckMediaAsync()
{
    _ = PlayAsync();
    var ready = new TaskCompletionSource<MediaControl>();
    var ui = new Thread(() =>
    {
        var control = new MediaControl(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(async () => { await control.StartAsync(); ready.SetResult(control); });
        System.Windows.Threading.Dispatcher.Run();
    }) { IsBackground = true };
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    var media = await ready.Task;
    var bad = 0;

    async Task Expect(string name, Func<NowPlaying, bool> ok)
    {
        for (var i = 0; i < 50; i++)
        {
            if (media.Current is { } now && now.Title.StartsWith("Test Track") && ok(now)) { Console.WriteLine($"ok   Media: {name}"); return; }
            await Task.Delay(100);
        }
        bad++;
        Console.WriteLine($"FAIL Media: {name}: {media.Current}");
    }

    await Expect("shows the track, artist and picture", n => n is { Title: "Test Track One", Artist: "Fake Artist", Playing: true, CanNext: true, Art: not null });
    // Another app's music may be the current one: leave that alone.
    if (bad > 0) { Console.WriteLine("Stopped: the test track is not the current media."); return bad; }
    await media.NextAsync(); await Expect("next", n => n is { Title: "Test Track Two", CanPrevious: true });
    await media.PreviousAsync(); await Expect("previous", n => n.Title == "Test Track One");
    await media.ToggleAsync(); await Expect("pause", n => !n.Playing);
    await media.ToggleAsync(); await Expect("play", n => n.Playing);
    return bad;
}

static async Task PlayAsync()
{
    // 60 seconds of silence as a WAV file in memory
    const int rate = 8000, size = rate * 60;
    var wav = new MemoryStream();
    using (var w = new BinaryWriter(wav, Encoding.ASCII, leaveOpen: true))
    {
        w.Write("RIFF"u8); w.Write(36 + size); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate); w.Write((short)1); w.Write((short)8); w.Write("data"u8); w.Write(size);
        w.Write(Enumerable.Repeat((byte)128, size).ToArray());
    }
    var list = new MediaPlaybackList();
    foreach (var n in new[] { "One", "Two" })
    {
        var item = new MediaPlaybackItem(MediaSource.CreateFromStream(new MemoryStream(wav.ToArray()).AsRandomAccessStream(), "audio/wav"));
        var display = item.GetDisplayProperties();
        display.Type = Windows.Media.MediaPlaybackType.Music;
        display.MusicProperties.Title = "Test Track " + n;
        display.MusicProperties.Artist = "Fake Artist";
        var picture = await Windows.Storage.StorageFile.GetFileFromPathAsync(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg");
        display.Thumbnail = RandomAccessStreamReference.CreateFromFile(picture);
        item.ApplyDisplayProperties(display);
        list.Items.Add(item);
    }
    var player = new MediaPlayer { Source = list };
    player.Play();
    Console.WriteLine("Playing two silent tracks for a minute.");
    await Task.Delay(60_000);
    GC.KeepAlive(player);
}

static string Ics(params string[] events) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//test//EN\r\nX-WR-CALNAME:Kerja\\, rumah\r\n"
    + string.Concat(events.Select((e, i) => $"BEGIN:VEVENT\r\nUID:{(e.Contains("RECURRENCE-ID") ? 0 : i)}\r\nDTSTAMP:20260101T000000Z\r\n{e.Replace("|", "\r\n")}\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n";

// Events around the present, for the "serve" mode.
static string DemoCalendar(DateTime now)
{
    string T(DateTime t) => t.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'");
    string D(DateTime t) => t.ToString("yyyyMMdd");
    var tomorrow = now.Date.AddDays(1);
    return Ics(
        $"DTSTART:{T(now.AddMinutes(8))}|DTEND:{T(now.AddMinutes(38))}|SUMMARY:Mesyuarat pasukan|LOCATION:Bilik 3|DESCRIPTION:https://meet.google.com/abc-defg-hij",
        $"DTSTART:{T(tomorrow.AddHours(9))}|DTEND:{T(tomorrow.AddHours(10))}|SUMMARY:Demo Dynamic Island kepada pelanggan|LOCATION:Pejabat",
        $"DTSTART:{T(tomorrow.AddHours(14))}|DTEND:{T(tomorrow.AddHours(15.5))}|SUMMARY:Semak bajet 2027",
        $"DTSTART;VALUE=DATE:{D(tomorrow.AddDays(1))}|DTEND;VALUE=DATE:{D(tomorrow.AddDays(3))}|SUMMARY:Cuti",
        $"DTSTART:{T(tomorrow.AddHours(17))}|DTEND:{T(tomorrow.AddHours(18))}|RRULE:FREQ=DAILY|SUMMARY:Senaman");
}

async Task CheckCalendarAsync()
{
    var now = new DateTime(2026, 12, 23, 12, 0, 0);
    var utc = TimeZoneInfo.Local.GetUtcOffset(now);
    DateTime FromUtc(int day, int hour) => new DateTime(2026, 12, day, hour, 0, 0) + utc;
    IReadOnlyList<CalendarEntry> Read(params string[] events) => CalendarFeed.Read(Ics(events), now);

    var one = Read("DTSTART:20261224T020000Z|DTEND:20261224T030000Z|SUMMARY:Satu\\, dua|LOCATION:Bilik 3");
    Test("event in UTC", one is [{ Title: "Satu, dua", Place: "Bilik 3", AllDay: false, JoinUrl: null }] && one[0].Start == FromUtc(24, 2) && one[0].End == FromUtc(24, 3));
    Test("event in a named time zone", Read("DTSTART;TZID=Asia/Kuala_Lumpur:20261224T100000|DTEND;TZID=Asia/Kuala_Lumpur:20261224T110000|SUMMARY:a") is [var kl] && kl.Start == FromUtc(24, 2));
    Test("event in an Outlook time zone", Read("DTSTART;TZID=Singapore Standard Time:20261224T100000|DTEND;TZID=Singapore Standard Time:20261224T110000|SUMMARY:a") is [var sg] && sg.Start == FromUtc(24, 2));
    Test("unknown time zone hides only that event", Read("DTSTART;TZID=Nowhere/X:20261224T100000|SUMMARY:bad", "DTSTART:20261224T020000Z|SUMMARY:good").Any(e => e.Title == "good"));
    Test("all-day event under way", Read("DTSTART;VALUE=DATE:20261220|DTEND;VALUE=DATE:20261226|SUMMARY:Cuti") is [{ AllDay: true } trip] && trip.End == new DateTime(2026, 12, 26));
    Test("event today without an end", Read("DTSTART;VALUE=DATE:20261223|SUMMARY:Hari ini") is [{ AllDay: true } today] && today.End == new DateTime(2026, 12, 24));
    Test("past, far and cancelled events are left out", Read("DTSTART:20261201T020000Z|DTEND:20261201T030000Z|SUMMARY:a", "DTSTART:20270301T020000Z|DTEND:20270301T030000Z|SUMMARY:b",
        "DTSTART:20261224T020000Z|DTEND:20261224T030000Z|STATUS:CANCELLED|SUMMARY:c").Count == 0);
    var weekly = Read("DTSTART;TZID=Asia/Kuala_Lumpur:20200106T100000|DTEND;TZID=Asia/Kuala_Lumpur:20200106T110000|RRULE:FREQ=WEEKLY;BYDAY=MO|EXDATE;TZID=Asia/Kuala_Lumpur:20270104T100000|SUMMARY:Isnin",
        "RECURRENCE-ID;TZID=Asia/Kuala_Lumpur:20261228T100000|DTSTART;TZID=Asia/Kuala_Lumpur:20261229T150000|DTEND;TZID=Asia/Kuala_Lumpur:20261229T160000|SUMMARY:Dipindah");
    Test("repeating event, one moved and one deleted", weekly is [{ Title: "Dipindah" }] && weekly[0].Start == FromUtc(29, 7));
    Test("meeting link", Read("DTSTART:20261224T020000Z|SUMMARY:a|LOCATION:https://zoom.us/j/123?pwd=x|DESCRIPTION:hi") is [{ JoinUrl: "https://zoom.us/j/123?pwd=x", Place: "" }]);
    Test("other links are not joined", Read("DTSTART:20261224T020000Z|SUMMARY:a|DESCRIPTION:https://evilzoom.us/j/1 https://zoom.us.evil.com/j/1 https://meet.google.com@evil.com/x") is [{ JoinUrl: null }]);
    Test("only https links", CalendarFeed.CleanLink("http://example.com/a.ics") is null && CalendarFeed.CleanLink("file:///C:/a.ics") is null
        && CalendarFeed.CleanLink(" webcal://example.com/a.ics ")?.AbsoluteUri == "https://example.com/a.ics");

    var feed = new CalendarFeed();
    await feed.RefreshAsync([Url + "/calendar.ics"]);
    var real = DateTime.Now;
    Test("downloads a calendar", feed.Problem is null && feed.Entries.Count > 10 && feed.Upcoming(real).First().Title == "Mesyuarat pasukan");
    var soon = feed.Soon(real, 10);
    Test("reminds before the start", soon is not null && CalendarFeed.Reminder(soon, real) == "In 8 min · Mesyuarat pasukan" && feed.Soon(real, 5) is null && feed.Soon(real, 0) is null);
    feed.MarkSeen(soon!, real);
    Test("reminds again at the start", feed.Soon(real.AddMinutes(1), 10) is null && feed.Soon(soon!.Start, 10) == soon && feed.Soon(soon.Start.AddMinutes(2), 10) is null);
    Test("calendar as text", feed.ForAi(real).Contains("Mesyuarat pasukan (Bilik 3)") && !feed.ForAi(real).Contains("http"));
    var before = feed.Entries.Count;
    await feed.RefreshAsync([Url + "/calendar.ics", Url + "/gone.ics"]);
    Test("a broken link keeps the other calendar", feed.Entries.Count == before && feed.Problem!.Contains("no longer works"));
    async Task<string> Fails(string link) { try { await CalendarFeed.LoadAsync(link, default); return ""; } catch (ChatException e) { return e.Message; } }
    Test("a web page is explained", (await Fails(Url + "/page")).Contains("Secret address"));
    Test("calendar offline", (await Fails("http://localhost:5598/a.ics")).Contains("could not be reached"));
    Test("calendar name", (await CalendarFeed.LoadAsync(Url + "/calendar.ics", default)).Name == "Kerja, rumah");
}

async Task CheckFilesAsync()
{
    var folder = Directory.CreateTempSubdirectory("island-test-").FullName;
    string At(string name) => Path.Combine(folder, name);
    async Task<string> Read(string name)
    {
        try { var c = await FileReader.ReadAsync(At(name)); return c.File is { } f ? f.Type : c.Text!; }
        catch (ChatException e) { return "ERROR " + e.Message; }
    }
    void Zip(string name, params (string Path, string Xml)[] parts)
    {
        using var zip = System.IO.Compression.ZipFile.Open(At(name), System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (path, xml) in parts) { using var w = new StreamWriter(zip.CreateEntry(path).Open()); w.Write(xml); }
    }
    static string Slide(string text) => $"<p:sld xmlns:p='p' xmlns:a='a'><a:p><a:r><a:t>{text}</a:t></a:r></a:p></p:sld>";
    try
    {
        File.WriteAllText(At("a.txt"), "Selamat pagi é");
        Test("reads UTF-8 text", await Read("a.txt") == "Selamat pagi é");
        File.WriteAllBytes(At("old.txt"), [0x63, 0x61, 0x66, 0xE9]);
        Test("reads old Windows text", await Read("old.txt") == "café");
        File.WriteAllText(At("u16.csv"), "a,b", Encoding.Unicode);
        Test("reads UTF-16 text", await Read("u16.csv") == "a,b");
        File.WriteAllBytes(At("x.exe"), [0x4D, 0x5A, 0, 0, 1]);
        Test("refuses programs", (await Read("x.exe")).Contains("cannot read this type"));
        File.WriteAllText(At("empty.txt"), " ");
        Test("empty file", (await Read("empty.txt")).Contains("No text was found"));
        Test("missing file", (await Read("gone.pdf")).Contains("no longer there"));
        File.WriteAllText(At("bad.pdf"), "not a pdf");
        Test("damaged PDF", (await Read("bad.pdf")).Contains("could not be read"));

        Zip("w.docx", ("word/document.xml", "<w:document xmlns:w='w'><w:p><w:pPr><w:tabs><w:tab/></w:tabs></w:pPr><w:r><w:t>Satu</w:t><w:tab/><w:t>dua</w:t></w:r></w:p><w:p><w:r><w:t>Tiga</w:t></w:r></w:p></w:document>"));
        Test("reads Word", (await Read("w.docx")).ReplaceLineEndings("|") == "Satu\tdua|Tiga");
        Zip("p.pptx", ("ppt/slides/slide10.xml", Slide("ten")), ("ppt/slides/slide2.xml", Slide("two")), ("ppt/slides/slide1.xml", Slide("one")));
        Test("reads PowerPoint in order", string.Join(",", (await Read("p.pptx")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) == "one,two,ten");

        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("The invoice total is RM 250 for December", 14, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        File.WriteAllBytes(At("t.pdf"), builder.Build());
        Test("reads PDF text", (await Read("t.pdf")).Contains("total is RM 250 for December"));
        var blank = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        blank.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        File.WriteAllBytes(At("scan.pdf"), blank.Build());
        Test("PDF without text is sent whole", await Read("scan.pdf") == FileAttachment.Pdf);

        File.WriteAllBytes(At("pic.png"), ScreenshotWindow.Encode(screen, new System.Windows.Rect(0, 0, 0.1, 0.1)).Data);
        Test("reads pictures", await Read("pic.png") == "image/png");
        using (File.Open(At("a.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Test("file in use", (await Read("a.txt")).Contains("Another program"));
    }
    finally { Directory.Delete(folder, recursive: true); }
}

void Report(IChatProvider p, string name, bool ok, string? detail = null)
{
    if (!ok) failed++;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {p.Name}: {name} {detail}");
}

void Handle(HttpListenerContext c)
{
    try
    {
        var path = c.Request.Url!.AbsolutePath;
        if (path == "/calendar.ics")
        {
            var text = Encoding.UTF8.GetBytes(DemoCalendar(DateTime.Now));
            c.Response.ContentType = "text/calendar";
            c.Response.OutputStream.Write(text);
            c.Response.Close();
            return;
        }
        if (path == "/page") { var page = Encoding.UTF8.GetBytes("<html>Sign in</html>"); c.Response.OutputStream.Write(page); c.Response.Close(); return; }
        if (path == "/gone.ics") { c.Response.StatusCode = 404; c.Response.Close(); return; }
        if (path.StartsWith("/gemini/")) { Gemini(c, path); return; }
        if (path.StartsWith("/api/")) { Ollama(c, path); return; }
        var isClaude = c.Request.Headers["anthropic-version"] is not null;
        var key = c.Request.Headers["Authorization"]!["Bearer ".Length..];
        if (key == "bad") { Json(c, 401, """{"type":"error","error":{"type":"authentication_error","message":"bad key"}}"""); return; }
        if (key == "limit") { Json(c, 429, """{"type":"error","error":{"type":"rate_limit_error","message":"slow down"}}"""); return; }
        if (key == "broke") { Json(c, 429, """{"error":{"code":"insufficient_quota","message":"no credit"}}"""); return; }

        if (path.EndsWith("/models"))
        {
            Json(c, 200, isClaude
                ? """{"data":[{"id":"claude-opus-5-6","type":"model","display_name":"Claude Opus 5.6","created_at":"2026-01-01T00:00:00Z"},{"id":"claude-haiku-5-5","type":"model","display_name":"Claude Haiku 5.5","created_at":"2026-01-01T00:00:00Z"}],"has_more":false,"first_id":"claude-opus-5-6","last_id":"claude-haiku-5-5"}"""
                : """{"data":[{"id":"gpt-6.2-sol"},{"id":"gpt-image-2.6-flare"},{"id":"gpt-6-luna"}]}""");
            return;
        }

        var body = lastBody = new StreamReader(c.Request.InputStream).ReadToEnd();
        using var doc = JsonDocument.Parse(body);
        var message = doc.RootElement.GetProperty(isClaude ? "messages" : "input").EnumerateArray().Last().GetProperty("content") is { ValueKind: JsonValueKind.String } plain ? plain.GetString() : "picture";
        c.Response.ContentType = "text/event-stream";
        c.Response.SendChunked = true;

        void Send(string type, object data)
        {
            var bytes = Encoding.UTF8.GetBytes($"event: {type}\ndata: {JsonSerializer.Serialize(data)}\n\n");
            c.Response.OutputStream.Write(bytes);
            c.Response.OutputStream.Flush();
        }

        string[] words = message == "slow"
            ? Enumerable.Range(1, 60).Select(i => $"word{i} ").ToArray()
            : ["Hello ", "from ", "the ", "fake ", "server."];
        var pause = args.Contains("serve") || message == "slow" ? 120 : 5;

        if (isClaude)
        {
            Send("message_start", new { type = "message_start", message = new { id = "msg_1", type = "message", role = "assistant", model = "claude-opus-5-6", content = Array.Empty<object>(), stop_reason = (string?)null, stop_sequence = (string?)null, usage = new { input_tokens = 1, output_tokens = 1 } } });
            Send("content_block_start", new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } });
            foreach (var w in words) { Send("content_block_delta", new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = w } }); Thread.Sleep(pause); }
            if (message != "drop")
            {
                Send("content_block_stop", new { type = "content_block_stop", index = 0 });
                Send("message_delta", new { type = "message_delta", delta = new { stop_reason = message switch { "refuse" => "refusal", "cut" => "max_tokens", _ => "end_turn" }, stop_sequence = (string?)null }, usage = new { output_tokens = 5 } });
                Send("message_stop", new { type = "message_stop" });
            }
        }
        else
        {
            Send("response.created", new { type = "response.created" });
            foreach (var w in words) { Send("response.output_text.delta", new { type = "response.output_text.delta", delta = w }); Thread.Sleep(pause); }
            if (message == "cut") Send("response.incomplete", new { type = "response.incomplete" });
            else if (message != "drop") Send("response.completed", new { type = "response.completed" });
        }
        c.Response.Close();
    }
    catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException) { /* the client went away */ }
    catch (Exception e) { Console.WriteLine($"Fake server error: {e}"); c.Response.Abort(); }
}

void Gemini(HttpListenerContext c, string path)
{
    switch (c.Request.Headers["x-goog-api-key"])
    {
        case "bad": Json(c, 400, """{"error":{"code":400,"message":"API key not valid.","status":"INVALID_ARGUMENT","details":[{"reason":"API_KEY_INVALID"}]}}"""); return;
        case "limit": Json(c, 429, """{"error":{"code":429,"message":"quota","status":"RESOURCE_EXHAUSTED"}}"""); return;
    }
    if (path.EndsWith("/models"))
    {
        Json(c, 200, """{"models":[{"name":"models/gemini-helium","supportedGenerationMethods":["generateContent"]},{"name":"models/gemini-live-1","supportedGenerationMethods":["generateContent"]},{"name":"models/embedding-1","supportedGenerationMethods":["embedContent"]}]}""");
        return;
    }
    var body = lastBody = new StreamReader(c.Request.InputStream).ReadToEnd();
    using var doc = JsonDocument.Parse(body);
    var message = doc.RootElement.GetProperty("contents").EnumerateArray().Last().GetProperty("parts").EnumerateArray().Last().GetProperty("text").GetString();
    c.Response.ContentType = "text/event-stream";
    c.Response.SendChunked = true;
    void Send(object data) { c.Response.OutputStream.Write(Encoding.UTF8.GetBytes($"data: {JsonSerializer.Serialize(data)}\r\n\r\n")); c.Response.OutputStream.Flush(); }
    if (message == "refuse") Send(new { promptFeedback = new { blockReason = "SAFETY" } });
    else
    {
        Send(new { candidates = new[] { new { content = new { parts = new[] { new { text = "hidden thinking", thought = true } } } } } });
        string[] words = message == "slow" ? Enumerable.Range(1, 60).Select(i => $"word{i} ").ToArray() : ["Hello ", "from ", "the ", "fake ", "server."];
        foreach (var w in words) { Send(new { candidates = new[] { new { content = new { parts = new[] { new { text = w } } } } } }); Thread.Sleep(args.Contains("serve") || message == "slow" ? 120 : 5); }
        if (message != "drop") Send(new { candidates = new[] { new { finishReason = message == "cut" ? "MAX_TOKENS" : "STOP" } } });
    }
    c.Response.Close();
}

void Ollama(HttpListenerContext c, string path)
{
    if (path == "/api/tags")
    {
        Json(c, 200, """{"models":[{"name":"first"},{"name":"embed","capabilities":["embedding"]},{"name":"x/SEA-LION:latest","capabilities":["completion"]}]}""");
        return;
    }
    var body = lastBody = new StreamReader(c.Request.InputStream).ReadToEnd();
    using var doc = JsonDocument.Parse(body);
    var message = doc.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();
    c.Response.SendChunked = true;
    void Line(object data) { c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data) + "\n")); c.Response.OutputStream.Flush(); }
    string[] words = message == "slow" ? Enumerable.Range(1, 60).Select(i => $"word{i} ").ToArray() : ["Hello ", "from ", "the ", "fake ", "server."];
    foreach (var w in words) { Line(new { message = new { role = "assistant", content = w }, done = false }); Thread.Sleep(args.Contains("serve") || message == "slow" ? 120 : 5); }
    if (message == "fail") Line(new { error = "out of memory" });
    else if (message != "drop") Line(new { message = new { role = "assistant", content = "" }, done = true, done_reason = message == "cut" ? "length" : "stop" });
    c.Response.Close();
}

static void Json(HttpListenerContext c, int status, string body)
{
    c.Response.StatusCode = status;
    c.Response.ContentType = "application/json";
    c.Response.Headers["x-should-retry"] = "false";
    c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(body));
    c.Response.Close();
}
