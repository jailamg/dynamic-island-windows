using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Ai;

namespace DynamicIsland;

public enum View { Home, Chat, Calendar, Timer, Files }

/// <summary>The island itself: its shape, what it says while closed, and moving between its views.</summary>
public partial class IslandWindow : Window
{
    private const int OpenKey = 1, SelectionKey = 2, ScreenshotKey = 3;
    private const double OpenWidth = 618, PeekWidth = 400, TallestView = 440;

    private static readonly Brush Working = Frozen("#FF9F0A"), Ready = Frozen("#30D158"), Failed = Frozen("#FF453A");

    private readonly Settings _settings;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _hover = new();
    private Size _shape;
    private string _pillKind = "";
    /// <summary>Getting text or a picture from the screen: the island stays out of the way.</summary>
    private bool _capturing;
    /// <summary>A file is being dragged out, or a file window is open: the island stays open.</summary>
    private bool _dragging, _choosing;
    private SettingsWindow? _settingsWindow;
    private bool _open, _peeking;
    private View _view = View.Home;
    /// <summary>What the closed pill says instead of the time until the island is opened, and the view to open then.</summary>
    private (string Text, Brush Dot, View? Open)? _notice;

    public IslandWindow(Settings settings)
    {
        InitializeComponent();
        (Island.Middle, Island.Foot) = (Pill, Bottom);
        foreach (UIElement row in PeekRows.Children) row.CacheMode = new BitmapCache { SnapsToDevicePixels = true }; // fading and moving it is then cheap
        _settings = settings;
        _provider = Providers.All.FirstOrDefault(p => p.Id == settings.Provider) ?? Providers.All[0];
        ShowLook();
        ShowProvider();
        ShowShelf();
        ShowTimer();
        foreach (var (label, prompt) in CalendarActions) CalendarAsk.Children.Add(Chip(label, async () => await AskAboutCalendarAsync(label, prompt)));
        CalendarAsk.Children.Add(Chip("Ask something else", AttachCalendar));

        _media = new MediaControl(Dispatcher);
        _media.Changed += ShowMedia;
        _ = _media.StartAsync();

        _calendar.Changed += ShowCalendar;
        RefreshCalendar();
        ShowCalendar();

        _clock.Tick += (_, _) => Tick();
        _clock.Start();
        ShowPill();

        Loaded += (_, _) => Place();
        SourceInitialized += OnSourceInitialized;
        Deactivated += (_, _) => { if (_settingsWindow is null && !_dragging && !_choosing) Collapse(); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        PreviewKeyDown += OnKey;
        PreviewTextInput += OnType;

        // A short wait, so the mouse can pass on its way to a browser tab.
        Island.MouseEnter += (_, _) => { if (!_open) { ShapePill(); if (!_peeking) { Island.Swell(true); PreparePeek(); } Hover(240); } };
        Island.MouseLeave += (_, _) => { if (!_open) { Island.Swell(false); ShapePill(); Hover(160); } };
        _hover.Tick += (_, _) => { _hover.Stop(); ShowPeek(Island.IsMouseOver); };
#if DEBUG
        // Plays the hover animation by itself, to measure it without using the mouse.
        if (Environment.GetEnvironmentVariable("ISLAND_DEMO") is not null)
        {
            var demo = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
            demo.Tick += async (_, _) =>
            {
                if (_peeking) { ShowPeek(false); return; }
                Island.Swell(true);
                PreparePeek();
                await Task.Delay(240);
                ShowPeek(true);
            };
            demo.Start();
        }
#endif
    }

    // ---- Look ----

    private void ShowLook()
    {
        var look = Look.From(_settings);
        // The window's own colours go before the ones in App.xaml, so Settings keeps its dark look.
        foreach (var key in _lookKeys) Resources.Remove(key);
        _lookKeys = [];
        foreach (var (key, colour) in look.Palette())
        {
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            Resources[key] = brush;
            _lookKeys.Add(key);
        }
        Island.Fill = look.Fill();
        Island.Shape = look.Shape;
        Island.Margin = new Thickness(0, look.Shape == BarShape.Notch ? 0 : 6, 0, 0); // a notch hangs from the edge of the screen
    }

    private List<string> _lookKeys = [];

    /// <summary>After a change in Settings: what was made in code is made again in the new colours.</summary>
    private void ChangeLook()
    {
        ShowLook();
        ShowShelf();
        ShowCalendar();
        ShowTimer();
        ShowPill();
    }

    private static TextBlock Coloured(TextBlock text, string colour)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, colour);
        return text;
    }

    // ---- Window, hotkey ----

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.HideFromAltTab(hwnd);
        HwndSource.FromHwnd(hwnd).AddHook(OnMessage);
        if (RegisterHotkeys() is { } taken)
            Notify($"{taken} is in use", Failed);
        else if (!_settings.IsReady(_provider))
            Notify("Click to set up AI", Working, View.Chat);
    }

    /// <summary>Returns the first shortcut that another program already uses, or null.</summary>
    private string? RegisterHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        (int Id, string Name)[] wanted =
        [
            (OpenKey, Hotkeys.All.ContainsKey(_settings.Hotkey) ? _settings.Hotkey : Hotkeys.Default),
            (SelectionKey, _settings.SelectionHotkey), (ScreenshotKey, _settings.ScreenshotHotkey),
        ];
        foreach (var (id, _) in wanted) Native.UnregisterHotKey(hwnd, id);
        string? taken = null;
        foreach (var (id, name) in wanted)
            if (Hotkeys.All.TryGetValue(name, out var h) && !Native.RegisterHotKey(hwnd, id, h.Modifiers, h.Key)) taken ??= name;
        return taken;
    }

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Native.WmHotkey)
        {
            if (wParam == SelectionKey) _ = AskAboutSelectionAsync();
            else if (wParam == ScreenshotKey) _ = AskAboutScreenAsync();
            else if (_open && IsActive) Collapse();
            else if (!_capturing) Expand();
            handled = true;
        }
        return 0;
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Place);

    private void Place()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = 0;
    }

    private void Tick()
    {
        // Stay out of the way of games, videos and presentations.
        Island.Visibility = _capturing || (!_open && Native.FullScreenAppRunning()) ? Visibility.Hidden : Visibility.Visible;

        if (_timer.CheckFinished())
        {
            StartAlarm();
            ShowTimer();
        }
        TickCalendar();
        if (_alarmStops != 0 && Environment.TickCount64 > _alarmStops) StopAlarm();
        if (_timer.State == TimerState.Running) ShowTimerProgress();
        if (_open) ShowClock(); else ShowPill();
    }

    // ---- Closed ----

    private void Notify(string text, Brush dot, View? open = null)
    {
        if (_open) return;
        _notice = (text, dot, open);
        ShowPill();
    }

    private void ShowPill()
    {
        // Most urgent first: timer done, calendar, AI news, song, clock. A running timer is shown next to any of them.
        var song = _media.Current is { Playing: true } playing ? playing : null;
        var (kind, text, dot) =
            _dropHint ? ("drop", "Drop to keep here", Ready)
            : _timer.State == TimerState.Finished ? ("timer", "Time's up", Working)
            : _reminding is { } soon ? ("event", CalendarFeed.Reminder(soon.Entry, DateTime.Now), (Brush)FindResource("Red"))
            : _notice is { } notice ? (notice.Text, notice.Text, notice.Dot)
            : song is not null ? (song.Title, song.Artist.Length > 0 ? $"{song.Title} · {song.Artist}" : song.Title, Ready)
            : ("clock", DateTime.Now.ToString("HH:mm"), (Brush)FindResource("Muted"));
        var cover = song?.Art is not null && kind == song.Title;
        var news = kind != _pillKind;
        _pillKind = kind;
        PillText.Text = text;
        Dot.Fill = dot;
        Dot.Visibility = cover ? Visibility.Collapsed : Visibility.Visible;
        PillCover.Visibility = cover ? Visibility.Visible : Visibility.Collapsed;
        PillArt.ImageSource = cover ? song!.Art : null;
        PillTimer.Text = _timer.Text;
        PillTimer.Opacity = _timer.State == TimerState.Paused ? 0.55 : 1;
        PillTimer.Visibility = _timer.State is TimerState.Running or TimerState.Paused ? Visibility.Visible : Visibility.Collapsed;
        if (_open) return;
        if (_peeking) { FillPeek(); return; }
        if (news) Motion.Enter(PillContent, 0, 7, 300);
        // Runs every tick, so move only when the size really changes.
        if (Math.Abs(PillSize().Width - _shape.Width) > 1) ShapePill();
    }

    private Size PillSize()
    {
        PillContent.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = Math.Max(110, PillContent.DesiredSize.Width + 38);
        return Island.IsMouseOver ? new Size(width + 14, 38) : new Size(width, 34);
    }

    private void ShapePill()
    {
        if (!_peeking) Shape(PillSize(), Island.IsMouseOver ? 19 : 17, Island.Current.Height > 60 ? 0.3 : 0.6); // on the way back it must not get thinner than its text
    }

    private void Hover(int wait)
    {
        _hover.Interval = TimeSpan.FromMilliseconds(wait);
        _hover.Stop();
        _hover.Start();
    }

    /// <summary>Gets the quick look ready, unseen, while the drop is still swelling. Then nothing is left to do when it falls.</summary>
    private void PreparePeek() => Dispatcher.BeginInvoke(() =>
    {
        if (_open || _peeking) return;
        Peek.BeginAnimation(OpacityProperty, null);
        Peek.Opacity = 0;
        Peek.IsHitTestVisible = false;
        Peek.Visibility = Visibility.Visible;
        FillPeekText();
        Island.UpdateLayout();
    }, DispatcherPriority.Background);

    private void ShowPeek(bool show)
    {
        if (_open || show == _peeking || (show && (_capturing || _dropHint || _settingsWindow is not null))) return;
        _peeking = show;
        // Both stay in place and fade across each other, so the drop is never empty.
        Pill.IsHitTestVisible = !show;
        Peek.IsHitTestVisible = show;
        Peek.Visibility = Visibility.Visible;
        if (show)
        {
            Motion.To(PillContent, OpacityProperty, 0, 110);
            Peek.BeginAnimation(OpacityProperty, null);
            Peek.Opacity = 1;
            FillPeek();
            Island.Release();
            // The rows come down with the water, one after the other.
            for (var i = 0; i < PeekRows.Children.Count; i++) Motion.Enter(PeekRows.Children[i], 0, -16, 460, 50 + 45 * i);
        }
        else
        {
            Motion.To(Peek, OpacityProperty, 0, 110);
            Motion.Enter(PillContent, 0, 6, 320, 70);
            ShapePill();
        }
    }

    private void FillPeek()
    {
        FillPeekText();
        // Measured with all the room it wants: the island around it is still small.
        Peek.Measure(new Size(PeekWidth, double.PositiveInfinity));
        var size = new Size(PeekWidth, Math.Ceiling(Peek.DesiredSize.Height) + 2);
        if (Math.Abs(size.Height - _shape.Height) > 1 || size.Width != _shape.Width) Shape(size, 28, 0.62, 170);
    }

    private void FillPeekText()
    {
        var now = DateTime.Now;
        PeekTime.Text = now.ToString("HH:mm");
        PeekDate.Text = LongDate(now);
        PeekTimer.Text = _timer.State switch { TimerState.Idle => "", TimerState.Finished => "Time's up", _ => _timer.Text };
        var song = _media.Current;
        PeekSong.Visibility = song is null ? Visibility.Collapsed : Visibility.Visible;
        (PeekTitle.Text, PeekArtist.Text, PeekArt.ImageSource, PeekToggle.Content) = (song?.Title, song?.Artist, song?.Art, song?.Playing == true ? "\uE769" : "\uE768");
        var next = _calendar.Upcoming(now).FirstOrDefault();
        (PeekEvent.Text, PeekEvent.Foreground) = _notice is { } notice ? (notice.Text, (Brush)FindResource("Text"))
            : next is null ? ("", null) : ($"{CalendarFeed.When(next, now)} · {next.Title}", (Brush)FindResource("Red"));
        PeekEvent.Visibility = PeekEvent.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string LongDate(DateTime day) => day.ToString("dddd, d MMMM", System.Globalization.CultureInfo.InvariantCulture);

    // ---- Open ----

    public void Expand() => Expand(null);

    private void Expand(View? view)
    {
        if (_settingsWindow is not null) { _settingsWindow.Activate(); return; }
        if (_open)
        {
            if (view is { } other) ShowView(other);
            Activate();
            return;
        }
        view ??= _timer.State == TimerState.Finished ? View.Timer : _reminding is not null ? View.Calendar : _notice?.Open;
        _hover.Stop();
        (_open, _peeking, _notice) = (true, false, null);
        if (_calendar.Soon(DateTime.Now, _settings.RemindBefore) is { } soon) _calendar.MarkSeen(soon, DateTime.Now);
        _reminding = null;
        StopAlarm();
        Island.Visibility = Visibility.Visible;
        Island.Swell(false);
        Pill.Visibility = Peek.Visibility = Visibility.Collapsed;
        Panel.Visibility = Visibility.Visible;
        ShowClock();
        ShowCalendar();
        if (Environment.TickCount64 - _calendarRead > 120_000) RefreshCalendar();
        ShowView(view ?? _view, opening: true);
        Motion.Enter(Panel, 0, -10, 420, 60);
        Activate();
        Dispatcher.BeginInvoke(() => Input.Focus(), DispatcherPriority.Input);
    }

    private void Collapse()
    {
        if (!_open) return;
        _open = false;
        if (_reply is not null) _notice = ($"{Names(Asked())} answering…", Working, View.Chat);
        if (_timer.State == TimerState.Finished) { StopAlarm(); _timer.Cancel(); ShowTimer(); }
        ShowAiRow(false);
        Panel.BeginAnimation(OpacityProperty, null);
        Panel.Opacity = 0;
        Panel.Visibility = Visibility.Collapsed;
        Pill.Visibility = Visibility.Visible;
        Pill.IsHitTestVisible = true;
        _shape = default; // coming from the open size
        ShowPill();
        Motion.Enter(PillContent, 0, 6, 300, 120);
    }

    private void ShowView(View view, bool opening = false)
    {
        var from = _view;
        _view = view;
        for (var i = 0; i < ViewHost.Children.Count; i++) ViewHost.Children[i].Visibility = i == (int)view ? Visibility.Visible : Visibility.Collapsed;
        ((RadioButton)Nav.Children[(int)view]).IsChecked = true;
        NewChat.Visibility = view == View.Chat && Messages.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_open) return;
        if (view == View.Calendar) ShowCalendar();
        MarkNav(opening ? 0 : 420);
        ResizeOpen(Motion.Bouncy);
        if (!opening && from != view) Motion.Enter(ViewHost, view > from ? 36 : -36, 0, 420);
        if (view == View.Chat) Scroll.ScrollToEnd();
    }

    private void MarkNav(int ms)
    {
        Panel.UpdateLayout();
        var item = (FrameworkElement)Nav.Children[(int)_view];
        var x = item.TranslatePoint(default, Nav).X;
        Motion.To(NavMark, WidthProperty, item.ActualWidth, Math.Max(ms, 1), Motion.Bouncy, ms == 0 ? item.ActualWidth : NavMark.ActualWidth);
        Motion.To(NavMove, TranslateTransform.XProperty, x, Math.Max(ms, 1), Motion.Bouncy);
    }

    /// <summary>Makes the island fit what it shows.</summary>
    private void ResizeOpen(Spring? ease = null)
    {
        if (!_open) return;
        Panel.UpdateLayout();
        var view = (ScrollViewer)ViewHost.Children[(int)_view];
        var rest = Header.DesiredSize.Height + Bottom.DesiredSize.Height + 2;
        var wanted = ((FrameworkElement)view.Content).DesiredSize.Height;
        var room = Math.Min(TallestView, SystemParameters.WorkArea.Height - 12 - rest); // a small screen shows less at once
        // No scrollbar flashing by while the island grows
        view.VerticalScrollBarVisibility = wanted > room + 1 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        var size = new Size(OpenWidth, Math.Ceiling(rest + Math.Min(wanted, room)));
        if (size != _shape) Shape(size, 30, ease == Motion.Bouncy ? 0.42 : 0, 200);
    }

    private void Shape(Size size, double radius, double bounce, double stiffness = 240)
    {
        _shape = size;
        Island.Flow(size, radius, bounce, stiffness);
    }

    private void ShowClock()
    {
        HomeTime.Text = DateTime.Now.ToString("HH:mm");
        HomeDate.Text = LongDate(DateTime.Now);
    }

    // ---- Settings ----

    public void OpenSettings() => OpenSettings(SettingsPage.Ai);

    public void OpenSettings(SettingsPage page, string? provider = null)
    {
        if (_settingsWindow is not null) { _settingsWindow.ShowPage(page); _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(_settings, page, provider) { TryShortcuts = RegisterHotkeys, LookChanged = ChangeLook };
        ShowPeek(false);
        Collapse();
        var calendars = _settings.Calendars.ToList();
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            _provider = Providers.All.FirstOrDefault(p => p.Id == _settings.Provider) ?? _provider;
            ShowProvider();
            if (!calendars.SequenceEqual(_settings.Calendars)) RefreshCalendar();
            ShowCalendar();
            ShowPill();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the choice still applies until the app closes */ }
    }

    // ---- Events ----

    private void Pill_Click(object sender, RoutedEventArgs e) => Expand();
    private void Peek_Click(object sender, MouseButtonEventArgs e) => Expand();
    private void Close_Click(object sender, RoutedEventArgs e) => Collapse();
    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings(SettingsPage.Ai, _provider.Id);
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_open && Nav.Children.IndexOf((UIElement)sender) is var i && i != (int)_view) ShowView((View)i);
    }

    /// <summary>Cards and shortcuts name their view in Tag.</summary>
    private void Go_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // a button on a card must not press the card too
        Expand(Enum.Parse<View>((string)((FrameworkElement)sender).Tag));
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!_open) return;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (e.Key == Key.Escape) { if (AiRow.Visibility == Visibility.Visible) ShowAiRow(false); else Collapse(); }
        else if (ctrl && e.Key == Key.Tab) ShowView((View)(((int)_view + (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 4 : 1)) % 5));
        else if (ctrl && e.Key == Key.N) StartNewChat();
        else return;
        e.Handled = true;
    }

    /// <summary>Typing always goes to the question, wherever the focus is.</summary>
    private void OnType(object sender, TextCompositionEventArgs e)
    {
        if (!_open || Keyboard.FocusedElement is TextBox || string.IsNullOrWhiteSpace(e.Text) || char.IsControl(e.Text[0])) return;
        Input.Focus();
        Input.AppendText(e.Text);
        Input.CaretIndex = Input.Text.Length;
        e.Handled = true;
    }

    private Button Chip(string text, Action action, string? name = null)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("Chip") };
        System.Windows.Automation.AutomationProperties.SetName(button, name ?? text);
        button.Click += (_, e) => { e.Handled = true; action(); };
        return button;
    }

    private TextBlock Words(string text, string color, double size = 13) => new()
    {
        Text = text, Foreground = (Brush)FindResource(color), FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static void OpenLink(string link) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true });

    private static Brush Frozen(string color)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }
}
