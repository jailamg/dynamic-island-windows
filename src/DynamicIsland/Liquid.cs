using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>A value on a spring. Bounce 0 stops softly; towards 1 it swings longer.</summary>
public struct Sprung(double value)
{
    public double Value = value, Speed, Target = value;

    public void Step(double seconds, double stiffness, double bounce)
    {
        var damping = 2 * Math.Sqrt(stiffness) * (1 - 0.62 * bounce);
        Speed += ((Target - Value) * stiffness - Speed * damping) * seconds;
        Value += Speed * seconds;
    }

    public readonly bool Resting => Math.Abs(Target - Value) < 0.05 && Math.Abs(Speed) < 1;

    public void Settle() => (Value, Speed) = (Target, 0);
}

/// <summary>
/// The shape of the island, moving like a drop of water: it swells towards the mouse, falls faster than it
/// spreads, hangs a little lower while it falls, and wobbles before it comes to rest. Its content is placed inside.
/// </summary>
public sealed class Liquid : Decorator
{
    private Sprung _width = new(150), _foot = new(150), _height = new(34), _radius = new(17), _sag = new(0), _sagX = new(0), _sagWidth = new(40);
    private double _bounce, _stiffness = 240;
    private bool _moving, _swelling;
    private TimeSpan _last;

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Liquid),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(Liquid),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(nameof(Shape), typeof(BarShape), typeof(Liquid),
        new FrameworkPropertyMetadata(BarShape.Pill, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public BarShape Shape { get => (BarShape)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }

    /// <summary>Takes a size at once, for a picture of the shape.</summary>
    public void Become(Size size, double radius)
    {
        (_width.Target, _foot.Target, _height.Target, _radius.Target) = (size.Width, size.Width, size.Height, radius);
        Settle();
    }


    /// <summary>Flows to a new size.</summary>
    public void Flow(Size size, double radius, double bounce, double stiffness = 240)
    {
        (_width.Target, _foot.Target, _height.Target, _radius.Target) = (size.Width, size.Width, size.Height, radius);
        (_bounce, _stiffness) = (bounce, stiffness);
        InvalidateMeasure();
        Move();
    }

    /// <summary>The surface reaches for the mouse, before anything opens.</summary>
    public void Swell(bool on)
    {
        _swelling = on;
        _sag.Target = on ? 9 : 0;
        if (on) (_sagX.Value, _sagX.Speed, _sagWidth.Target) = (Mouse.GetPosition(this).X - ActualWidth / 2, 0, 46);
        Move();
    }

    /// <summary>Lets the drop go: the swelling runs out over the whole width.</summary>
    public void Release()
    {
        _swelling = false;
        (_sag.Target, _sagX.Target, _sagWidth.Target) = (0, 0, 400);
        _sag.Speed += 260;
        // It first gathers in the middle and then spreads out.
        _foot.Speed -= 500;
        Move();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_swelling) return;
        _sagX.Target = e.GetPosition(this).X - ActualWidth / 2;
        Move();
    }

    private void Move()
    {
        if (!SystemParameters.ClientAreaAnimation) // Windows "Animation effects" is off
        {
            _sag.Target = 0;
            Settle();
            return;
        }
        if (_moving) return;
        _moving = true;
        _last = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void Settle()
    {
        _width.Settle();
        _foot.Settle();
        _height.Settle();
        _radius.Settle();
        _sag.Settle();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _last) return; // raised twice for the same frame
        var passed = _last == TimeSpan.Zero ? 1 / 60.0 : Math.Min((now - _last).TotalSeconds, 0.05);
        _last = now;
        Advance(passed);
        if (IsAtRest)
        {
            CompositionTarget.Rendering -= OnFrame;
            _moving = false;
            Settle();
            return;
        }
        Uncover();
        InvalidateVisual();
    }

    /// <summary>Moves on by some time, in small steps so that a slow frame cannot upset the springs.</summary>
    public void Advance(double seconds)
    {
        const double step = 1 / 480.0;
        for (; seconds > 0; seconds -= step)
        {
            var dt = Math.Min(step, seconds);
            _height.Step(dt, _stiffness, _bounce);
            _width.Step(dt, _stiffness * 0.8, _bounce * 0.8);
            _foot.Step(dt, _stiffness * 0.62, _bounce * 0.9); // the lower edge spreads last
            _radius.Step(dt, _stiffness, 0);
            // Falling water hangs lower; water that is pulled back up is hollow for a moment.
            var pull = _swelling ? 0 : Math.Clamp(_height.Speed * 0.022 * Math.Min(1, _bounce * 2), -0.08 * Math.Max(0, _height.Value - 30), 20);
            var target = _sag.Target;
            _sag.Target += pull;
            _sag.Step(dt, 260, 0.62);
            _sag.Target = target;
            _sagX.Step(dt, 200, 0.35);
            _sagWidth.Step(dt, 120, 0);
        }
    }

    public bool IsAtRest => !_swelling && _width.Resting && _foot.Resting && _height.Resting && _radius.Resting && _sag.Resting;
    public Size Current => new(Math.Max(1, _width.Value), Math.Max(1, _height.Value));

    /// <summary>Stays in the middle of the shape, and at its lower edge, while the shape moves.</summary>
    public UIElement? Middle { get; set; }
    public UIElement? Foot { get; set; }
    private readonly TranslateTransform _middleMove = new(), _footMove = new();

    // The content is laid out once, for the size the shape is going to. While it moves, the water only uncovers it:
    // laying out text and buttons again for every picture made the first moments of the fall stutter.
    private Size Goal => new(2 * Math.Ceiling(Math.Max(1, _width.Target) / 2), Math.Ceiling(Math.Max(1, _height.Target)));

    protected override Size MeasureOverride(Size available)
    {
        Child?.Measure(Goal);
        return new Size(double.IsInfinity(available.Width) ? _width.Target : available.Width, double.IsInfinity(available.Height) ? _height.Target : available.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        Child?.Arrange(new Rect(new Point(Math.Round(size.Width / 2) - Goal.Width / 2, 0), Goal));
        Uncover();
        return size;
    }

    /// <summary>Shows the part of the content that is inside the shape now.</summary>
    private void Uncover()
    {
        if (Child is null) return;
        Child.Clip = _moving ? Outline(Goal.Width / 2) : null;
        var behind = _moving ? _height.Value - _height.Target : 0;
        (_middleMove.Y, _footMove.Y) = (behind / 2, behind);
        if (Middle is not null && Middle.RenderTransform != _middleMove) Middle.RenderTransform = _middleMove;
        if (Foot is not null && Foot.RenderTransform != _footMove) Foot.RenderTransform = _footMove;
    }

    protected override void OnRender(DrawingContext context)
    {
        var pen = Stroke is null ? null : new Pen(Stroke, 1);
        context.DrawGeometry(Fill, pen, Outline(Math.Round(ActualWidth / 2)));
    }

    /// <summary>The shape around a vertical line at <paramref name="middle"/>, with its top at 0.5.</summary>
    private StreamGeometry Outline(double middle)
    {
        const double round = 0.5523; // turns two control points into a quarter circle
        var notch = Shape == BarShape.Notch;
        const double flare = 9; // where a notch runs out into the edge of the screen
        double top = notch ? -1 : 0.5, half = Math.Max(8, _width.Value / 2 - 0.5), bottom = 0.5 + Math.Max(8, _height.Value - 1);
        var r = Math.Clamp(_radius.Value * (Shape == BarShape.Block ? 0.4 : 1), 4, (bottom - top) / 2);
        // The sides can only lean as far as there is straight side to bend; a low shape has none.
        var lean = (bottom - top - 2 * r) * 0.35;
        var foot = Math.Max(8, half + Math.Clamp((_foot.Value - _width.Value) / 2, -lean, lean));
        double rt = Math.Min(r, half), rb = Math.Min(r, foot), c = 1 - round;
        double sideTop = top + (notch ? flare : rt), sideBottom = bottom - rb, bend = (sideBottom - sideTop) * 0.5;

        // The swelling needs a straight piece of edge to stand on.
        var flat = Math.Max(1, foot - rb);
        var reach = Math.Clamp(_sagWidth.Value, 1, flat);
        var x = Math.Clamp(_sagX.Value, -(flat - reach), flat - reach);
        var edge = foot - rb;

        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            Point P(double dx, double y) => new(middle + dx, y);
            if (notch)
            {
                g.BeginFigure(P(-half - flare, top), true, true);
                g.LineTo(P(half + flare, top), true, true);
                g.BezierTo(P(half + flare * c, top), P(half, top + flare * c), P(half, sideTop), true, true);
            }
            else
            {
                g.BeginFigure(P(-half + rt, top), true, true);
                g.LineTo(P(half - rt, top), true, true);
                g.BezierTo(P(half - rt * c, top), P(half, top + rt * c), P(half, sideTop), true, true);
            }
            g.BezierTo(P(half, sideTop + bend), P(foot, sideBottom - bend), P(foot, sideBottom), true, true);
            g.BezierTo(P(foot, bottom - rb * c), P(foot - rb * c, bottom), P(edge, bottom), true, true);
            g.LineTo(P(x + reach, bottom), true, true);
            g.BezierTo(P(x + reach * 0.5, bottom), P(x + reach * 0.45, bottom + _sag.Value), P(x, bottom + _sag.Value), true, true);
            g.BezierTo(P(x - reach * 0.45, bottom + _sag.Value), P(x - reach * 0.5, bottom), P(x - reach, bottom), true, true);
            g.LineTo(P(-edge, bottom), true, true);
            g.BezierTo(P(-foot + rb * c, bottom), P(-foot, bottom - rb * c), P(-foot, sideBottom), true, true);
            g.BezierTo(P(-foot, sideBottom - bend), P(-half, sideTop + bend), P(-half, sideTop), true, true);
            if (notch) g.BezierTo(P(-half, top + flare * c), P(-half - flare * c, top), P(-half - flare, top), true, true);
            else g.BezierTo(P(-half, top + rt * c), P(-half + rt * c, top), P(-half + rt, top), true, true);
        }
        shape.Freeze();
        return shape;
    }
}
