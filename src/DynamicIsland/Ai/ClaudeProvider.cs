using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace DynamicIsland.Ai;

public sealed class ClaudeProvider(string? baseUrl = null) : IChatProvider
{
    public string Id => "claude";
    public string Name => "Claude";
    public string DefaultModel => "claude-opus-5-6";
    public string KeyUrl => "https://platform.claude.com/settings/keys";
    public string Note => "Charges your Claude API account for what you use.";

    // Models that accept server-side fallback: if a safety check declines a message,
    // Anthropic may answer it with another Claude model instead.
    private static readonly HashSet<string> FallbackModels =
    [
        "claude-fable-5-2", "claude-fable-5-1",
        "claude-opus-5-6", "claude-opus-5-5", "claude-opus-5",
        "claude-sonnet-5-6", "claude-sonnet-5-5",
    ];

    private static readonly HttpClient Http = Web.Internet(Timeout.InfiniteTimeSpan);

    // The SDK takes its address, extra headers and more from ANTHROPIC_ variables. Another program's settings must not
    // decide where the user's key is sent or what goes with it, so this app forgets them. Other programs keep theirs.
    static ClaudeProvider()
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(n => n.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)).ToList())
            Environment.SetEnvironmentVariable(name, null);
    }

    private AnthropicClient Client(string apiKey) =>
        new() { ApiKey = apiKey, HttpClient = Http, BaseUrl = baseUrl ?? "https://api.anthropic.com" };

    public Task StreamAsync(string apiKey, string model, IReadOnlyList<ChatTurn> history, Action<string> onText, CancellationToken ct) =>
        Guard(ct, async () =>
        {
            var request = new MessageCreateParams
            {
                Model = model,
                MaxTokens = Prompt.MaxTokens,
                System = Prompt.System,
                Messages = history.Select(t => t.FromUser
                    ? (BetaMessageParam)UserMessage(t)
                    : new BetaAssistantMessageParam { Content = t.Text }).ToList(),
            };
            if (FallbackModels.Contains(model))
                request = request with { Fallbacks = new Default(), Betas = ["server-side-fallback-2026-07-01"] };

            string? stop = null;
            await foreach (var e in Client(apiKey).Beta.Messages.CreateStreaming(request, ct))
            {
                if (e.TryPickContentBlockDelta(out var block) && block.Delta.TryPickText(out var text))
                    onText(text.Text);
                else if (e.TryPickDelta(out var end) && end.Delta.StopReason is { } reason)
                    stop = reason.Raw();
            }

            switch (stop)
            {
                case "refusal":
                    throw new ChatException("Claude declined to answer this message. Try wording it differently.");
                case "max_tokens" or "model_context_window_exceeded":
                    throw new ChatException("The answer was cut off because it reached the length limit.", keepPartial: true);
                case null:
                    throw new ChatException("The connection to Claude ended early, so the answer may be incomplete.", keepPartial: true);
            }
        });

    private static BetaUserMessageParam UserMessage(ChatTurn t) => t.File is not { } file ? new() { Content = t.Text } : new()
    {
        Content = new List<BetaContentBlockParam>
        {
            file.IsPdf
                ? new BetaRequestDocumentBlock { Source = new BetaBase64PdfSource { Data = file.Base64 } }
                : new BetaImageBlockParam
                {
                    Source = new BetaBase64ImageSource { Data = file.Base64, MediaType = file.Type == "image/jpeg" ? MediaType.ImageJpeg : MediaType.ImagePng },
                },
            new BetaTextBlockParam { Text = t.Text },
        },
    };

    public async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct)
    {
        var ids = new List<string>();
        await Guard(ct, async () =>
        {
            var page = await Client(apiKey).Models.List(cancellationToken: ct);
            await foreach (var m in page.Paginate(ct)) ids.Add(m.ID);
        });
        return ids;
    }

    private static async Task Guard(CancellationToken ct, Func<Task> work)
    {
        try { await work(); }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (AnthropicUnauthorizedException) { throw new ChatException("Claude did not accept the API key. Check it in Settings."); }
        catch (AnthropicForbiddenException) { throw new ChatException("This Claude API key is not allowed to do that."); }
        catch (AnthropicNotFoundException) { throw new ChatException("Claude does not know this model. Choose another one in Settings."); }
        catch (AnthropicRateLimitException) { throw new ChatException("Claude's rate or spending limit was reached. Wait a little, or check your limits in the Claude Console."); }
        catch (AnthropicOverloadedException) { throw new ChatException("Claude is busy right now. Try again shortly."); }
        catch (AnthropicApiException e) { throw new ChatException($"Claude returned an error ({(int)e.StatusCode}): {ErrorText.From(e.ResponseBody) ?? "no details"}"); }
        catch (AnthropicServiceException) { throw new ChatException("Claude stopped partway through with an error. Try again."); }
        catch (Exception e) when (e is AnthropicIOException or HttpRequestException or IOException) { throw new ChatException("Could not reach Claude. Check your internet connection."); }
        catch (OperationCanceledException) { throw new ChatException("Claude took too long to respond."); }
    }
}
