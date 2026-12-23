using System.Windows;
using System.Windows.Media;

namespace DynamicIsland;

public enum BarShape { Pill, Notch, Block }
public enum BarFinish { Solid, Gradient, Glass }

/// <summary>How the island looks. Everything is worked out from one colour, so that any colour stays easy to read.</summary>
public sealed record Look(Color Colour, BarShape Shape, BarFinish Finish)
{
    public static readonly (string Name, string Colour)[] Presets =
    [
        ("Black", "#000000"), ("Graphite", "#2C2F36"), ("Midnight", "#0F1F4B"), ("Ocean", "#0B5A7A"), ("Forest", "#12452F"),
        ("Plum", "#43205F"), ("Wine", "#5C1530"), ("Sunset", "#B4431F"), ("Rose", "#F3C6D3"), ("Mint", "#BFE8D4"), ("White", "#F4F4F7"),
    ];

    public static Look From(Settings s) => new(Parse(s.BarColour) ?? Colors.Black,
        Enum.TryParse<BarShape>(s.BarShape, true, out var shape) && Enum.IsDefined(shape) ? shape : BarShape.Pill,
        Enum.TryParse<BarFinish>(s.BarFinish, true, out var finish) && Enum.IsDefined(finish) ? finish : BarFinish.Solid);

    public static Color? Parse(string? text)
    {
        try { return text is { Length: 7 } && ColorConverter.ConvertFromString(text) is Color c ? c : null; }
        catch (FormatException) { return null; }
    }

    public static string Text(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Colours by the names in App.xaml. Empty for black, which App.xaml already describes.</summary>
    public IReadOnlyDictionary<string, Color> Palette()
    {
        if (Colour == Colors.Black) return new Dictionary<string, Color>();
        var body = Colour;
        var text = Contrast(Colors.White, body) >= Contrast(Colors.Black, body) ? Colors.White : Colors.Black;
        // Cards step towards the text on a very dark or very light island, and away from it on one in between.
        var (raised, soft, hover) = (Step(body, text, 0.09), Step(body, text, 0.14), Step(body, text, 0.20));
        Color[] under = [body, raised, Step(body, text, 0.10)];
        Color Readable(Color c)
        {
            for (var i = 0; i < 20 && under.Any(u => Contrast(c, u) < 4.5); i++) c = Mix(c, text, 0.12);
            return under.Any(u => Contrast(c, u) < 4.5) ? text : c;
        }
        var accent = Parse("#0A5CC2")!.Value;
        if (Contrast(accent, body) < 1.6) accent = text;
        var (orange, green) = (Readable(Parse("#FF9F0A")!.Value), Readable(Parse("#30D158")!.Value));
        return new Dictionary<string, Color>
        {
            ["Text"] = text, ["Muted"] = Readable(Mix(body, text, 0.62)), ["Raised"] = raised, ["Soft"] = soft, ["RaisedHover"] = hover,
            ["Line"] = Mix(body, text, 0.18), ["Dash"] = Mix(body, text, 0.35),
            ["Accent"] = accent, ["OnAccent"] = On(accent), ["Strong"] = text, ["OnStrong"] = On(text),
            ["Red"] = Readable(Parse("#FF6961")!.Value), ["Orange"] = orange, ["OnOrange"] = On(orange), ["Green"] = green, ["OnGreen"] = On(green),
            ["Blue"] = Readable(Parse("#64B5FF")!.Value), ["Purple"] = Readable(Parse("#C792FF")!.Value),
        };
    }

    /// <summary>What the shape is filled with.</summary>
    public Brush Fill()
    {
        var text = Contrast(Colors.White, Colour) >= Contrast(Colors.Black, Colour) ? Colors.White : Colors.Black;
        Brush brush = Finish switch
        {
            BarFinish.Gradient => new LinearGradientBrush(Colour, Step(Colour, text, Contrast(Colour, text) >= Far ? 0.10 : 0.30), new Point(0.2, 0), new Point(0.8, 1)),
            BarFinish.Glass => new SolidColorBrush(Color.FromArgb(214, Colour.R, Colour.G, Colour.B)),
            _ => new SolidColorBrush(Colour),
        };
        brush.Freeze();
        return brush;
    }

    private const double Far = 11;

    private static Color Step(Color body, Color text, double amount) =>
        Contrast(body, text) >= Far ? Mix(body, text, amount) : Mix(body, text == Colors.White ? Colors.Black : Colors.White, amount * 1.6);

    private static Color On(Color c) => Contrast(Colors.White, c) >= Contrast(Colors.Black, c) ? Colors.White : Colors.Black;

    public static Color Mix(Color a, Color b, double amount)
    {
        byte Part(byte x, byte y) => (byte)Math.Round(x + (y - x) * Math.Min(1, amount));
        return Color.FromRgb(Part(a.R, b.R), Part(a.G, b.G), Part(a.B, b.B));
    }

    /// <summary>From 1 (the same) to 21; 4.5 is the usual limit for text that is easy to read.</summary>
    public static double Contrast(Color a, Color b)
    {
        static double Part(byte v) { var x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static double Light(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
