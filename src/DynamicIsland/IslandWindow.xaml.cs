using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Ai;

namespace DynamicIsland;

public partial class IslandWindow : Window
{
    private const int HotkeyId = 1;
    private const double OpenWidth = 600, EmptyHeight = 150, ChatHeight = 520, MediaHeight = 54;

    private static readonly Brush Working = Frozen("#FF9F0A"), Ready = Frozen("#30D158"), Failed = Frozen("#FF453A");
    private static readonly Brush UserBubble = Frozen("#0A5CC2");

    private readonly Settings _settings;
    private readonly List<ChatTurn> _history = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CountdownTimer _timer = new();
    private readonly MediaControl _media;
    private readonly System.Media.SoundPlayer _alarm = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav"));
    private long _alarmStops;
    private double _pillWidth;
    private CancellationTokenSource? _reply;
    private SettingsWindow? _settingsWindow;
    private IChatProvider _provider;
    private bool _open;
    /// <summary>What the closed pill says instead of the time, until the island is opened again.</summary>
    private (string Text, Brush Dot)? _notice;

    public IslandWindow(Settings settings)
    {
        InitializeComponent();
        _settings = settings;
        _provider = Providers.All.FirstOrDefault(p => p.Id == settings.Provider) ?? Providers.All[0];

        foreach (var p in Providers.All)
        {
            var tab = new RadioButton { Content = p.Name, Style = (Style)FindResource("ProviderTab"), IsChecked = p == _provider };
            tab.Checked += (_, _) => SelectProvider(p);
            Tabs.Children.Add(tab);
        }
        ShowProvider();

        _media = new MediaControl(Dispatcher);
        _media.Changed += ShowMedia;
        _ = _media.StartAsync();

        _clock.Tick += (_, _) => Tick();
        _clock.Start();
        ShowPill();

        Loaded += (_, _) => Place();
        SourceInitialized += OnSourceInitialized;
        Deactivated += (_, _) => { if (_settingsWindow is null) Collapse(); };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _open) { Collapse(); e.Handled = true; } };
        Island.MouseEnter += (_, _) => { if (!_open) ResizePill(160); };
        Island.MouseLeave += (_, _) => { if (!_open) ResizePill(160); };
    }

    // ---- Window, hotkey ----

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.HideFromAltTab(hwnd);
        HwndSource.FromHwnd(hwnd).AddHook(OnMessage);
        if (!RegisterHotkey(_settings.Hotkey))
            Notify($"{_settings.Hotkey} is in use", Failed);
        else if (!_settings.IsReady(_provider))
            Notify("Click to set up AI", Working);
    }

    private bool RegisterHotkey(string name)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.UnregisterHotKey(hwnd, HotkeyId);
        var (modifiers, key) = Hotkeys.All.TryGetValue(name, out var h) ? h : Hotkeys.All[Hotkeys.Default];
        return Native.RegisterHotKey(hwnd, HotkeyId, modifiers, key);
    }

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Native.WmHotkey)
        {
            if (_open) Collapse(); else Expand();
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
        Island.Visibility = !_open && Native.FullScreenAppRunning() ? Visibility.Hidden : Visibility.Visible;

        if (_timer.CheckFinished())
        {
            StartAlarm();
            ShowTimer();
        }
        if (_alarmStops != 0 && Environment.TickCount64 > _alarmStops) StopAlarm();
        if (_timer.State == TimerState.Running) TimerText.Text = _timer.Text;
        if (!_open) ShowPill();
    }

    // ---- Open, close, pill ----

    public void Expand()
    {
        if (_settingsWindow is not null) { _settingsWindow.Activate(); return; }
        _open = true;
        _notice = null;
        StopAlarm();
        Island.Visibility = Visibility.Visible;
        Pill.Visibility = Visibility.Collapsed;
        Panel.Visibility = Visibility.Visible;
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { BeginTime = TimeSpan.FromMilliseconds(90) });
        ResizeOpen();
        Activate();
        Dispatcher.BeginInvoke(() => Input.Focus(), DispatcherPriority.Input);
    }

    private void Collapse()
    {
        if (!_open) return;
        _open = false;
        if (_reply is not null) _notice = ($"{_provider.Name} is answering…", Working);
        if (_timer.State == TimerState.Finished) { StopAlarm(); _timer.Cancel(); ShowTimer(); }
        Panel.BeginAnimation(OpacityProperty, null);
        Panel.Opacity = 0;
        Panel.Visibility = Visibility.Collapsed;
        Pill.Visibility = Visibility.Visible;
        _pillWidth = 0; // coming from the open size
        ShowPill();
    }

    private void Notify(string text, Brush dot)
    {
        if (_open) return;
        _notice = (text, dot);
        ShowPill();
    }

    private void ShowPill()
    {
        // Most urgent first: timer done, AI news, song, clock. A running timer is shown next to any of them.
        (PillText.Text, Dot.Fill) =
            _timer.State == TimerState.Finished ? ("Time's up", Working)
            : _notice is { } notice ? notice
            : _media.Current is { Playing: true } song ? (song.Artist.Length > 0 ? $"{song.Title} · {song.Artist}" : song.Title, Ready)
            : (DateTime.Now.ToString("HH:mm"), (Brush)FindResource("Muted"));
        PillTimer.Text = _timer.Text;
        PillTimer.Opacity = _timer.State == TimerState.Paused ? 0.55 : 1;
        PillTimer.Visibility = _timer.State is TimerState.Running or TimerState.Paused ? Visibility.Visible : Visibility.Collapsed;

        // Runs every tick, so animate only when the size really changes.
        if (Math.Abs(PillWidth() - _pillWidth) > 1) ResizePill(380);
    }

    private void ResizePill(int ms)
    {
        _pillWidth = PillWidth();
        if (Island.IsMouseOver) Resize(_pillWidth + 14, 38, 19, ms); else Resize(_pillWidth, 34, 17, ms);
    }

    private double PillWidth()
    {
        var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
        PillText.Measure(any);
        PillTimer.Measure(any); // zero when hidden; includes its margin
        return Math.Max(110, PillText.DesiredSize.Width + PillTimer.DesiredSize.Width + 56);
    }

    private void ResizeOpen()
    {
        // A tall draft message makes the empty panel grow with it.
        var draft = Math.Max(0, Math.Min(Input.ActualHeight, 110) - 22);
        var media = MediaRow.Visibility == Visibility.Visible ? MediaHeight : 0;
        Resize(OpenWidth, media + (Messages.Children.Count == 0 ? EmptyHeight + draft : ChatHeight), 28, 420);
    }

    private void Resize(double width, double height, double radius, int ms)
    {
        Island.CornerRadius = new CornerRadius(radius);
        if (!SystemParameters.ClientAreaAnimation) ms = 1; // Windows "Animation effects" is off
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = _open ? 0.25 : 0.15 };
        Island.BeginAnimation(WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        Island.BeginAnimation(HeightProperty, new DoubleAnimation(height, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
    }

    // ---- Media ----

    private void ShowMedia()
    {
        var song = _media.Current;
        var visible = song is not null ? Visibility.Visible : Visibility.Collapsed;
        var resize = MediaRow.Visibility != visible;
        MediaRow.Visibility = visible;
        if (song is not null)
        {
            MediaTitle.Text = song.Title;
            MediaArtist.Text = song.Artist;
            MediaArtist.Visibility = song.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            MediaArt.ImageSource = song.Art;
            MediaToggle.Content = song.Playing ? "\uE769" : "\uE768";
            MediaToggle.ToolTip = song.Playing ? "Pause" : "Play";
            MediaToggle.IsEnabled = song.CanToggle;
            MediaPrevious.IsEnabled = song.CanPrevious;
            MediaNext.IsEnabled = song.CanNext;
        }
        if (!_open) ShowPill(); else if (resize) ResizeOpen();
    }

    private async void MediaPrevious_Click(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    private async void MediaToggle_Click(object sender, RoutedEventArgs e) => await _media.ToggleAsync();
    private async void MediaNext_Click(object sender, RoutedEventArgs e) => await _media.NextAsync();

    // ---- Timer ----

    private void ShowTimer()
    {
        var state = _timer.State;
        TimerSetup.Visibility = state == TimerState.Idle ? Visibility.Visible : Visibility.Collapsed;
        TimerActive.Visibility = state == TimerState.Idle ? Visibility.Collapsed : Visibility.Visible;
        TimerText.Text = state == TimerState.Finished ? "Time's up" : _timer.Text;
        TimerPause.Content = state == TimerState.Paused ? "Resume" : "Pause";
        TimerPause.Visibility = TimerAdd.Visibility = state == TimerState.Finished ? Visibility.Collapsed : Visibility.Visible;
        TimerCancel.Content = state == TimerState.Finished ? "Dismiss" : "Cancel timer";
        _clock.Interval = TimeSpan.FromMilliseconds(state == TimerState.Running ? 200 : 1000);
    }

    private void StartTimer(TimeSpan length)
    {
        _timer.Start(length);
        TimerMinutes.Clear();
        ShowTimer();
        Input.Focus();
    }

    private void StartAlarm()
    {
        _alarmStops = Environment.TickCount64 + 20_000;
        try { _alarm.PlayLooping(); }
        catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException) { System.Media.SystemSounds.Exclamation.Play(); }
    }

    private void StopAlarm()
    {
        if (_alarmStops == 0) return;
        _alarmStops = 0;
        _alarm.Stop();
    }

    private void TimerPreset_Click(object sender, RoutedEventArgs e) =>
        StartTimer(TimeSpan.FromMinutes(int.Parse((string)((Button)sender).Tag)));

    private void TimerStart_Click(object sender, RoutedEventArgs e)
    {
        if (CountdownTimer.ParseMinutes(TimerMinutes.Text) is { } length) StartTimer(length);
    }

    private void TimerMinutes_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        TimerStart_Click(sender, e);
    }

    private void TimerMinutes_TextChanged(object sender, TextChangedEventArgs e) =>
        TimerStart.IsEnabled = CountdownTimer.ParseMinutes(TimerMinutes.Text) is not null;

    private void TimerPause_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.State == TimerState.Paused) _timer.Resume(); else _timer.Pause();
        ShowTimer();
    }

    private void TimerAdd_Click(object sender, RoutedEventArgs e)
    {
        _timer.Add(TimeSpan.FromMinutes(1));
        ShowTimer();
    }

    private void TimerCancel_Click(object sender, RoutedEventArgs e)
    {
        StopAlarm();
        _timer.Cancel();
        ShowTimer();
        Input.Focus();
    }

    // ---- Chat ----

    private void SelectProvider(IChatProvider p)
    {
        _provider = p;
        _settings.Provider = p.Id;
        SaveSettings();
        ShowProvider();
        Input.Focus();
    }

    private void ShowProvider()
    {
        ModelName.Text = _settings.ModelFor(_provider) is { Length: > 0 } model ? model : "automatic model";
        Hint.Text = !_settings.IsReady(_provider)
            ? $"Add your {_provider.Name} API key in Settings first"
            : $"Ask {_provider.Name} anything";
    }

    private async Task SendAsync()
    {
        var text = Input.Text.Trim();
        if (text.Length == 0 || _reply is not null) return;
        if (!_settings.IsReady(_provider)) { OpenSettings(); return; }
        var key = _settings.KeyFor(_provider.Id) ?? "";

        var provider = _provider;
        var question = new ChatTurn(true, text);
        Input.Clear();
        AddBubble(text, fromUser: true);
        var status = AddNote($"{provider.Name} is thinking…");
        ResizeOpen();
        TextBox? bubble = null;
        var answer = new System.Text.StringBuilder();
        string? problem = null;
        var keep = true;

        using var reply = _reply = new CancellationTokenSource();
        SetBusy(true);
        try
        {
            await provider.StreamAsync(key, _settings.ModelFor(provider), [.. _history, question], piece =>
            {
                if (reply.IsCancellationRequested || piece.Length == 0) return;
                var follow = Scroll.VerticalOffset >= Scroll.ScrollableHeight - 24;
                if (bubble is null)
                {
                    Messages.Children.Remove(status);
                    bubble = AddBubble("", fromUser: false, provider.Name);
                }
                answer.Append(piece);
                bubble.AppendText(piece);
                if (follow) Scroll.ScrollToEnd();
            }, reply.Token);
        }
        catch (OperationCanceledException) { problem = "Stopped."; }
        catch (ChatException e) { problem = e.Message; keep = e.KeepPartial; }
        catch (Exception e) { problem = $"Something went wrong: {e.Message}"; keep = false; }

        // "New chat" during a reply clears the conversation; this reply no longer belongs to it.
        if (_reply != reply) return;
        _reply = null;
        SetBusy(false);

        Messages.Children.Remove(status);
        if (keep && answer.Length > 0)
        {
            _history.Add(question);
            _history.Add(new ChatTurn(false, answer.ToString()));
        }
        else if (Input.Text.Length == 0)
        {
            Input.Text = text; // nothing usable came back: hand the question back so it can be sent again
            Input.CaretIndex = text.Length;
        }
        if (problem is null && answer.Length == 0) problem = $"{provider.Name} sent an empty answer.";
        if (problem is not null) { AddNote(problem); Scroll.ScrollToEnd(); }
        Notify(problem is null ? $"{provider.Name} answered" : $"{provider.Name} needs a look", problem is null ? Ready : Failed);
    }

    private void SetBusy(bool busy)
    {
        Send.Content = busy ? "Stop" : "Send";
        Tabs.IsEnabled = !busy;
    }

    private TextBox AddBubble(string text, bool fromUser, string? name = null)
    {
        // A read-only TextBox, so the text can be selected and copied.
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Foreground = (Brush)FindResource("Text"), FontSize = 14,
        };
        // Let the wheel scroll the conversation instead of stopping at the bubble.
        box.PreviewMouseWheel += (_, e) => { Scroll.ScrollToVerticalOffset(Scroll.VerticalOffset - e.Delta / 2.0); e.Handled = true; };
        var content = new StackPanel();
        if (name is not null)
            content.Children.Add(new TextBlock { Text = name, Foreground = (Brush)FindResource("Muted"), FontSize = 11.5, Margin = new Thickness(2, 0, 0, 2) });
        content.Children.Add(box);
        Messages.Children.Add(new Border
        {
            Child = content, CornerRadius = new CornerRadius(16), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(0, 0, 0, 8),
            Background = fromUser ? UserBubble : (Brush)FindResource("Raised"), MaxWidth = 470,
            HorizontalAlignment = fromUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        });
        Scroll.ScrollToEnd();
        return box;
    }

    private TextBlock AddNote(string text)
    {
        var note = new TextBlock
        {
            Text = text, Foreground = (Brush)FindResource("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 0, 6, 10),
        };
        Messages.Children.Add(note);
        return note;
    }

    // ---- Settings ----

    public void OpenSettings()
    {
        if (_settingsWindow is not null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(_settings);
        Collapse();
        _settingsWindow.Closed += (_, _) =>
        {
            var saved = _settingsWindow.Saved;
            _settingsWindow = null;
            if (!saved) return;
            ShowProvider();
            if (!RegisterHotkey(_settings.Hotkey)) { Notify($"{_settings.Hotkey} is in use", Failed); return; }
            Expand();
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
    private void Close_Click(object sender, RoutedEventArgs e) => Collapse();
    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_reply is not null) _reply.Cancel(); else await SendAsync();
    }

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        var running = _reply;
        _reply = null;
        running?.Cancel();
        SetBusy(false);
        _history.Clear();
        Messages.Children.Clear();
        ResizeOpen();
        Input.Focus();
    }

    private async void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        await SendAsync();
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_open && Messages.Children.Count == 0) Dispatcher.BeginInvoke(() => { if (_open) ResizeOpen(); }, DispatcherPriority.Loaded);
    }

    private static Brush Frozen(string color)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }
}
