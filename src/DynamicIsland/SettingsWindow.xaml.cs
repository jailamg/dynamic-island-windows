using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Ai;

namespace DynamicIsland;

public partial class SettingsWindow : Window
{
    private sealed record Row(IChatProvider Provider, PasswordBox Key, CheckBox Remove, ComboBox Model);

    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x5F, 0x5F, 0x64));
    private readonly Settings _settings;
    private readonly List<Row> _rows = [];
    private readonly List<CalendarLink> _calendars;
    private static readonly (string Text, int Minutes)[] Reminders = [("Off", 0), ("5 minutes", 5), ("10 minutes", 10), ("15 minutes", 15), ("30 minutes", 30)];
    private readonly CancellationTokenSource _closing = new();

    public bool Saved { get; private set; }

    public SettingsWindow(Settings settings)
    {
        InitializeComponent();
        _settings = settings;
        MaxHeight = SystemParameters.WorkArea.Height - 20;
        foreach (var p in Providers.All) AddProvider(p);
        _calendars = [.. settings.Calendars];
        ShowCalendars();
        RemindBox.ItemsSource = Reminders.Select(r => r.Text).ToList();
        RemindBox.SelectedIndex = Math.Max(0, Array.FindIndex(Reminders, r => r.Minutes == settings.RemindBefore));
        HotkeyBox.ItemsSource = Hotkeys.All.Keys;
        SelectionBox.ItemsSource = ScreenshotBox.ItemsSource = Hotkeys.All.Keys.Append(Hotkeys.Off).ToList();
        HotkeyBox.SelectedItem = Hotkeys.All.ContainsKey(settings.Hotkey) ? settings.Hotkey : Hotkeys.Default;
        SelectionBox.SelectedItem = Hotkeys.All.ContainsKey(settings.SelectionHotkey) ? settings.SelectionHotkey : Hotkeys.Off;
        ScreenshotBox.SelectedItem = Hotkeys.All.ContainsKey(settings.ScreenshotHotkey) ? settings.ScreenshotHotkey : Hotkeys.Off;
        Closed += (_, _) => _closing.Cancel();
    }

    private void AddProvider(IChatProvider p)
    {
        var hasKey = _settings.KeyFor(p.Id) is not null;
        ProviderList.Children.Add(new TextBlock { Text = p.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
        var note = new TextBlock { Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        if (p.Note is not null) note.Inlines.Add(p.Note + " ");
        if (p.KeyUrl is { } url)
        {
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run($"Get a {p.Name} key"));
            link.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            note.Inlines.Add(link);
        }
        ProviderList.Children.Add(note);

        var key = new PasswordBox { Padding = new Thickness(6, 5, 6, 5) };
        System.Windows.Automation.AutomationProperties.SetName(key, $"{p.Name} API key");
        if (p.NeedsKey) ProviderList.Children.Add(Label(hasKey ? "API key (saved; leave empty to keep it)" : "API key"));
        if (p.NeedsKey) ProviderList.Children.Add(key);
        var remove = new CheckBox { Content = "Remove the saved key", Margin = new Thickness(0, 6, 0, 0), Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed };
        ProviderList.Children.Add(remove);

        ProviderList.Children.Add(Label(p.DefaultModel.Length > 0 ? "Model" : "Model (leave empty to pick one automatically)"));
        var model = new ComboBox { IsEditable = true, Text = _settings.ModelFor(p), Padding = new Thickness(6, 5, 6, 5) };
        System.Windows.Automation.AutomationProperties.SetName(model, $"{p.Name} model");
        var load = new Button { Content = "Load models", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
        var line = new DockPanel();
        DockPanel.SetDock(load, Dock.Right);
        line.Children.Add(load);
        line.Children.Add(model);
        ProviderList.Children.Add(line);
        var status = new TextBlock { Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        ProviderList.Children.Add(status);

        load.Click += async (_, _) =>
        {
            var useKey = !p.NeedsKey ? "" : key.Password.Trim() is { Length: > 0 } typed ? typed : _settings.KeyFor(p.Id);
            if (useKey is null) { status.Text = "Enter the API key first."; return; }
            load.IsEnabled = false;
            status.Text = p.NeedsKey ? "Checking the key…" : "Looking for models…";
            try
            {
                var models = await p.ListModelsAsync(useKey, _closing.Token);
                var current = model.Text;
                model.ItemsSource = models;
                model.Text = current;
                status.Text = (p.NeedsKey ? "The key works. " : $"{p.Name} is running. ") + $"{models.Count} models to choose from.";
            }
            catch (OperationCanceledException) { }
            catch (ChatException e) { status.Text = e.Message; }
            catch (Exception e) { status.Text = $"Something went wrong: {e.Message}"; }
            load.IsEnabled = true;
        };
        _rows.Add(new Row(p, key, remove, model));
    }

    private void ShowCalendars()
    {
        CalendarList.Children.Clear();
        foreach (var calendar in _calendars)
        {
            var remove = new Button { Content = "Remove", Padding = new Thickness(12, 4, 12, 4) };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Remove {calendar.Name}");
            remove.Click += (_, _) => { _calendars.Remove(calendar); ShowCalendars(); };
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            DockPanel.SetDock(remove, Dock.Right);
            line.Children.Add(remove);
            line.Children.Add(new TextBlock { Text = calendar.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) });
            CalendarList.Children.Add(line);
        }
    }

    private async void CalendarAdd_Click(object sender, RoutedEventArgs e) => await AddCalendarAsync();

    private async Task<bool> AddCalendarAsync()
    {
        var link = CalendarBox.Password.Trim();
        if (link.Length == 0) { CalendarStatus.Text = "Paste the link first."; return false; }
        if (_calendars.Any(c => Settings.Decrypt(c.EncryptedLink) == link)) { CalendarStatus.Text = "This calendar is already added."; return false; }
        CalendarAdd.IsEnabled = false;
        CalendarStatus.Text = "Checking the link…";
        try
        {
            var (name, entries) = await CalendarFeed.LoadAsync(link, _closing.Token);
            _calendars.Add(new CalendarLink(name, Settings.Encrypt(link)));
            ShowCalendars();
            CalendarBox.Clear();
            CalendarStatus.Text = $"Added. {(entries.Count == 1 ? "1 event" : $"{entries.Count} events")} in the next {CalendarFeed.Days} days. Press Save to keep it.";
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (ChatException ex) { CalendarStatus.Text = ex.Message; return false; }
        finally { CalendarAdd.IsEnabled = true; }
    }

    private void GoogleCalendar_Click(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://calendar.google.com/calendar/r/settings") { UseShellExecute = true });

    private static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 6, 0, 4) };

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        string open = (string)HotkeyBox.SelectedItem, selection = (string)SelectionBox.SelectedItem, screenshot = (string)ScreenshotBox.SelectedItem;
        if (open == selection || open == screenshot || (selection == screenshot && selection != Hotkeys.Off))
        {
            ShowError("Each shortcut must be different.");
            return;
        }
        // A link that was pasted but not added yet is meant to be saved too.
        if (CalendarBox.Password.Trim().Length > 0)
        {
            if (!CalendarAdd.IsEnabled) return; // still being checked
            if (!await AddCalendarAsync())
            {
                if (IsLoaded) ShowError($"The calendar was not added: {CalendarStatus.Text}");
                return;
            }
        }
        (_settings.Calendars, _settings.RemindBefore) = (_calendars, Reminders[RemindBox.SelectedIndex].Minutes);
        foreach (var row in _rows)
        {
            if (row.Key.Password.Trim().Length > 0) _settings.SetKey(row.Provider.Id, row.Key.Password);
            else if (row.Remove.IsChecked == true) _settings.SetKey(row.Provider.Id, null);

            var model = row.Model.Text.Trim();
            // Only a changed model is stored, so an untouched one follows the app's default in later versions.
            if (model.Length == 0 || model == row.Provider.DefaultModel) _settings.Models.Remove(row.Provider.Id);
            else _settings.Models[row.Provider.Id] = model;
        }
        (_settings.Hotkey, _settings.SelectionHotkey, _settings.ScreenshotHotkey) = (open, selection, screenshot);
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError($"Could not save: {ex.Message}");
            return;
        }
        Saved = true;
        Close();
    }

    private void ShowError(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
