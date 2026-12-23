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
    private const int OpenKey = 1, SelectionKey = 2, ScreenshotKey = 3;
    private const double OpenWidth = 600, EmptyHeight = 150, ChatHeight = 520, MediaHeight = 54, AttachHeight = 88, ShelfHeight = 42, CalendarHeight = 42, AgendaHeight = 154;

    private static readonly Brush Working = Frozen("#FF9F0A"), Ready = Frozen("#30D158"), Failed = Frozen("#FF453A");
    private static readonly Brush UserBubble = Frozen("#0A5CC2");

    private readonly Settings _settings;
    private readonly List<ChatTurn> _history = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CountdownTimer _timer = new();
    private readonly MediaControl _media;
    private readonly CalendarFeed _calendar = new();
    private long _calendarRead;
    private DateTime _calendarShown;
    private (CalendarEntry Entry, bool Started)? _reminding;
    private readonly System.Media.SoundPlayer _alarm = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav"));
    private long _alarmStops;
    private double _pillWidth;
    private Attachment? _attachment;
    /// <summary>Getting text or a picture from the screen: the island stays out of the way.</summary>
    private bool _capturing;
    /// <summary>A file is being dragged out of the shelf: the island stays open until it is dropped.</summary>
    private bool _dragging;
    private readonly List<string> _files = [];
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

        _calendar.Changed += ShowCalendar;
        RefreshCalendar();

        _clock.Tick += (_, _) => Tick();
        _clock.Start();
        ShowPill();

        Loaded += (_, _) => Place();
        SourceInitialized += OnSourceInitialized;
        Deactivated += (_, _) => { if (_settingsWindow is null && !_dragging) Collapse(); };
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
        if (RegisterHotkeys() is { } taken)
            Notify($"{taken} is in use", Failed);
        else if (!_settings.IsReady(_provider))
            Notify("Click to set up AI", Working);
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
            else if (_open) Collapse();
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
        if (_timer.State == TimerState.Running) TimerText.Text = _timer.Text;
        if (!_open) ShowPill();
    }

    // ---- Open, close, pill ----

    public void Expand()
    {
        if (_settingsWindow is not null) { _settingsWindow.Activate(); return; }
        _open = true;
        _notice = null;
        if (_calendar.Soon(DateTime.Now, _settings.RemindBefore) is { } soon) _calendar.MarkSeen(soon, DateTime.Now);
        _reminding = null;
        ShowCalendar();
        if (Environment.TickCount64 - _calendarRead > 120_000) RefreshCalendar();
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
        // Most urgent first: timer done, calendar, AI news, song, clock. A running timer is shown next to any of them.
        (PillText.Text, Dot.Fill) =
            _dropHint ? ("Drop to keep here", Ready)
            : _timer.State == TimerState.Finished ? ("Time's up", Working)
            : _reminding is { } soon ? (CalendarFeed.Reminder(soon.Entry, DateTime.Now), Working)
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
        var shelf = ShelfRow.Visibility == Visibility.Visible ? ShelfHeight : 0;
        var calendar = CalendarRow.Visibility != Visibility.Visible ? 0 : CalendarHeight + (AgendaScroll.Visibility == Visibility.Visible ? AgendaHeight : 0);
        var attached = AttachRow.Visibility == Visibility.Visible ? AttachHeight : 0;
        var height = media + shelf + calendar + (Messages.Children.Count == 0 ? EmptyHeight + attached + draft : ChatHeight);
        Resize(OpenWidth, Math.Min(height, SystemParameters.WorkArea.Height - 12), 28, 420); // a small screen shows less of the chat
    }

    private void Resize(double width, double height, double radius, int ms)
    {
        Island.CornerRadius = new CornerRadius(radius);
        if (!SystemParameters.ClientAreaAnimation) ms = 1; // Windows "Animation effects" is off
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = _open ? 0.25 : 0.15 };
        Island.BeginAnimation(WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        Island.BeginAnimation(HeightProperty, new DoubleAnimation(height, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
    }

    // ---- Selected text and screenshots ----

    private sealed record Attachment(string? Text, FileAttachment? File, string? Name = null, (string Label, string Prompt)[]? OwnActions = null)
    {
        public (string Label, string Prompt)[] Actions => OwnActions ?? (File is null ? TextActions : ImageActions);
        /// <summary>What Send does when nothing is typed.</summary>
        public (string Label, string Prompt) Default => OwnActions is null && File is null ? TextActions[^1] : Actions[0];
    }

    private const string SameLanguage = "Answer in the language most of the event titles are in.";

    private static readonly (string Label, string Prompt)[] CalendarActions =
    [
        ("Today", "What do I have today? Mention the time and place of each event, and any that overlap. If there is nothing left today, say so and mention the next event. " + SameLanguage),
        ("This week", "Give me a short overview of my next 7 days, day by day. Point out busy days and events that overlap. " + SameLanguage),
        ("Free time", "When am I free in the next 5 days between 09:00 and 18:00? List the free times for each day. " + SameLanguage),
    ];

    private static readonly (string Label, string Prompt)[] TextActions =
    [
        ("Summarize", "Summarize this text briefly, in the same language as the text."),
        ("Translate", "Translate this text to Malay. If it is already in Malay, translate it to English. Give only the translation."),
        ("Fix writing", "Correct the spelling, grammar and wording of this text. Keep its language, meaning and tone. Give only the corrected text."),
        ("Explain", "Explain this text simply, in the same language as the text."),
    ];

    private static readonly (string Label, string Prompt)[] ImageActions =
    [
        ("Explain", "Explain briefly what this shows. If it shows an error, say how to fix it."),
        ("Summarize", "Summarize this briefly, in the language it is written in."),
        ("Read text", "Write out the text in this exactly as it is, and nothing else."),
        ("Translate", "Translate the text in this to Malay. If it is already in Malay, translate it to English. Give only the translation."),
    ];

    private async Task AskAboutSelectionAsync()
    {
        if (_capturing || _settingsWindow is not null) return;
        if (_open) { Input.Focus(); return; } // the island itself is in front: there is no other selection to read
        _capturing = true;
        string? text;
        try { text = await SelectedText.CopyAsync(); }
        finally { _capturing = false; }
        if (text is not null) Attach(new Attachment(text, null));
        Expand();
        if (text is null)
        {
            AddNote("No selected text was found. Select some text in another app first. If that app runs as administrator, copy the text and paste it here instead.");
            ResizeOpen();
            Scroll.ScrollToEnd();
        }
    }

    private async Task AskAboutScreenAsync()
    {
        if (_capturing || _settingsWindow is not null) return;
        _capturing = true;
        FileAttachment? image = null;
        string? problem = null;
        var wasOpen = _open;
        try
        {
            Collapse();
            Island.Visibility = Visibility.Hidden;
            await Task.Delay(120); // until the island is really gone from the screen
            image = await ScreenshotWindow.CaptureAsync();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            problem = "Windows did not allow a screenshot just now.";
        }
        finally { _capturing = false; Tick(); }
        if (image is not null) Attach(new Attachment(null, image));
        if (image is not null || problem is not null || wasOpen) Expand();
        if (problem is not null) { AddNote(problem); ResizeOpen(); }
    }

    private void Attach(Attachment? attachment)
    {
        _attachment = attachment;
        AttachRow.Visibility = attachment is null ? Visibility.Collapsed : Visibility.Visible;
        AttachActions.Children.Clear();
        AttachImage.ImageSource = null;
        if (attachment is not null)
        {
            AttachPicture.Visibility = attachment.File is { IsPdf: false } ? Visibility.Visible : Visibility.Collapsed;
            if (attachment.File is { } file)
            {
                if (!file.IsPdf) AttachImage.ImageSource = ReadImage(file, 300);
                AttachTitle.Text = attachment.Name ?? "Screenshot";
                AttachDetail.Text = "Choose an action or type a question";
            }
            else
            {
                AttachTitle.Text = $"{attachment.Name ?? "Selected text"} · {attachment.Text!.Length:N0} characters";
                AttachDetail.Text = Short(attachment.Text, 200);
            }
            foreach (var (label, prompt) in attachment.Actions)
            {
                var button = new Button { Content = label, Style = (Style)FindResource("FlatButton"), Background = (Brush)FindResource("Raised"), Margin = new Thickness(0, 0, 6, 0) };
                button.Click += async (_, _) => await SendAsync(label, prompt);
                AttachActions.Children.Add(button);
            }
        }
        if (_open) ResizeOpen();
    }

    private static System.Windows.Media.Imaging.BitmapImage ReadImage(FileAttachment image, int width)
    {
        var picture = new System.Windows.Media.Imaging.BitmapImage();
        picture.BeginInit();
        picture.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        picture.DecodePixelWidth = width;
        picture.StreamSource = new MemoryStream(image.Data);
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    /// <summary>One line, for previews.</summary>
    private static string Short(string text, int length)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= length ? line : line[..length].TrimEnd() + "…";
    }

    private void AttachRemove_Click(object sender, RoutedEventArgs e)
    {
        Attach(null);
        Input.Focus();
    }

    private async void Screenshot_Click(object sender, RoutedEventArgs e) => await AskAboutScreenAsync();

    // ---- Calendar ----

    private void RefreshCalendar()
    {
        _calendarRead = Environment.TickCount64;
        _ = _calendar.RefreshAsync(_settings.CalendarLinks());
    }

    private void TickCalendar()
    {
        var now = DateTime.Now;
        if (_settings.Calendars.Count > 0 && Environment.TickCount64 - _calendarRead > 600_000) RefreshCalendar();
        if (_open)
        {
            if (now.Minute != _calendarShown.Minute) ShowCalendar();
            return;
        }
        var soon = _calendar.Soon(now, _settings.RemindBefore);
        var next = soon is null ? ((CalendarEntry, bool)?)null : (soon, now >= soon.Start);
        if (next == _reminding) return;
        _reminding = next;
        if (next is not null) System.Media.SystemSounds.Asterisk.Play();
    }

    private void ShowCalendar()
    {
        var now = _calendarShown = DateTime.Now;
        var visible = _settings.Calendars.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var resize = CalendarRow.Visibility != visible;
        CalendarRow.Visibility = visible;
        var coming = _calendar.Upcoming(now).ToList();
        var next = coming.FirstOrDefault();
        CalendarNext.Text = next is not null ? $"{CalendarFeed.When(next, now)} · {next.Title}{(next.Place.Length > 0 ? $" · {next.Place}" : "")}"
            : !_calendar.Loaded ? "Reading your calendar…"
            : _calendar.Problem ?? $"Nothing in the next {CalendarFeed.Days} days";
        CalendarNext.ToolTip = CalendarNext.Text;
        CalendarJoin.Tag = next?.JoinUrl;
        CalendarJoin.Visibility = next?.JoinUrl is null ? Visibility.Collapsed : Visibility.Visible;
        CalendarAsk.IsEnabled = coming.Count > 0;

        Agenda.Children.Clear();
        if (_calendar.Problem is { } problem) AgendaLine(problem, "Muted", 0);
        DateTime day = default;
        foreach (var e in coming)
        {
            var date = e.Start < now.Date ? now.Date : e.Start.Date;
            if (date != day) AgendaLine(CalendarFeed.Day(day = date, now), "Muted", Agenda.Children.Count == 0 ? 0 : 6);
            var until = e.End.Date > e.Start.Date ? "" : $" – {e.End:HH\\:mm}";
            AgendaLine($"{(e.AllDay ? "All day" : $"{e.Start:HH\\:mm}{until}")}   {e.Title}{(e.Place.Length > 0 ? $" · {e.Place}" : "")}", "Text", 2);
        }
        if (_open && resize) ResizeOpen();
    }

    private void AgendaLine(string text, string color, double above) => Agenda.Children.Add(new TextBlock
    {
        Text = text, Foreground = (Brush)FindResource(color), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, above, 0, 0), ToolTip = text,
    });

    private void CalendarMore_Click(object sender, RoutedEventArgs e)
    {
        var show = AgendaScroll.Visibility != Visibility.Visible;
        AgendaScroll.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        CalendarMore.Content = show ? "Hide agenda" : "Agenda";
        ResizeOpen();
    }

    private void CalendarJoin_Click(object sender, RoutedEventArgs e)
    {
        if (CalendarJoin.Tag is not string link) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true });
        Collapse();
    }

    private void CalendarAsk_Click(object sender, RoutedEventArgs e)
    {
        Attach(new Attachment(_calendar.ForAi(DateTime.Now), null, "Calendar", CalendarActions));
        Input.Focus();
    }

    // ---- File shelf ----

    private void Island_DragOver(object sender, DragEventArgs e)
    {
        // Only real files, and not the shelf's own files being dragged out.
        var files = !_dragging && e.Data.GetDataPresent(DataFormats.FileDrop);
        // Copy means the file itself is never moved: the shelf only remembers where it is.
        e.Effects = !files ? DragDropEffects.None : e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.Link;
        e.Handled = true;
        if (files && !_open && !_dropHint) { _dropHint = true; ShowPill(); }
    }

    private void Island_DragLeave(object sender, DragEventArgs e) => EndDropHint();

    private void Island_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _dropHint = false;
        if (_dragging || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) { if (!_open) ShowPill(); return; }
        AddFiles(paths);
        Notify(_files.Count == 1 ? "1 file kept" : $"{_files.Count} files kept", Ready);
    }

    private bool _dropHint;

    private void EndDropHint()
    {
        if (!_dropHint) return;
        _dropHint = false;
        if (!_open) ShowPill();
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            if (!_files.Contains(path, StringComparer.OrdinalIgnoreCase)) _files.Add(path);
        ShowShelf();
    }

    private void ShowShelf()
    {
        Shelf.Children.Clear();
        foreach (var path in _files) Shelf.Children.Add(FileChip(path));
        ShelfRow.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_open) ResizeOpen();
    }

    private Border FileChip(string path)
    {
        var name = Path.GetFileName(path) is { Length: > 0 } n ? n : path;
        var label = new TextBlock
        {
            Text = name, Foreground = (Brush)FindResource("Text"), FontSize = 12, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 4, 0),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(label);
        row.Children.Add(ChipButton("Ask", $"Ask about {name}", async () => await AskAboutFileAsync(path)));
        row.Children.Add(ChipButton("✕", $"Remove {name}", () => { _files.Remove(path); ShowShelf(); return Task.CompletedTask; }));
        var chip = new Border
        {
            Child = row, Background = (Brush)FindResource("Raised"), CornerRadius = new CornerRadius(15), Height = 30, Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand, ToolTip = $"{path}\nDrag to copy it somewhere",
        };

        Point? from = null;
        // Captured, so that a quick drag still counts once the mouse has left the chip.
        chip.MouseLeftButtonDown += (_, e) => { from = e.GetPosition(this); chip.CaptureMouse(); };
        chip.MouseLeftButtonUp += (_, _) => chip.ReleaseMouseCapture();
        chip.LostMouseCapture += (_, _) => from = null;
        chip.MouseMove += (_, e) =>
        {
            if (from is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(this) - start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            chip.ReleaseMouseCapture();
            DragOut(chip, path);
        };
        return chip;
    }

    private Button ChipButton(string text, string name, Func<Task> action)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("FlatButton"), Padding = new Thickness(7, 3, 7, 4) };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += async (_, _) => await action();
        return button;
    }

    private void DragOut(DependencyObject source, string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            _files.Remove(path);
            ShowShelf();
            Tell($"{Path.GetFileName(path)} is no longer there. It may have been moved or deleted.");
            return;
        }
        var data = new DataObject();
        data.SetFileDropList([path]);
        _dragging = true;
        try { DragDrop.DoDragDrop(source, data, DragDropEffects.Copy); }
        finally { _dragging = false; }
        if (!IsActive) Collapse();
    }

    private async Task AskAboutFileAsync(string path)
    {
        try
        {
            var content = await FileReader.ReadAsync(path);
            Attach(new Attachment(content.Text, content.File, Path.GetFileName(path)));
            Input.Focus();
        }
        catch (ChatException e) { Tell(e.Message); }
    }

    /// <summary>Shows a message from the app itself in the conversation.</summary>
    private void Tell(string text)
    {
        AddNote(text);
        if (_open) ResizeOpen();
        Scroll.ScrollToEnd();
    }

    private void ShelfClear_Click(object sender, RoutedEventArgs e)
    {
        _files.Clear();
        ShowShelf();
        Input.Focus();
    }

    private void Shelf_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        ShelfScroll.ScrollToHorizontalOffset(ShelfScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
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

    /// <summary>Sends what is typed, or a ready-made action on the attachment (its label is shown, its prompt is sent).</summary>
    private async Task SendAsync(string? label = null, string? prompt = null)
    {
        var typed = Input.Text.Trim();
        var attachment = _attachment;
        if (_reply is not null || (typed.Length == 0 && attachment is null)) return;
        if (typed.Length == 0 && label is null) (label, prompt) = attachment!.Default;
        if (!_settings.IsReady(_provider)) { OpenSettings(); return; }
        var key = _settings.KeyFor(_provider.Id) ?? "";

        var provider = _provider;
        var ask = prompt ?? typed;
        var question = new ChatTurn(true, attachment?.Text is { } selection ? $"{ask}\n\n{(attachment.Name is { } file ? $"File: {file}\n" : "")}<selection>\n{selection}\n</selection>" : ask, attachment?.File);
        // An action button leaves a half-typed message alone.
        if (label is null) Input.Clear();
        Attach(null);
        AddBubble(label ?? typed, fromUser: true, attachment: attachment);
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
        else
        {
            // Nothing usable came back: hand the question back so it can be sent again.
            if (label is null && Input.Text.Length == 0)
            {
                Input.Text = typed;
                Input.CaretIndex = typed.Length;
            }
            if (attachment is not null && _attachment is null) Attach(attachment);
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

    private TextBox AddBubble(string text, bool fromUser, string? name = null, Attachment? attachment = null)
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
        if (attachment?.File is { IsPdf: false } image)
            content.Children.Add(new Image { Source = ReadImage(image, 520), MaxWidth = 260, MaxHeight = 130, Margin = new Thickness(0, 2, 0, 6), HorizontalAlignment = HorizontalAlignment.Left });
        content.Children.Add(box);
        if ((attachment?.Name ?? (attachment?.Text is { } quoted ? Short(quoted, 160) : null)) is { } source)
            content.Children.Add(new TextBlock { Text = source, Foreground = Brushes.White, Opacity = 0.75, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 2, 0) });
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
            RefreshCalendar();
            ShowCalendar();
            if (RegisterHotkeys() is { } taken) { Notify($"{taken} is in use", Failed); return; }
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
        Attach(null);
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
