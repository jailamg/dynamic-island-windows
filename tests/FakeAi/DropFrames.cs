using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DynamicIsland;

/// <summary>Draws the hover animation at fixed moments, and checks that the shape behaves like a drop and comes to rest.</summary>
static class DropFrames
{
    public static List<(string Name, bool Ok)> Run(string? picture)
    {
        var results = new List<(string, bool)>();
        var sheet = new DrawingVisual();
        var dc = sheet.RenderOpen();
        dc.DrawRectangle(Brushes.SteelBlue, null, new Rect(0, 0, 1320, 1330));

        var drop = new Liquid { Width = 440, Height = 220, Stroke = Brushes.DimGray };
        var column = 0;
        void Draw(string label, int index)
        {
            drop.InvalidateVisual();
            drop.Measure(new Size(440, 220));
            drop.Arrange(new Rect(0, 0, 440, 220));
            drop.UpdateLayout();
            var image = new RenderTargetBitmap(440, 220, 96, 96, PixelFormats.Pbgra32);
            image.Render(drop);
            var (x, y) = (index % 3 * 440, index / 3 * 190);
            dc.DrawImage(image, new Rect(x, y, 440, 220));
            dc.DrawText(new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Brushes.White, 1), new Point(x + 6, y + 4));
        }

        drop.Flow(new Size(224, 38), 19, 0.6);
        drop.Swell(true);
        for (var t = 0; t < 240; t += 80) { drop.Advance(0.08); Draw($"swell {t + 80} ms", column++); }
        drop.Release();
        drop.Flow(new Size(400, 180), 28, 0.62, 170);
        double tallest = 0, time = 0;
        for (; time < 600; time += 60) { drop.Advance(0.06); tallest = Math.Max(tallest, drop.Current.Height); if (time < 540) Draw($"fall {time + 60} ms", column++); }
        while (!drop.IsAtRest && time < 5000) { drop.Advance(0.02); time += 20; }
        results.Add(($"the drop goes past its size and back ({tallest:0} of 180)", tallest is > 183 and < 215));
        results.Add(($"the drop comes to rest ({time:0} ms)", time < 1800));
        drop.Flow(new Size(210, 34), 17, 0.3);
        double smallest = 999; time = 0;
        for (; time < 480; time += 60) { drop.Advance(0.06); smallest = Math.Min(smallest, drop.Current.Height); Draw($"back {time + 60} ms", column++); }
        while (!drop.IsAtRest && time < 5000) { drop.Advance(0.02); time += 20; }
        results.Add(($"the pill comes to rest ({time:0} ms, smallest {smallest:0})", time < 1800 && smallest > 30));

        Draw("at rest", column++);
        dc.Close();
        if (picture is not null)
        {
            var all = new RenderTargetBitmap(1320, 1330, 96, 96, PixelFormats.Pbgra32);
            all.Render(sheet);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(all));
            using var file = File.Create(picture);
            png.Save(file);
        }
        return results;
    }
}
