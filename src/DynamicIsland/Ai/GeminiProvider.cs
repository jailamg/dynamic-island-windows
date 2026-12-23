using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DynamicIsland.Ai;

/// <summary>Google's Gemini models. Some of them can be used free of charge.</summary>
public sealed partial class GeminiProvider(string? baseUrl = null) : IChatProvider
{
    private static readonly HttpClient Http = Web.Internet();
    private readonly string _base = (baseUrl ?? "https://generativelanguage.googleapis.com/v1beta").TrimEnd('/');

    public string Id => "gemini";
    public string Name => "Gemini";
    public string DefaultModel => "gemini-helium"; // on the free tier
    public string KeyUrl => "https://aistudio.google.com/api-keys";
    public string Note => "gemini-helium can be used free, within limits. On the free tier, Google may use what you send to improve its products.";

    [GeneratedRegex("^gemini-([3-9](?!.*lite)|helium)")] // older models have no levels, and lite ones are already quicker
    private static partial Regex CanSetThinking();

    [GeneratedRegex("^gemini-(helium|3\\.6-flash|3-flash)")] // the others refuse "minimal"
    private static partial Regex CanBarelyThink();

    [GeneratedRegex("image|banana|tts|live|audio|embedding|robotics|computer|translate")]
    private static partial Regex NotForChat();

    public Task StreamAsync(string apiKey, string model, IReadOnlyList<ChatTurn> history, Action<string> onText, CancellationToken ct) =>
        Guard(ct, async () =>
        {
            using var request = Request(HttpMethod.Post, $"/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse", apiKey);
            request.Content = JsonContent.Create(new
            {
                systemInstruction = new { parts = new[] { new { text = Prompt.System } } },
                contents = history.Select(t => new { role = t.FromUser ? "user" : "model", parts = Parts(t) }),
                generationConfig = CanSetThinking().IsMatch(model)
                    // Gemini thinks at "high" unless told otherwise, which is a long wait in a quick chat.
                    ? new { maxOutputTokens = Prompt.MaxTokens, thinkingConfig = new { thinkingLevel = CanBarelyThink().IsMatch(model) ? "MINIMAL" : "LOW" } }
                    : (object)new { maxOutputTokens = Prompt.MaxTokens },
            });
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await ThrowIfFailed(response, ct);

            string? finish = null;
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:")) continue;
                using var doc = JsonDocument.Parse(line[5..]);
                var e = doc.RootElement;
                if (e.TryGetProperty("error", out _)) throw new ChatException("Gemini stopped with an error: " + (ErrorText.From(line[5..]) ?? "no details"));
                if (e.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out _)) throw Declined();
                if (!e.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0) continue;

                var candidate = candidates[0];
                if (candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
                    foreach (var part in parts.EnumerateArray())
                        if (part.TryGetProperty("text", out var text) && !(part.TryGetProperty("thought", out var thought) && thought.GetBoolean()))
                            onText(text.GetString() ?? "");
                if (candidate.TryGetProperty("finishReason", out var reason)) finish = reason.GetString();
            }

            switch (finish)
            {
                case "STOP": return;
                case "MAX_TOKENS" or "CONTINUATION": throw new ChatException("The answer was cut off because it reached the length limit.", keepPartial: true);
                case null: throw new ChatException("The connection to Gemini ended early, so the answer may be incomplete.", keepPartial: true);
                case "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII" or "ESCALATION": throw Declined();
                default: throw new ChatException($"Gemini stopped before finishing ({finish}).", keepPartial: true);
            }
        });

    private static ChatException Declined() => new("Gemini declined to answer this message. Try wording it differently.");

    private static object[] Parts(ChatTurn t) => t.File is not { } file
        ? [new { text = t.Text }]
        : [new { inlineData = new { mimeType = file.Type, data = file.Base64 } }, new { text = t.Text }];

    public async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct)
    {
        List<string> names = [];
        await Guard(ct, async () =>
        {
            using var request = Request(HttpMethod.Get, "/models?pageSize=1000", apiKey);
            using var response = await Http.SendAsync(request, ct);
            await ThrowIfFailed(response, ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            names = doc.RootElement.GetProperty("models").EnumerateArray()
                .Where(m => m.TryGetProperty("supportedGenerationMethods", out var ways) && ways.EnumerateArray().Any(w => w.GetString() == "generateContent"))
                .Select(m => (m.GetProperty("name").GetString() ?? "").Replace("models/", ""))
                .Where(n => n.StartsWith("gemini-") && !NotForChat().IsMatch(n)).ToList();
        });
        return names;
    }

    private HttpRequestMessage Request(HttpMethod method, string path, string apiKey)
    {
        var request = new HttpRequestMessage(method, _base + path);
        request.Headers.Add("x-goog-api-key", apiKey);
        return request;
    }

    private static async Task ThrowIfFailed(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct);
        throw new ChatException(response.StatusCode switch
        {
            // Google answers 400, not 401, to a wrong key
            HttpStatusCode.Unauthorized => "Gemini did not accept the API key. Check it in Settings.",
            HttpStatusCode.BadRequest when body.Contains("API_KEY_INVALID") => "Gemini did not accept the API key. Check it in Settings.",
            HttpStatusCode.NotFound => "Gemini does not know this model. Choose another one in Settings.",
            HttpStatusCode.TooManyRequests => "Gemini's limit was reached. Wait a little and try again. The free tier has lower limits, and some models are not free.",
            HttpStatusCode.ServiceUnavailable => "Gemini is busy right now. Try again shortly.",
            _ => $"Gemini returned an error ({(int)response.StatusCode}): {ErrorText.From(body) ?? "no details"}",
        });
    }

    private static async Task Guard(CancellationToken ct, Func<Task> work)
    {
        try { await work(); }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new ChatException("Could not reach Gemini. Check your internet connection."); }
        catch (OperationCanceledException) { throw new ChatException("Gemini took too long to respond."); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new ChatException("Gemini sent a reply the app could not read."); }
    }
}
