using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Ai;

namespace DynamicIsland;

/// <summary>The calendar, files, music and timer.</summary>
public partial class IslandWindow
{
    private readonly CalendarFeed _calendar = new();
    private long _calendarRead;
    private DateTime _calendarShown;
    private (CalendarEntry Entry, bool Started)? _reminding;
    private readonly List<string> _files = [];
    private readonly MediaControl _media;
    private readonly CountdownTimer _timer = new();
    private readonly System.Media.SoundPlayer _alarm = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav"));
    private long _alarmStops;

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
            // Not under the mouse: rows would move while being clicked.
            if (now.Minute != _calendarShown.Minute && !Agenda.IsMouseOver) ShowCalendar();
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
        var connected = _settings.Calendars.Count > 0;
        var coming = connected ? _calendar.Upcoming(now).ToList() : [];
        var next = coming.FirstOrDefault();

        HomeWhen.Text = next is null ? "Calendar" : CalendarFeed.When(next, now);
        HomeEvent.Text = next?.Title ?? (!connected ? "Connect a calendar" : !_calendar.Loaded ? "Reading…" : _calendar.Problem is null ? "Nothing coming up" : "Could not update");
        HomePlace.Text = next is null ? (connected ? _calendar.Problem ?? $"Next {CalendarFeed.Days} days" : "See what is next and get reminders")
            : next.Place.Length > 0 ? next.Place : coming.Count > 1 ? $"Then {coming[1].Title}" : "";
        HomeJoin.Tag = next?.JoinUrl;
        HomeJoin.Visibility = next?.JoinUrl is null ? Visibility.Collapsed : Visibility.Visible;

        CalendarAsk.Visibility = coming.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CalendarEmpty.Visibility = coming.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        CalendarConnect.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        CalendarTitle.Text = !connected ? "See your day at a glance" : !_calendar.Loaded ? "Reading your calendar…" : "Nothing coming up";
        CalendarHelp.Text = !connected ? "Connect Google Calendar, Outlook or iCloud. The island shows your next event, reminds you before it starts, and lets you join meetings in one click."
            : _calendar.Problem ?? $"You have no events in the next {CalendarFeed.Days} days.";

