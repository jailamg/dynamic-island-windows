using System.Text.RegularExpressions;

namespace DynamicIsland.Ai;

/// <summary>Some models write Markdown although they are asked not to: shows it as ordinary text. Code is left alone.</summary>
public static partial class PlainText
{
    public static string From(string text)
    {
        if (!text.Contains('*') && !text.Contains("##")) return text;
        var parts = text.Split("```");
        for (var i = 0; i < parts.Length; i += 2) // every second part is code
            parts[i] = Bullet().Replace(Heading().Replace(Bold().Replace(parts[i], "$1"), ""), "$1• ");
        return string.Join("```", parts);
    }

    [GeneratedRegex(@"(?<![\w*])\*\*(?=\S)([^*\n]+?)(?<=\S)\*\*(?![\w*])")]
    private static partial Regex Bold();

    [GeneratedRegex(@"^#{2,6} +", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^([ \t]*)\*[ \t]+(?=\S)", RegexOptions.Multiline)]
    private static partial Regex Bullet();
}
