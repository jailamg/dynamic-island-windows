namespace DynamicIsland;

public enum TimerState { Idle, Running, Paused, Finished }

/// <summary>A countdown that stays right when the PC sleeps or its clock changes.</summary>
public sealed class CountdownTimer(Func<long>? milliseconds = null)
{
    private readonly Func<long> _now = milliseconds ?? (() => Environment.TickCount64);
    private long _end, _left;

    public TimerState State { get; private set; }

    /// <summary>The full length, with any time that was added.</summary>
    public TimeSpan Length { get; private set; }

    public TimeSpan Remaining => TimeSpan.FromMilliseconds(State switch
    {
        TimerState.Running => Math.Max(0, _end - _now()),
        TimerState.Paused => _left,
        _ => 0,
    });

    public void Start(TimeSpan length)
    {
        Length = length;
        Run((long)length.TotalMilliseconds);
    }

    private void Run(long left)
    {
        _end = _now() + left;
        State = TimerState.Running;
    }

    public void Pause()
    {
        if (State != TimerState.Running) return;
        _left = Math.Max(0, _end - _now());
        State = TimerState.Paused;
    }

    public void Resume()
    {
        if (State == TimerState.Paused) Run(_left);
    }

    public void Add(TimeSpan extra)
    {
        Length += extra;
        if (State == TimerState.Running) _end += (long)extra.TotalMilliseconds;
        else if (State == TimerState.Paused) _left += (long)extra.TotalMilliseconds;
    }

    public void Cancel() => State = TimerState.Idle;

    /// <summary>Returns true once, at the moment the time runs out.</summary>
    public bool CheckFinished()
    {
        if (State != TimerState.Running || _now() < _end) return false;
        State = TimerState.Finished;
        return true;
    }

    /// <summary>Rounded up, so a new 5-minute timer reads 5:00 and it reads 0:01 until the end.</summary>
    public string Text
    {
        get
        {
            var t = TimeSpan.FromSeconds(Math.Ceiling(Remaining.TotalSeconds));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{t.Minutes}:{t:ss}";
        }
    }

    /// <summary>Reads what the user typed as minutes: "15", "1.5" or "1,5". Null if it is not between 0 and 999.</summary>
    public static TimeSpan? ParseMinutes(string text) =>
        double.TryParse(text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out var m) && m is > 0 and <= 999
            ? TimeSpan.FromMinutes(m) : null;
}
