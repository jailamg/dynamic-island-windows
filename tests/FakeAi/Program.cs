// A local stand-in for the Claude, OpenAI and Ollama APIs, so the app can be tested without keys or cost.
//   dotnet run          runs the checks
//   dotnet run -- player plays two silent test tracks, to try the media controls
//   dotnet run -- media  checks the media controls on those tracks, without opening a window
//   dotnet run -- clipboard  checks that the clipboard is put back (it uses the real one, then restores it)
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
IChatProvider claude = new ClaudeProvider(Url), openai = new OpenAiProvider(Url + "/v1"), ollama = new OllamaProvider(Url);
foreach (var p in new[] { claude, openai, ollama })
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
    var turns = sent.RootElement.GetProperty(p == openai ? "input" : "messages").EnumerateArray()
        .Select(m => m.GetProperty("role").GetString() + ":" + m.GetProperty("content").GetString());
    Report(p, "history", string.Join(",", turns.Where(t => !t.StartsWith("system:"))) == "user:one,assistant:two,user:three");
}
Report(ollama, "picks the SEA-LION model", JsonDocument.Parse(lastBody).RootElement.GetProperty("model").GetString() == "x/SEA-LION:latest");
await Check(ollama, "error partway", "ok", "fail", error: "out of memory");
await Check(new OllamaProvider("http://localhost:5598"), "not running", "ok", "hello", error: "is not running");

// Pictures: each service has its own format
var picture = new ImageAttachment([1, 2, 3], "image/jpeg");
foreach (var (p, wanted) in new[]
{
    (claude, """{"content":[{"source":{"data":"AQID","media_type":"image/jpeg","type":"base64"},"type":"image"},{"text":"what is this","type":"text"}]}"""),
    (openai, """{"content":[{"type":"input_text","text":"what is this"},{"type":"input_image","image_url":"data:image/jpeg;base64,AQID"}]}"""),
    (ollama, """{"content":"what is this","images":["AQID"]}"""),
})
{
    await p.StreamAsync("ok", p.DefaultModel, [new(true, "what is this", picture)], _ => { }, default);
    var sentPicture = SortKeys(lastBody).Contains(SortKeys(wanted)[1..^1]);
    Report(p, "sends a picture", sentPicture, sentPicture ? null : lastBody);
}
await Check(ollama, "text too long", "ok", new string('a', 20_000), error: "too long for Ollama");

// Cutting out part of the screen
var pixels = new byte[4000 * 1000 * 4];
for (var y = 0; y < 1000; y++) for (var x = 0; x < 4000; x++) pixels[(y * 4000 + x) * 4 + 2] = (byte)(x >= 1000 && x < 1100 && y >= 500 && y < 550 ? 255 : 0);
var screen = System.Windows.Media.Imaging.BitmapSource.Create(4000, 1000, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pixels, 16000);
var cut = Decode(ScreenshotWindow.Encode(screen, new System.Windows.Rect(0.25, 0.5, 0.025, 0.05)));
var red = new byte[cut.PixelWidth * cut.PixelHeight * 4];
new System.Windows.Media.Imaging.FormatConvertedBitmap(cut, System.Windows.Media.PixelFormats.Bgr32, null, 0).CopyPixels(red, cut.PixelWidth * 4, 0);
Test("screenshot cut is exact", cut.PixelWidth == 100 && cut.PixelHeight == 50 && Enumerable.Range(0, 5000).All(i => red[i * 4 + 2] == 255));
var whole = Decode(ScreenshotWindow.Encode(screen, new System.Windows.Rect(0, 0, 1, 1)));
Test("large screenshot is made smaller", whole.PixelWidth == 2000 && whole.PixelHeight == 500);

// Timer, with a clock the test controls
var clock = 0L;
var timer = new CountdownTimer(() => clock);
timer.Start(TimeSpan.FromMinutes(5));
Test("timer starts", timer.Text == "5:00" && timer.State == TimerState.Running);
clock += 60_500; Test("timer counts", timer.Text == "4:00" && !timer.CheckFinished());
timer.Pause(); clock += 999_000; Test("pause holds", timer.Text == "4:00" && !timer.CheckFinished());
timer.Resume(); timer.Add(TimeSpan.FromMinutes(1)); Test("resume and +1 min", timer.Text == "5:00");
clock += 299_499; Test("last moment", timer.Text == "0:01" && !timer.CheckFinished());
clock += 1; Test("finishes once", timer.CheckFinished() && !timer.CheckFinished() && timer.State == TimerState.Finished);
timer.Start(TimeSpan.FromMinutes(90)); Test("hours", timer.Text == "1:30:00");
timer.Cancel(); Test("cancel", timer.State == TimerState.Idle && !timer.CheckFinished());
Test("minutes typed", CountdownTimer.ParseMinutes(" 1,5 ") == TimeSpan.FromSeconds(90) && CountdownTimer.ParseMinutes("15") == TimeSpan.FromMinutes(15)
    && new[] { "", "0", "-5", "abc", "1000", "." }.All(s => CountdownTimer.ParseMinutes(s) is null));

await Check(claude, "refusal", "ok", "refuse", error: "declined");
await Check(openai, "no credit", "broke", "hello", error: "no API credit");
await Check(new OpenAiProvider("http://localhost:5598"), "server down", "ok", "hello", error: "Could not reach");
await Check(new ClaudeProvider("http://localhost:5598"), "server down", "ok", "hello", error: "Could not reach");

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

static System.Windows.Media.Imaging.BitmapSource Decode(ImageAttachment image) =>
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
