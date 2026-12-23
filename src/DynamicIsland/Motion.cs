using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland;

/// <summary>A damped spring: quick at first, a little past the target, then settled.</summary>
public sealed class Spring(double bounce) : IEasingFunction
{
    // bounce 0 stops softly without passing the target.
    private readonly double _damping = 7.5, _frequency = bounce * 9;

    public double Ease(double t)
    {
        if (t >= 1) return 1;
        var wave = _frequency < 0.01 ? 1 + _damping * t : Math.Cos(_frequency * t) + _damping / _frequency * Math.Sin(_frequency * t);
        return 1 - Math.Exp(-_damping * t) * wave;
    }
}

/// <summary>Animations that respect the Windows "Animation effects" setting.</summary>
public static class Motion
{
    public static readonly Spring Bouncy = new(0.75), Calm = new(0);

    public static void To(IAnimatable target, DependencyProperty property, double to, int ms, Spring? ease = null, double? from = null, int delay = 0)
    {
        if (!SystemParameters.ClientAreaAnimation) (ms, delay) = (1, 0);
        target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            From = from, EasingFunction = ease ?? Calm, BeginTime = TimeSpan.FromMilliseconds(delay),
        });
    }

    /// <summary>Fades in while moving into place from (x, y).</summary>
    public static void Enter(UIElement element, double x, double y, int ms = 380, int delay = 0)
    {
        var move = new TranslateTransform(x, y);
        element.RenderTransform = move;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 0;
        To(element, UIElement.OpacityProperty, 1, ms * 2 / 3, delay: delay);
        To(move, TranslateTransform.XProperty, 0, ms, delay: delay);
        To(move, TranslateTransform.YProperty, 0, ms, delay: delay);
    }

    /// <summary>Slowly fades in and out, for something that is going on.</summary>
    public static void Pulse(UIElement element, bool on)
    {
        if (!on || !SystemParameters.ClientAreaAnimation) { element.BeginAnimation(UIElement.OpacityProperty, null); element.Opacity = 1; return; }
        var pulse = new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(750)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(pulse, 24); // light on the processor
        element.BeginAnimation(UIElement.OpacityProperty, pulse);
    }
}
