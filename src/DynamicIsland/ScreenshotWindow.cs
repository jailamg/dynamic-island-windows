using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using DynamicIsland.Ai;

namespace DynamicIsland;

/// <summary>Freezes the monitor the mouse is on and lets the user drag around the part to ask about.</summary>
public sealed class ScreenshotWindow : Window
{
    private const int LongestSide = 2000, LargestPng = 3_500_000;

    private readonly BitmapSource _screen;
    private readonly TaskCompletionSource<Rect?> _done = new();
    private readonly Path _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)) };
    private readonly Rectangle _frame = new() { Stroke = Brushes.White, StrokeThickness = 1.5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Hidden };
    private Point? _from;

    /// <summary>Returns null if the user cancels.</summary>
    public static async Task<ImageAttachment?> CaptureAsync()
    {
        var bounds = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).Bounds;
        var window = new ScreenshotWindow(Grab(bounds), bounds);
        window.Show();
        window.Activate();
        var part = await window._done.Task;
        return part is { } p ? Encode(window._screen, p) : null;
    }

    private ScreenshotWindow(BitmapSource screen, System.Drawing.Rectangle bounds)
    {
        _screen = screen;
        Title = "Choose part of the screen";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // Real pixels, so it also fits a monitor with another scaling
        SourceInitialized += (_, _) => Native.PlaceWindow(new WindowInteropHelper(this).Handle, bounds.X, bounds.Y, bounds.Width, bounds.Height);

        var hint = new Border
        {
            Background = Brushes.Black, CornerRadius = new CornerRadius(17), Padding = new Thickness(18, 8, 18, 9), Margin = new Thickness(0, 24, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
            Child = new TextBlock { Text = "Drag around what you want to ask about.  Enter: whole screen.  Esc: cancel.", Foreground = Brushes.White, FontSize = 13 },
        };
        var grid = new Grid();
        grid.Children.Add(new Image { Source = screen, Stretch = Stretch.Fill });
        grid.Children.Add(_shade);
        grid.Children.Add(_frame);
        grid.Children.Add(hint);
        Content = grid;

        SizeChanged += (_, _) => Draw(default);
        MouseLeftButtonDown += (_, e) => { _from = e.GetPosition(this); hint.Visibility = Visibility.Collapsed; CaptureMouse(); };
        MouseMove += (_, e) => { if (_from is { } from) Draw(new Rect(from, e.GetPosition(this))); };
        MouseLeftButtonUp += (_, e) =>
        {
            if (_from is not { } from) return;
            _from = null;
            ReleaseMouseCapture();
            var r = new Rect(from, e.GetPosition(this));
            if (r.Width < 6 || r.Height < 6) { Draw(default); hint.Visibility = Visibility.Visible; return; } // a click, not a drag
            Finish(new Rect(r.X / ActualWidth, r.Y / ActualHeight, r.Width / ActualWidth, r.Height / ActualHeight));
        };
        MouseRightButtonUp += (_, _) => Finish(null);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Finish(null);
            else if (e.Key == Key.Enter) Finish(new Rect(0, 0, 1, 1));
        };
        Deactivated += (_, _) => Finish(null);
        Closed += (_, _) => _done.TrySetResult(null);
    }

    private void Finish(Rect? part)
    {
        if (!_done.TrySetResult(part)) return;
        Dispatcher.BeginInvoke(Close);
    }

    private void Draw(Rect part)
    {
        var all = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
        _shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(part));
        _frame.Visibility = part.Width > 0 ? Visibility.Visible : Visibility.Hidden;
        _frame.Margin = new Thickness(part.X, part.Y, 0, 0);
        _frame.Width = part.Width;
        _frame.Height = part.Height;
    }

    private static BitmapSource Grab(System.Drawing.Rectangle bounds)
    {
        using var bitmap = new System.Drawing.Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(bitmap)) g.CopyFromScreen(bounds.Location, default, bounds.Size);
        var data = bitmap.LockBits(new System.Drawing.Rectangle(default, bounds.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            var image = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * data.Height, data.Stride);
            image.Freeze();
            return image;
        }
        finally { bitmap.UnlockBits(data); }
    }

    /// <summary>Cuts out <paramref name="part"/> (fractions of the whole) and makes it small enough for every AI service.</summary>
    public static ImageAttachment Encode(BitmapSource screen, Rect part)
    {
        int x = Math.Clamp((int)(part.X * screen.PixelWidth), 0, screen.PixelWidth - 1), y = Math.Clamp((int)(part.Y * screen.PixelHeight), 0, screen.PixelHeight - 1);
        int w = Math.Clamp((int)Math.Round(part.Width * screen.PixelWidth), 1, screen.PixelWidth - x), h = Math.Clamp((int)Math.Round(part.Height * screen.PixelHeight), 1, screen.PixelHeight - y);
        BitmapSource image = new CroppedBitmap(screen, new Int32Rect(x, y, w, h));
        if (Math.Max(w, h) > LongestSide)
        {
            var scale = (double)LongestSide / Math.Max(w, h);
            image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        }
        var png = Save(new PngBitmapEncoder(), image);
        return png.Length <= LargestPng ? new(png, "image/png") : new(Save(new JpegBitmapEncoder { QualityLevel = 88 }, image), "image/jpeg");
    }

    private static byte[] Save(BitmapEncoder encoder, BitmapSource image)
    {
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
