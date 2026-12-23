using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace DynamicIsland.Ai;

/// <summary>Models that run on this PC through Ollama. No key and no cost.</summary>
public sealed class OllamaProvider(string? baseUrl = null) : IChatProvider
{
    // Loading a model into memory for the first message can take minutes on a slow disk.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private const int Context = 8192;
    private readonly string _base = (baseUrl ?? "http://127.0.0.1:11434").TrimEnd('/');

    public string Id => "ollama";
    public string Name => "Ollama";
    public string Note => "Free. Runs on this PC, so nothing leaves it.";
    public bool NeedsKey => false;
    /// <summary>Empty: which models exist depends on the PC, so one is picked from those installed.</summary>
    public string DefaultModel => "";

    public Task StreamAsync(string apiKey, string model, IReadOnlyList<ChatTurn> history, Action<string> onText, CancellationToken ct) =>
        Guard(ct, async () =>
        {
            if (history[^1].File is { IsPdf: true })
                throw new ChatException("This PDF is a scan without text, which Ollama cannot read. Use Gemini, Claude or ChatGPT, or take a screenshot of the page.");
            // Ollama would silently drop what does not fit. About 3 characters to a token, leaving room for the answer.
            if (history[^1].Text.Length > (Context - 2000) * 3)
                throw new ChatException("This text is too long for Ollama in this app. Select a shorter part, or use Claude or ChatGPT.");
            if (model.Length == 0) model = await PickModelAsync(ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, _base + "/api/chat")
            {
                Content = JsonContent.Create(new
                {
                    model,
                    messages = history.Select(t => new { role = t.FromUser ? "user" : "assistant", content = t.Text, images = t.File is { IsPdf: false } f ? new[] { f.Base64 } : [] })
                        .Prepend(new { role = "system", content = Prompt.System, images = Array.Empty<string>() }),
                    think = false, // small local models are much quicker without it
                    stream = true,
                    options = new { num_ctx = Context },
                }),
            };
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await ThrowIfFailed(response, model, ct);

            // One JSON object per line
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (line.Length == 0) continue;
                using var doc = JsonDocument.Parse(line);
                var e = doc.RootElement;
                if (e.TryGetProperty("error", out var error)) throw new ChatException($"Ollama stopped with an error: {error}");
                if (e.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var text)) onText(text.GetString() ?? "");
                if (!e.TryGetProperty("done", out var done) || !done.GetBoolean()) continue;
                if (e.TryGetProperty("done_reason", out var why) && why.GetString() == "length")
                    throw new ChatException("The answer was cut off because it reached the length limit.", keepPartial: true);
                return;
            }
            throw new ChatException("The connection to Ollama ended early, so the answer may be incomplete.", keepPartial: true);
        });

    public async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct)
    {
        List<string> names = [];
        await Guard(ct, async () =>
        {
            using var response = await Http.GetAsync(_base + "/api/tags", ct);
            await ThrowIfFailed(response, "", ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            names = doc.RootElement.GetProperty("models").EnumerateArray().Where(CanChat)
                .Select(m => m.GetProperty("name").GetString() ?? "").ToList();
        });
        return names;
    }

    private async Task<string> PickModelAsync(CancellationToken ct)
    {
        // "cloud" models run on Ollama's servers, so one is used only if the user chooses it.
        var local = (await ListModelsAsync("", ct)).Where(n => !n.Contains("cloud")).ToList();
        // SEA-LION is made for Southeast Asian languages, including Malay.
        return local.FirstOrDefault(n => n.Contains("sea-lion", StringComparison.OrdinalIgnoreCase))
            ?? local.FirstOrDefault()
            ?? throw new ChatException("Ollama has no model yet. Download one in the Ollama app first.");
    }

    /// <summary>Leaves out embedding models. Older Ollama versions do not report capabilities.</summary>
    private static bool CanChat(JsonElement model) =>
        !model.TryGetProperty("capabilities", out var c) || c.ValueKind != JsonValueKind.Array
        || c.EnumerateArray().Any(x => x.GetString() == "completion");

    private static async Task ThrowIfFailed(HttpResponseMessage response, string model, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ChatException($"The model {model} is not installed in Ollama. Choose another one in Settings.");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        throw new ChatException($"Ollama returned an error ({(int)response.StatusCode}): {doc.RootElement.GetProperty("error")}");
    }

    private static async Task Guard(CancellationToken ct, Func<Task> work)
    {
        try { await work(); }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new ChatException("Ollama is not running. Open it from the Start menu, then try again."); }
        catch (OperationCanceledException) { throw new ChatException("Ollama took too long to load the model."); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new ChatException("Ollama sent a reply the app could not read."); }
    }
}
