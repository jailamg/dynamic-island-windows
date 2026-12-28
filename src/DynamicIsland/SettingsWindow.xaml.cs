using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DynamicIsland.Ai;

namespace DynamicIsland;

public enum SettingsPage { Ai, Look, Calendar, Shortcuts, General }

/// <summary>Settings are stored as soon as they are changed, so there is nothing to save or cancel.</summary>
public partial class SettingsWindow : Window
{
    private static readonly (string Text, int Minutes)[] Reminders = [("Off", 0), ("5 min", 5), ("10 min", 10), ("15 min", 15), ("30 min", 30)];

    private readonly Settings _settings;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<(IChatProvider Provider, Action<bool> Open)> _cards = [];

    /// <summary>Puts the chosen shortcuts to use; returns one that another program already has, or null.</summary>
    public Func<string?>? TryShortcuts { get; init; }

    /// <summary>Shows a new colour, shape or finish on the island.</summary>
    public Action? LookChanged { get; init; }

    public SettingsWindow(Settings settings, SettingsPage page = SettingsPage.Ai, string? provider = null)
    {
        InitializeComponent();
        _settings = settings;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        foreach (var p in Providers.All) AddProvider(p);
        // Show the one that was asked for, or else the first that still needs a key.
        OpenCard(Providers.All.FirstOrDefault(p => p.Id == provider) ?? Providers.All.FirstOrDefault(p => !settings.IsReady(p)));
        AddLookChoices();
        AddStartupChoices();
        AddUpdateChoices();
        ShowAbout();
        ShowCalendars();
        foreach (var (text, minutes) in Reminders)
        {
            var choice = new RadioButton { Content = text, Style = (Style)FindResource("Choice"), IsChecked = minutes == settings.RemindBefore };
            AutomationProperties.SetName(choice, $"Remind: {text}");
            choice.Checked += (_, _) => { _settings.RemindBefore = minutes; Store(); };
            RemindChoices.Children.Add(choice);
        }
        AddShortcut("Open the island", "From any app", settings.Hotkey, false, k => _settings.Hotkey = k);
        AddShortcut("Ask about selected text", "Select text first, then press it", settings.SelectionHotkey, true, k => _settings.SelectionHotkey = k);
        AddShortcut("Ask about the screen", "Then drag over the part you mean", settings.ScreenshotHotkey, true, k => _settings.ScreenshotHotkey = k);
        ((RadioButton)Pages.Children[(int)page]).IsChecked = true;

        SourceInitialized += (_, _) => Native.DarkTitleBar(new WindowInteropHelper(this).Handle);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not ComboBoxItem) Close(); };
        Closed += (_, _) => _closing.Cancel();
    }

    private void Page_Checked(object sender, RoutedEventArgs e)
    {
        var page = Pages.Children.IndexOf((UIElement)sender);
        for (var i = 0; i < PageHost.Children.Count; i++) PageHost.Children[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        Motion.To(PageMove, TranslateTransform.YProperty, page * 38, 420, Motion.Bouncy);
        Motion.Enter(PageHost, 0, 18, 380);
    }

    public void ShowPage(SettingsPage page) => ((RadioButton)Pages.Children[(int)page]).IsChecked = true;

    /// <summary>Returns false when the settings could not be written.</summary>
    private bool Store()
    {
        try { _settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SavedText.Text = $"Could not save: {e.Message}";
            SavedText.Foreground = (Brush)FindResource("Orange");
            return false;
        }
        SavedText.Text = "Saved";
        SavedText.Foreground = (Brush)FindResource("Green");
        Motion.Enter(SavedText, 0, 6);
        return true;
    }

    // ---- AI ----

    private void AddProvider(IChatProvider p)
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
        var state = new TextBlock { Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center };
        var turn = new RotateTransform();
        var arrow = new TextBlock
        {
            Text = "\uE70D", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0), RenderTransform = turn, RenderTransformOrigin = new Point(0.5, 0.5),
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(dot);
        right.Children.Add(state);
        right.Children.Add(arrow);
        DockPanel.SetDock(right, Dock.Right);
        var top = new DockPanel { Background = Brushes.Transparent };
        top.Children.Add(right);
        top.Children.Add(new TextBlock { Text = p.Name, FontSize = 16, FontWeight = FontWeights.SemiBold });
        var header = new Button { Content = top, Style = (Style)FindResource("Card"), Padding = new Thickness(18, 14, 18, 14), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(header, $"{p.Name} settings");

        var body = new StackPanel { Margin = new Thickness(19, 2, 19, 17), Visibility = Visibility.Collapsed };
        var note = new TextBlock { Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
        if (p.Note is not null) note.Inlines.Add(p.Note + "  ");
        if (p.KeyUrl is { } url)
        {
            var link = new Hyperlink(new Run($"Get a {p.Name} key"));
            link.Click += (_, _) => OpenLink(url);
            note.Inlines.Add(link);
        }
        body.Children.Add(note);

        var status = new TextBlock { Foreground = (Brush)FindResource("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        void Say(string text) { status.Text = text; status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }

        var key = new PasswordBox { Height = 37, Style = (Style)FindResource("SecretField") };
        AutomationProperties.SetName(key, $"{p.Name} key box");
        var connect = new Button { Content = "Connect", Height = 37, Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(connect, $"Connect {p.Name}");
        var remove = new Button { Content = "Remove key", Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-11, 6, 0, 0) };
        AutomationProperties.SetName(remove, $"Remove {p.Name} key");
        var keyLabel = Label("");
        if (p.NeedsKey)
        {
            body.Children.Add(keyLabel);
            var line = new DockPanel();
            DockPanel.SetDock(connect, Dock.Right);
            line.Children.Add(connect);
            line.Children.Add(key);
            body.Children.Add(line);
        }

        var modelLabel = Label(p.DefaultModel.Length > 0 ? "Model" : "Model (leave empty to let the app choose)");
        var model = new ComboBox { IsEditable = true, Text = _settings.ModelFor(p) };
        AutomationProperties.SetName(model, $"{p.Name} model");
        body.Children.Add(modelLabel);
        body.Children.Add(model);
        body.Children.Add(status);
        if (p.NeedsKey) body.Children.Add(remove);

        void ShowState()
        {
            var ready = _settings.IsReady(p);
            dot.Fill = (Brush)FindResource(ready ? "Green" : "Orange");
            state.Text = !p.NeedsKey ? "On this PC" : ready ? "Connected" : "Not connected";
            keyLabel.Text = ready ? "API key (saved). Paste a new one to replace it." : "API key";
            connect.Content = ready ? "Replace" : "Connect";
            remove.Visibility = modelLabel.Visibility = model.Visibility = Visibility.Visible;
            if (!ready) remove.Visibility = modelLabel.Visibility = model.Visibility = Visibility.Collapsed;
            if (!p.NeedsKey) remove.Visibility = Visibility.Collapsed;
        }

        var loaded = false;
        async Task LoadModelsAsync()
        {
            if (p.NeedsKey && _settings.KeyFor(p.Id) is null) return;
            loaded = true;
            Say(p.NeedsKey ? "Checking the key…" : "Looking for models…");
            try
            {
                var models = await p.ListModelsAsync(_settings.KeyFor(p.Id) ?? "", _closing.Token);
                var current = model.Text;
                model.ItemsSource = models;
                model.Text = current;
                Say(p.NeedsKey ? "The key works." : models.Count == 0 ? $"{p.Name} is running, but has no models yet." : $"{p.Name} is running.");
            }
            catch (OperationCanceledException) { }
            catch (ChatException e) { loaded = false; Say(e.Message); }
            catch (Exception e) { loaded = false; Say($"Something went wrong: {e.Message}"); }
        }

        async Task ConnectAsync()
        {
            if (key.Password.Trim().Length == 0) { Say("Paste the key first."); return; }
            _settings.SetKey(p.Id, key.Password);
            // The first AI that is connected becomes the one that answers.
            if (Providers.All.FirstOrDefault(x => x.Id == _settings.Provider) is not { } current || !_settings.IsReady(current)) _settings.Provider = p.Id;
            if (!Store()) return;
            key.Clear();
            ShowState();
            connect.IsEnabled = false;
            await LoadModelsAsync();
            connect.IsEnabled = true;
        }

        void StoreModel()
        {
            var name = model.Text.Trim();
            var before = _settings.Models.GetValueOrDefault(p.Id);
            // Only a changed model is stored, so an untouched one follows the app's default in later versions.
            if (name.Length == 0 || name == p.DefaultModel) _settings.Models.Remove(p.Id); else _settings.Models[p.Id] = name;
            if (_settings.Models.GetValueOrDefault(p.Id) != before) Store();
        }

        connect.Click += async (_, _) => await ConnectAsync();
        key.KeyDown += async (_, e) => { if (e.Key == Key.Enter && connect.IsEnabled) await ConnectAsync(); };
        remove.Click += (_, _) => { _settings.SetKey(p.Id, null); Store(); model.ItemsSource = null; model.Text = _settings.ModelFor(p); loaded = false; Say("The key was removed."); ShowState(); };
        model.DropDownOpened += async (_, _) => { if (!loaded) await LoadModelsAsync(); };
        model.DropDownClosed += (_, _) => StoreModel();
        model.LostKeyboardFocus += (_, _) => { if (!model.IsDropDownOpen) StoreModel(); };
        Closing += (_, _) => StoreModel();

        void Open(bool open)
        {
            if (open == (body.Visibility == Visibility.Visible)) return;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Motion.To(turn, RotateTransform.AngleProperty, open ? 180 : 0, 380, Motion.Bouncy);
            if (!open) return;
            Motion.Enter(body, 0, -10, 360);
            if (!loaded) _ = LoadModelsAsync();
        }
        header.Click += (_, _) => OpenCard(body.Visibility == Visibility.Visible ? null : p);
        _cards.Add((p, Open));
        ShowState();

        var card = new StackPanel();
        card.Children.Add(header);
        card.Children.Add(body);
        ProviderList.Children.Add(new Border { Child = card, Background = (Brush)FindResource("Raised"), CornerRadius = new CornerRadius(18), Margin = new Thickness(0, 0, 0, 10) });
    }

    /// <summary>One card is open at a time.</summary>
    private void OpenCard(IChatProvider? provider)
    {
        foreach (var (p, open) in _cards) open(p == provider);
    }

    private TextBlock Label(string text) => new() { Text = text, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 13, 0, 5) };

    // ---- Look ----

    private readonly List<(Liquid Picture, BarShape? Shape, BarFinish? Finish)> _pictures = [];

    private void AddLookChoices()
    {
        ShowColours();
        var look = Look.From(_settings);
        foreach (var shape in Enum.GetValues<BarShape>())
            ShapeChoices.Children.Add(PictureChoice(shape.ToString(), "Shape", shape == look.Shape, shape, null, () => _settings.BarShape = shape.ToString()));
        foreach (var finish in Enum.GetValues<BarFinish>())
            FinishChoices.Children.Add(PictureChoice(finish == BarFinish.Glass ? "See-through" : finish.ToString(), "Finish", finish == look.Finish, null, finish, () => _settings.BarFinish = finish.ToString()));
        DrawPictures();
    }

    private void ShowColours()
    {
        ColourChoices.Children.Clear();
        var current = Look.Text(Look.From(_settings).Colour);
        var own = Look.Presets.All(p => p.Colour != current);
        foreach (var (name, colour) in own ? Look.Presets.Append(("Your own", current)) : Look.Presets)
        {
            var choice = new RadioButton { Style = (Style)FindResource("Swatch"), Background = new SolidColorBrush(Look.Parse(colour)!.Value), IsChecked = colour == current, ToolTip = name };
            AutomationProperties.SetName(choice, $"Colour: {name}");
            choice.Checked += (_, _) => StoreLook(() => _settings.BarColour = colour);
            ColourChoices.Children.Add(choice);
        }
    }

    private RadioButton PictureChoice(string name, string group, bool chosen, BarShape? shape, BarFinish? finish, Action set)
    {
        var picture = new Liquid { Width = 128, Height = 56, IsHitTestVisible = false };
        _pictures.Add((picture, shape, finish));
        var screen = new Border
        {
            Child = picture, CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Background = new LinearGradientBrush(Color.FromRgb(0x7F, 0xB2, 0xE5), Color.FromRgb(0xE9, 0xB8, 0xA2), 20), // like a wallpaper
        };
        var choice = new RadioButton { Content = screen, Tag = name, Style = (Style)FindResource("PictureChoice"), IsChecked = chosen };
        AutomationProperties.SetName(choice, $"{group}: {name}");
        choice.Checked += (_, _) => StoreLook(set);
        return choice;
    }

    private void DrawPictures()
    {
        var look = Look.From(_settings);
        foreach (var (picture, shape, finish) in _pictures)
        {
            var shown = look with { Shape = shape ?? look.Shape, Finish = finish ?? look.Finish };
            (picture.Fill, picture.Shape) = (shown.Fill(), shown.Shape);
            picture.Margin = new Thickness(0, shown.Shape == BarShape.Notch ? 0 : 7, 0, 0);
            picture.Height = 56 - picture.Margin.Top;
            picture.Become(new Size(88, 26), 13);
        }
    }

    private void StoreLook(Action set)
    {
        set();
        Store();
        DrawPictures();
        LookChanged?.Invoke();
    }

    private void OwnColour_Click(object sender, RoutedEventArgs e)
    {
        var now = Look.From(_settings).Colour;
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(now.R, now.G, now.B) };
        if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) != System.Windows.Forms.DialogResult.OK) return;
        StoreLook(() => _settings.BarColour = Look.Text(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B)));
        ShowColours();
    }

    private sealed record DialogOwner(nint Handle) : System.Windows.Forms.IWin32Window;

    // ---- General ----

    private void ShowAbout()
    {
        var app = System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath!);
        AboutName.Text = $"{app.ProductName} {app.FileMajorPart}.{app.FileMinorPart}.{app.FileBuildPart}";
        AboutDeveloper.Text = $"Developed by {app.CompanyName}";
        var sizes = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/DynamicIsland;component/app.ico"),
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        AboutIcon.Source = sizes.Frames.MaxBy(f => f.PixelWidth);
        RenderOptions.SetBitmapScalingMode(AboutIcon, BitmapScalingMode.HighQuality);
    }

    private void Project_Click(object sender, RoutedEventArgs e) => OpenLink("https://github.com/jailamg/dynamic-island-windows");

    private void AddStartupChoices()
    {
        var now = Startup.IsOn;
        foreach (var on in new[] { true, false })
        {
            var choice = new RadioButton { Content = on ? "On" : "Off", Style = (Style)FindResource("Choice"), IsChecked = on == now };
            AutomationProperties.SetName(choice, $"Start with Windows: {(on ? "On" : "Off")}");
            choice.Checked += (_, _) =>
            {
                try
                {
                    Startup.Set(on);
                    StartupStatus.Text = on ? "The island opens by itself after you sign in." : "";
                }
                catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { StartupStatus.Text = "Windows did not allow this change."; }
            };
            StartupChoices.Children.Add(choice);
        }
    }

    // ---- Updates ----

    private void AddUpdateChoices()
    {
        foreach (var on in new[] { true, false })
        {
            var choice = new RadioButton { Content = on ? "On" : "Off", Style = (Style)FindResource("Choice"), IsChecked = on == _settings.CheckForUpdates };
            AutomationProperties.SetName(choice, $"Look for updates: {(on ? "On" : "Off")}");
            choice.Checked += (_, _) => { _settings.CheckForUpdates = on; Store(); };
            UpdateChoices.Children.Add(choice);
        }
        Updater.Changed += ShowUpdate;
        Closed += (_, _) => Updater.Changed -= ShowUpdate;
        ShowUpdate();
    }

    private void ShowUpdate()
    {
        static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus.Text = Updater.Status;
        UpdateStatus.Visibility = If(Updater.Status.Length > 0);
        UpdateNotes.Text = Updater.Found?.Notes ?? "";
        UpdateNotes.Visibility = If(UpdateNotes.Text.Length > 0);
        UpdateNews.Visibility = UpdatePage.Visibility = If(Updater.Found is not null);
        UpdateButton.Content = Updater.Found is { } found ? $"Update to {found.Version}" : "Check for updates";
        UpdateButton.IsEnabled = !Updater.Busy;
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (Updater.Found is null) await Updater.CheckAsync(quiet: false);
        else if (await Updater.InstallAsync()) Application.Current.Shutdown();
    }

    private void UpdatePage_Click(object sender, RoutedEventArgs e) => OpenLink(Updater.Page);

    // ---- Calendar ----

    private void ShowCalendars()
    {
        CalendarList.Children.Clear();
        if (_settings.Calendars.Count == 0) CalendarList.Children.Add(new TextBlock { Text = "None yet. Paste a link below to add one.", Foreground = (Brush)FindResource("Muted") });
        foreach (var calendar in _settings.Calendars)
        {
            var remove = new Button { Content = "Remove", Style = (Style)FindResource("Chip"), Margin = new Thickness(0) };
            AutomationProperties.SetName(remove, $"Remove {calendar.Name}");
            remove.Click += (_, _) => { _settings.Calendars.Remove(calendar); Store(); ShowCalendars(); };
            var line = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(remove, Dock.Right);
            line.Children.Add(remove);
            line.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = (Brush)FindResource("Green"), Margin = new Thickness(2, 1, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new TextBlock { Text = calendar.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) });
            CalendarList.Children.Add(line);
        }
    }

    private async void CalendarAdd_Click(object sender, RoutedEventArgs e) => await AddCalendarAsync();

    private async void CalendarBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && CalendarAdd.IsEnabled) await AddCalendarAsync();
    }

    private async Task AddCalendarAsync()
    {
        void Say(string text) { CalendarStatus.Text = text; CalendarStatus.Visibility = Visibility.Visible; }
        var link = CalendarBox.Password.Trim();
        if (link.Length == 0) { Say("Paste the link first."); return; }
        if (_settings.CalendarLinks().Contains(link)) { Say("This calendar is already added."); return; }
        CalendarAdd.IsEnabled = false;
        Say("Checking the link…");
        try
        {
            var (name, entries) = await CalendarFeed.LoadAsync(link, _closing.Token);
            _settings.Calendars.Add(new CalendarLink(name, Settings.Encrypt(link)));
            Store();
            ShowCalendars();
            CalendarBox.Clear();
            Say($"Added. {(entries.Count == 1 ? "1 event" : $"{entries.Count} events")} in the next {CalendarFeed.Days} days.");
        }
        catch (OperationCanceledException) { }
        catch (ChatException ex) { Say(ex.Message); }
        CalendarAdd.IsEnabled = true;
    }

    private void GoogleCalendar_Click(object sender, RoutedEventArgs e) => OpenLink("https://calendar.google.com/calendar/r/settings");

    private static void OpenLink(string link) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true });

    // ---- Shortcuts ----

    private void AddShortcut(string name, string help, string current, bool canBeOff, Action<string> set)
    {
        var box = new ComboBox { ItemsSource = canBeOff ? Hotkeys.All.Keys.Append(Hotkeys.Off).ToList() : Hotkeys.All.Keys.ToList(), Width = 180 };
        box.SelectedItem = Hotkeys.All.ContainsKey(current) ? current : canBeOff ? Hotkeys.Off : Hotkeys.Default;
        AutomationProperties.SetName(box, $"Shortcut: {name}");
        box.SelectionChanged += (_, e) =>
        {
            var before = (string?)e.RemovedItems.Cast<object>().FirstOrDefault();
            var key = (string)box.SelectedItem;
            var used = key != Hotkeys.Off && ShortcutList.Children.OfType<DockPanel>().SelectMany(l => l.Children.OfType<ComboBox>()).Any(b => b != box && (string)b.SelectedItem == key);
            if (used && before is not null)
            {
                box.SelectedItem = before;
                ShortcutStatus.Text = $"{key} is already used above. Each shortcut must be different.";
                return;
            }
            set(key);
            Store();
            ShortcutStatus.Text = TryShortcuts?.Invoke() is { } taken ? $"{taken} is used by another program, so it will not work here. Choose another one." : "";
        };
        var line = new DockPanel { Margin = new Thickness(0, ShortcutList.Children.Count == 0 ? 0 : 14, 0, 0) };
        DockPanel.SetDock(box, Dock.Right);
        line.Children.Add(box);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = help, Foreground = (Brush)FindResource("Muted"), FontSize = 12.5 });
        line.Children.Add(text);
        ShortcutList.Children.Add(line);
    }
}