        Agenda.Children.Clear();
        if (coming.Count > 0 && _calendar.Problem is { } problem) Agenda.Children.Add(Heading(problem));
        DateTime day = default;
        foreach (var e in coming)
        {
            var date = e.Start < now.Date ? now.Date : e.Start.Date;
            if (date != day) Agenda.Children.Add(Heading(CalendarFeed.Day(day = date, now)));
            Agenda.Children.Add(EventRow(e, now));
        }
        if (_view is View.Calendar or View.Home) ResizeOpen(Motion.Bouncy);
    }

    private TextBlock Heading(string text)
    {
        var heading = Words(text, "Muted", 12.5);
        (heading.Margin, heading.FontWeight, heading.TextWrapping) = (new Thickness(8, 10, 8, 5), FontWeights.SemiBold, TextWrapping.Wrap);
        return heading;
    }

    private Border EventRow(CalendarEntry e, DateTime now)
    {
        var running = !e.AllDay && e.Start <= now;
        var line = new DockPanel();
        if (e.JoinUrl is { } link)
        {
            var join = new Button { Style = (Style)FindResource("PrimaryButton"), Background = (Brush)FindResource("Green"), Foreground = (Brush)FindResource("OnGreen"), Content = "Join", Padding = new Thickness(14, 4, 14, 4), Tag = link, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(join, $"Join {e.Title}");
            join.Click += Join_Click;
            DockPanel.SetDock(join, Dock.Right);
            line.Children.Add(join);
        }
        line.Children.Add(new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = (Brush)FindResource(running ? "Green" : "Red"), Margin = new Thickness(0, 1, 12, 1) });
        var time = Words(e.AllDay ? "All day" : $"{e.Start:HH\\:mm}", "Text", 13.5);
        (time.Width, time.VerticalAlignment, time.FontWeight) = (58, VerticalAlignment.Center, FontWeights.SemiBold);
        line.Children.Add(time);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Words(e.Title, "Text", 13.5));
        var until = e.AllDay ? "" : $"Until {(e.End.Date > e.Start.Date ? CalendarFeed.Day(e.End, now) + " " : "")}{e.End:HH\\:mm}";
        var detail = string.Join(" · ", new[] { until, e.Place }.Where(t => t.Length > 0));
        if (detail.Length > 0) text.Children.Add(Words(detail, "Muted", 12));
        line.Children.Add(text);
        return new Border { Child = line, Background = (Brush)FindResource("Raised"), CornerRadius = new CornerRadius(14), Padding = new Thickness(11, 8, 9, 8), Margin = new Thickness(0, 0, 0, 5), MinHeight = 46, ToolTip = e.Title };
    }

    private void Join_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (((FrameworkElement)sender).Tag is not string link) return;
        OpenLink(link);
        Collapse();
    }

    private void CalendarConnect_Click(object sender, RoutedEventArgs e) => OpenSettings(SettingsPage.Calendar);

    private Attachment CalendarAttachment() => new(_calendar.ForAi(DateTime.Now), null, "Calendar", CalendarActions);

    private void AttachCalendar()
    {
        Attach(CalendarAttachment());
        Input.Focus();
    }

    private async Task AskAboutCalendarAsync(string label, string prompt)
    {
        if (_reply is not null) return; // one answer at a time
        Attach(CalendarAttachment());
        await SendAsync(label, prompt);
    }

    // ---- File shelf ----

    private void Island_DragOver(object sender, DragEventArgs e)
    {
        // Only real files, and not the shelf's own files being dragged out.
        var files = !_dragging && e.Data.GetDataPresent(DataFormats.FileDrop);
        // Copy means the file itself is never moved: the shelf only remembers where it is.
        e.Effects = !files ? DragDropEffects.None : e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.Link;
        e.Handled = true;
        if (!files || _dropHint) return;
        _dropHint = true;
        if (_open) ShowView(View.Files); else { ShowPeek(false); ShowPill(); }
        ShowDrop(true);
    }

    private void Island_DragLeave(object sender, DragEventArgs e) => EndDropHint();

    private void Island_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        EndDropHint();
        if (_dragging || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        AddFiles(paths);
        Notify(_files.Count == 1 ? "1 file kept" : $"{_files.Count} files kept", Ready, View.Files);
    }

    private bool _dropHint;

    private void EndDropHint()
    {
        if (!_dropHint) return;
        _dropHint = false;
        ShowDrop(false);
        if (!_open) ShowPill();
    }

    private void ShowDrop(bool over)
    {
        Island.SetResourceReference(Liquid.StrokeProperty, over ? "Blue" : "Line");
        DropZone.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, over ? "Blue" : "Dash");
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
        foreach (var path in _files) Shelf.Children.Add(FileRow(path));
        ShelfClear.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeFiles.Text = _files.Count switch { 0 => "File shelf", 1 => "1 file kept", var n => $"{n} files kept" };
        HomeFilesHint.Text = _files.Count == 0 ? "Drop files on the island" : string.Join(", ", _files.Select(Path.GetFileName));
        ResizeOpen(Motion.Bouncy);
    }

    private Border FileRow(string path)
    {
        var name = Path.GetFileName(path) is { Length: > 0 } n ? n : path;
        var folder = Directory.Exists(path);
        var ask = Chip("Ask AI", async () => await AskAboutFileAsync(path), $"Ask about {name}");
        var remove = new Button { Style = (Style)FindResource("IconButton"), Content = "\uE711", FontSize = 11, ToolTip = "Remove from the shelf" };
        System.Windows.Automation.AutomationProperties.SetName(remove, $"Remove {name}");
        remove.Click += (_, _) => { _files.Remove(path); ShowShelf(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!folder) buttons.Children.Add(ask);
        buttons.Children.Add(remove);
        var icon = Words(folder ? "\uE8B7" : "\uE8A5", "Blue", 20);
        (icon.FontFamily, icon.VerticalAlignment, icon.Margin) = ((FontFamily)FindResource("Icons"), VerticalAlignment.Center, new Thickness(2, 0, 13, 0));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Words(name, "Text", 13.5));
        text.Children.Add(Words(folder ? "Folder · drag to copy it" : $"{FileSize(path)} · drag to copy it", "Muted", 12));
        var line = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        line.Children.Add(buttons);
        line.Children.Add(icon);
        line.Children.Add(text);
        var row = new Border
        {
            Child = line, Background = (Brush)FindResource("Raised"), CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 8, 8, 8), Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.Hand, ToolTip = path,
        };
        row.MouseEnter += (_, _) => row.Background = (Brush)FindResource("RaisedHover");
        row.MouseLeave += (_, _) => row.Background = (Brush)FindResource("Raised");

        Point? from = null;
        // Captured, so that a quick drag still counts once the mouse has left the row.
        row.MouseLeftButtonDown += (_, e) => { from = e.GetPosition(this); row.CaptureMouse(); };
        row.MouseLeftButtonUp += (_, _) => row.ReleaseMouseCapture();
        row.LostMouseCapture += (_, _) => from = null;
        row.MouseMove += (_, e) =>
        {
            if (from is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(this) - start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            row.ReleaseMouseCapture();
            DragOut(row, path);
        };
        return row;
    }

    private static string FileSize(string path)
    {
        try
        {
            var bytes = new FileInfo(path).Length;
            return bytes < 1_000_000 ? $"{Math.Max(1, bytes / 1000):N0} KB" : $"{bytes / 1e6:N1} MB";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Not found"; }
    }

    private void ShelfChoose_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Keep files on the island" };
        _choosing = true;
        try { if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames); }
        finally { _choosing = false; }
        Activate();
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
        ShowView(View.Chat);
        AddNote(text);
    }

    private void ShelfClear_Click(object sender, RoutedEventArgs e)
    {
        _files.Clear();
        ShowShelf();
        Input.Focus();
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
        if (!_open) ShowPill(); else if (resize) ResizeOpen(Motion.Bouncy);
    }

    private async void MediaPrevious_Click(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    private async void MediaToggle_Click(object sender, RoutedEventArgs e) => await _media.ToggleAsync();
    private async void MediaNext_Click(object sender, RoutedEventArgs e) => await _media.NextAsync();

    // ---- Timer ----

    private void ShowTimer()
    {
        var state = _timer.State;
        var idle = state == TimerState.Idle;
        TimerSetup.Visibility = TimerMinutes.Visibility = HomeTimerSetup.Visibility = RingKnob.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        TimerActive.Visibility = TimerText.Visibility = HomeTimerActive.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        TimerLess.Visibility = TimerMore.Visibility = idle ? Visibility.Visible : Visibility.Hidden;
        TimerLabel.Text = state switch { TimerState.Idle => "minutes", TimerState.Paused => "Paused", TimerState.Finished => "", _ => "left" };
        TimerPause.Content = HomeTimerPause.Content = state == TimerState.Paused ? "Resume" : "Pause";
        TimerPause.Visibility = TimerAdd.Visibility = HomeTimerPause.Visibility = state == TimerState.Finished ? Visibility.Collapsed : Visibility.Visible;
        TimerCancel.Content = state == TimerState.Finished ? "Dismiss" : "Cancel timer";
        HomeTimerCancel.Content = state == TimerState.Finished ? "Dismiss" : "Cancel";
        TimerText.FontSize = state == TimerState.Finished ? 26 : _timer.Length.TotalHours >= 1 ? 32 : 40;
        HomeTimerText.FontSize = state == TimerState.Finished ? 17 : 24;
        _clock.Interval = TimeSpan.FromMilliseconds(state == TimerState.Running ? 200 : 1000);
        ShowTimerProgress();
        ResizeOpen(Motion.Bouncy);
    }

    private void ShowTimerProgress()
    {
        TimerText.Text = HomeTimerText.Text = _timer.State == TimerState.Finished ? "Time's up" : _timer.Text;
        DrawRing(_timer.State switch
        {
            TimerState.Idle => Math.Min(1, (CountdownTimer.ParseMinutes(TimerMinutes.Text)?.TotalMinutes ?? 0) / 60),
            TimerState.Finished => 1,
            _ => _timer.Remaining / _timer.Length,
        });
    }

    /// <summary>Draws the ring from the top, clockwise; <paramref name="part"/> is 0 to 1.</summary>
    private void DrawRing(double part)
    {
        const double middle = 95, radius = 85.5;
        part = Math.Clamp(part, 0, 1);
        var angle = part * 2 * Math.PI;
        var end = new Point(middle + radius * Math.Sin(angle), middle - radius * Math.Cos(angle));
        RingKnob.Margin = new Thickness(end.X - RingKnob.Width / 2, end.Y - RingKnob.Height / 2, 0, 0);
        if (part <= 0) { RingArc.Data = null; return; }
        var size = new Size(radius, radius);
        if (part >= 0.9999) { RingArc.Data = new EllipseGeometry(new Point(middle, middle), radius, radius); return; }
        RingArc.Data = new PathGeometry([new PathFigure(new Point(middle, middle - radius), [new ArcSegment(end, size, 0, part > 0.5, SweepDirection.Clockwise, true)], false)]);
    }

    private void SetMinutes(double minutes)
    {
        TimerMinutes.Text = Math.Clamp(Math.Round(minutes), 1, 999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        TimerMinutes.CaretIndex = TimerMinutes.Text.Length;
    }

    private void StepMinutes(int step) => SetMinutes((CountdownTimer.ParseMinutes(TimerMinutes.Text)?.TotalMinutes ?? 0) + step);

    private void TimerStep_Click(object sender, RoutedEventArgs e) => StepMinutes(int.Parse((string)((FrameworkElement)sender).Tag));

    private void Ring_Down(object sender, MouseButtonEventArgs e)
    {
        if (_timer.State != TimerState.Idle) return;
        Ring.CaptureMouse();
        Ring_Move(sender, e);
    }

    /// <summary>Drag around the ring to choose up to an hour.</summary>
    private void Ring_Move(object sender, MouseEventArgs e)
    {
        if (!Ring.IsMouseCaptured) return;
        var p = e.GetPosition(Ring);
        var angle = Math.Atan2(p.X - 95, 95 - p.Y);
        var minutes = Math.Round((angle < 0 ? angle + 2 * Math.PI : angle) / (2 * Math.PI) * 60);
        SetMinutes(minutes == 0 ? 60 : minutes);
    }

    private void Ring_Up(object sender, MouseButtonEventArgs e) => Ring.ReleaseMouseCapture();

    private void Ring_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (_timer.State != TimerState.Idle) return;
        StepMinutes(Math.Sign(e.Delta));
        e.Handled = true;
    }

    private void StartTimer(TimeSpan length)
    {
        _timer.Start(length);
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

    private void TimerPreset_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        StartTimer(TimeSpan.FromMinutes(int.Parse((string)((Button)sender).Tag)));
    }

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

    private void TimerMinutes_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TimerStart is null) return; // the window is still being built
        TimerStart.IsEnabled = CountdownTimer.ParseMinutes(TimerMinutes.Text) is not null;
        if (_timer.State == TimerState.Idle) ShowTimerProgress();
    }

    private void TimerPause_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_timer.State == TimerState.Paused) _timer.Resume(); else _timer.Pause();
        ShowTimer();
    }

    private void TimerAdd_Click(object sender, RoutedEventArgs e)
    {
        _timer.Add(TimeSpan.FromMinutes(1));
        ShowTimerProgress();
    }

    private void TimerCancel_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        StopAlarm();
        _timer.Cancel();
        ShowTimer();
        Input.Focus();
    }
}
