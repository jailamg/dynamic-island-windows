using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DynamicIsland.Ai;

/// <summary>ChatGPT models through OpenAI's Responses API.</summary>
public sealed partial class OpenAiProvider(string? baseUrl = null) : IChatProvider
{
    private static readonly HttpClient Http = Web.Internet();
    private readonly string _base = (baseUrl ?? "https://api.openai.com/v1").TrimEnd('/');

    public string Id => "openai";
    public string Name => "ChatGPT";
    public string DefaultModel => "gpt-6.2-sol";
    public string KeyUrl => "https://platform.openai.com/api-keys";
    public string Note => "Charges your OpenAI API account for what you use.";

    // The model list also holds audio, image and other models that cannot chat.
    [GeneratedRegex("audio|image|realtime|transcribe|tts|live|search|instruct|codex|oss|cyber")]
    private static partial Regex NotForChat();

    public Task StreamAsync(string apiKey, string model, IReadOnlyList<ChatTurn> history, Action<string> onText, CancellationToken ct) =>
        Guard(ct, async () =>
        {
            using var request = Request(HttpMethod.Post, "/responses", apiKey);
            request.Content = JsonContent.Create(new
            {
                model,
                instructions = Prompt.System,
                input = history.Select(t => new { role = t.FromUser ? "user" : "assistant", content = Content(t) }),
                max_output_tokens = Prompt.MaxTokens,
                store = false,
                stream = true,
            });

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await ThrowIfFailed(response, ct);

            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:")) continue;
                var data = line[5..].Trim();
                if (data is "" or "[DONE]") continue;

                using var doc = JsonDocument.Parse(data);
                var e = doc.RootElement;
                switch (e.GetProperty("type").GetString())
                {
                    case "response.output_text.delta" or "response.refusal.delta":
                        onText(e.GetProperty("delta").GetString() ?? "");
                        break;
                    case "response.completed":
                        return;
                    case "response.incomplete":
                        throw new ChatException("The answer was cut off before it finished.", keepPartial: true);
                    case "response.failed":
                        throw new ChatException("ChatGPT stopped with an error: " +
                            (ErrorText.From(e.GetProperty("response").GetRawText()) ?? "no details"));
                    case "error":
                        throw new ChatException("ChatGPT stopped with an error: " +
                            (e.TryGetProperty("message", out var m) ? m.ToString() : ErrorText.From(data) ?? "no details"));
                }
            }
            throw new ChatException("The connection to ChatGPT ended early, so the answer may be incomplete.", keepPartial: true);
        });

    private static object Content(ChatTurn t) => t.File is not { } file ? t.Text : new object[]
    {
        new { type = "input_text", text = t.Text },
        file.IsPdf
            ? new { type = "input_file", filename = "document.pdf", file_data = $"data:{file.Type};base64,{file.Base64}" }
            : new { type = "input_image", image_url = $"data:{file.Type};base64,{file.Base64}" },
    };

    public async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct)
    {
        List<string> ids = [];
        await Guard(ct, async () =>
        {
            using var request = Request(HttpMethod.Get, "/models", apiKey);
            using var response = await Http.SendAsync(request, ct);
            await ThrowIfFailed(response, ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            ids = doc.RootElement.GetProperty("data").EnumerateArray()
                .Select(m => m.GetProperty("id").GetString() ?? "")
                .Where(id => (id.StartsWith("gpt-") || id.StartsWith("chat")) && !NotForChat().IsMatch(id))
                .OrderByDescending(id => id, StringComparer.Ordinal).ToList();
        });
        return ids;
    }

    private HttpRequestMessage Request(HttpMethod method, string path, string apiKey)
    {
        var request = new HttpRequestMessage(method, _base + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return request;
    }

    private static async Task ThrowIfFailed(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct);
        throw new ChatException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "OpenAI did not accept the API key. Check it in Settings.",
            HttpStatusCode.NotFound => "OpenAI does not know this model, or your account cannot use it. Choose another one in Settings.",
            HttpStatusCode.TooManyRequests when ErrorText.Code(body) == "insufficient_quota" =>
                "Your OpenAI account has no API credit left. ChatGPT Plus does not include API credit.",
            HttpStatusCode.TooManyRequests => "OpenAI's rate limit was reached. Wait a little and try again.",
            _ => $"OpenAI returned an error ({(int)response.StatusCode}): {ErrorText.From(body) ?? "no details"}",
        });
    }

    private static async Task Guard(CancellationToken ct, Func<Task> work)
    {
        try { await work(); }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new ChatException("Could not reach OpenAI. Check your internet connection."); }
        catch (OperationCanceledException) { throw new ChatException("OpenAI took too long to respond."); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new ChatException("OpenAI sent a reply the app could not read."); }
    }
}
