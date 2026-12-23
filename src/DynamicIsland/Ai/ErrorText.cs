using System.Text.Json;

namespace DynamicIsland.Ai;

internal static class ErrorText
{
    /// <summary>Reads error.message from an API error body, or null if it is not there.</summary>
    public static string? From(string? body) => Read(body, "message");

    public static string? Code(string? body) => Read(body, "code");

    private static string? Read(string? body, string field)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
