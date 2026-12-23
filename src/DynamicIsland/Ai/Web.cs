using System.Net.Http;

namespace DynamicIsland.Ai;

/// <summary>Connections to the AI services. An address is never followed to another one, because the key would go along with it.</summary>
internal static class Web
{
    /// <summary>For the services on the internet. The SDK and the callers decide how long to wait.</summary>
    public static HttpClient Internet(TimeSpan? timeout = null)
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15) });
        if (timeout is { } t) client.Timeout = t;
        return client;
    }

    /// <summary>For Ollama on this PC. It is not encrypted, so it must never go through a proxy.</summary>
    public static HttpClient ThisPc(TimeSpan timeout) =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { Timeout = timeout };
}
