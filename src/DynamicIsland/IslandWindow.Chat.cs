using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Ai;

namespace DynamicIsland;

/// <summary>The conversation, and what can be sent with a question.</summary>
public partial class IslandWindow
{
    private readonly Conversation _history = new();
    private Attachment? _attachment;
    private CancellationTokenSource? _reply;
    private IChatProvider _provider;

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
        ("My day", "What do I have today? Mention the time and place of each event, and any that overlap. If there is nothing left today, say so and mention the next event. " + SameLanguage),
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
        if (_open && IsActive) { Input.Focus(); return; } // the island itself is in front: there is no other selection to read
        _capturing = true;
        string? text;
        try { text = await SelectedText.CopyAsync(); }
        finally { _capturing = false; }
        if (text is not null) Attach(new Attachment(text, null));
        Expand(View.Chat);
        if (text is null)
        {
            AddNote("No selected text was found. Select some text in another app first. If that app runs as administrator, copy the text and paste it here instead.");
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
            ShowPeek(false);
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
        if (image is not null || problem is not null || wasOpen) Expand(image is not null || problem is not null ? View.Chat : null);
        if (problem is not null) AddNote(problem);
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
                AttachDetail.Text = "Choose what to do, or type a question";
            }
            else
            {
                AttachTitle.Text = $"{attachment.Name ?? "Selected text"} · {attachment.Text!.Length:N0} characters";
                AttachDetail.Text = Short(attachment.Text, 200);
            }
            foreach (var (label, prompt) in attachment.Actions)
            {
                AttachActions.Children.Add(Chip(label, async () => await SendAsync(label, prompt)));
            }
        }
        if (_open && attachment is not null) Motion.Enter(AttachRow, 0, 14);
        ResizeOpen(Motion.Bouncy);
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

    private async void Screenshot_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await AskAboutScreenAsync();
    }

    // ---- Chat ----

    private void SelectProvider(IChatProvider p)
    {
        ShowAiRow(false);
        if (!_settings.IsReady(p)) { OpenSettings(SettingsPage.Ai, p.Id); return; }
        if (p == Beside) _settings.CompareWith = _provider.Id; // the two change places
        _provider = p;
        _settings.Provider = p.Id;
        SaveSettings();
        ShowProvider();
        Input.Focus();
    }

    /// <summary>The AI that answers next to the chosen one, or null.</summary>
    private IChatProvider? Beside => Providers.All.FirstOrDefault(p => p.Id == _settings.CompareWith && p != _provider && _settings.IsReady(p));

    private IReadOnlyList<IChatProvider> Asked() => Beside is { } second ? [_provider, second] : [_provider];

    private static string Names(IReadOnlyList<IChatProvider> asked) => asked.Count == 1 ? $"{asked[0].Name} is" : $"{asked[0].Name} and {asked[1].Name} are";

    private void SelectBeside(IChatProvider? p)
    {
        ShowAiRow(false);
        _settings.CompareWith = p?.Id ?? "";
        SaveSettings();
        ShowProvider();
        Input.Focus();
    }

    private void ShowProvider()
    {
        var beside = Beside;
        var ready = _settings.IsReady(_provider);
        AiName.Text = beside is null ? _provider.Name : $"{_provider.Name} + {beside.Name}";
        AiDot.Fill = ready ? Ready : Working;
        AiChip.ToolTip = string.Join("\n", Asked().Select(p => _settings.ModelFor(p) is { Length: > 0 } model ? $"{p.Name} · {model}" : p.Name));
        Hint.Text = ready ? (beside is null ? "Ask anything" : "Ask both") : $"Connect {_provider.Name} to start";
        ChatSetup.Content = $"Connect {_provider.Name}";
        ChatSetup.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        ChatHelp.Text = (Hotkeys.All.ContainsKey(_settings.SelectionHotkey) ? $"Select text in any app and press {_settings.SelectionHotkey}. " : "")
            + (Hotkeys.All.ContainsKey(_settings.ScreenshotHotkey) ? $"Press {_settings.ScreenshotHotkey} to ask about part of the screen." : "");
        HomeShotHint.Text = Hotkeys.All.ContainsKey(_settings.ScreenshotHotkey) ? _settings.ScreenshotHotkey : "Select part of the screen";
    }

    private void AiChip_Click(object sender, RoutedEventArgs e) => ShowAiRow(AiRow.Visibility != Visibility.Visible);

    private void ShowAiRow(bool show)
    {
        if (show == (AiRow.Visibility == Visibility.Visible)) return;
        AiRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AiChoices.Children.Clear();
        AiBeside.Children.Clear();
        foreach (var p in show ? Providers.All : [])
        {
            var ready = _settings.IsReady(p);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock
            {
                Text = !ready ? "Not connected" : _settings.ModelFor(p) is { Length: > 0 } model ? model : "Automatic model",
                FontSize = 11.5, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var choice = new RadioButton { Content = text, Style = (Style)FindResource("Choice"), IsChecked = p == _provider };
            System.Windows.Automation.AutomationProperties.SetName(choice, p.Name);
            choice.Checked += (_, _) => SelectProvider(p); // also with the arrow keys or a screen reader
            choice.Click += (_, _) => ShowAiRow(false);
            AiChoices.Children.Add(choice);
            Motion.Enter(choice, 0, 12, 320, 35 * AiChoices.Children.Count);
        }
        if (show) ShowBesideChoices();
        ResizeOpen(Motion.Bouncy);
    }

    private void ShowBesideChoices()
    {
        var others = Providers.All.Where(p => p != _provider && _settings.IsReady(p)).ToList();
        AiBeside.Children.Add(new TextBlock
        {
            Text = others.Count > 0 ? "Side by side with" : "Connect another AI to see two answers side by side.",
            Foreground = (Brush)FindResource("Muted"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
        });
        if (others.Count > 0)
        {
            var beside = Beside;
            foreach (var p in others.Prepend(null))
            {
                var choice = new RadioButton { Content = p?.Name ?? "Off", Style = (Style)FindResource("Choice"), IsChecked = p == beside };
                System.Windows.Automation.AutomationProperties.SetName(choice, p is null ? "One answer" : $"Side by side with {p.Name}");
                choice.Checked += (_, _) => SelectBeside(p); // also with the arrow keys or a screen reader
                choice.Click += (_, _) => ShowAiRow(false);
                AiBeside.Children.Add(choice);
            }
        }
        Motion.Enter(AiBeside, 0, 12, 320, 180);
    }

    /// <summary>Sends what is typed, or a ready-made action on the attachment (its label is shown, its prompt is sent).</summary>
    private async Task SendAsync(string? label = null, string? prompt = null)
    {
        var typed = Input.Text.Trim();
        var attachment = _attachment;
        if (_reply is not null || (typed.Length == 0 && attachment is null)) return;
        if (typed.Length == 0 && label is null) (label, prompt) = attachment!.Default;
        if (!_settings.IsReady(_provider)) { OpenSettings(SettingsPage.Ai, _provider.Id); return; }

        var asked = Asked();
        var ask = prompt ?? typed;
        var question = new ChatTurn(true, attachment?.Text is { } selection ? $"{ask}\n\n{(attachment.Name is { } file ? $"File: {file}\n" : "")}<selection>\n{selection}\n</selection>" : ask, attachment?.File);
        // An action button leaves a half-typed message alone.
        if (label is null) Input.Clear();
        Attach(null);
        ShowAiRow(false);
        ShowView(View.Chat);
        AddBubble(label ?? typed, fromUser: true, attachment: attachment);

        using var reply = _reply = new CancellationTokenSource();
        SetBusy(true);
        var places = AnswerPlaces(asked.Count);
        // They answer at the same time, and one that fails does not stop the other.
        var answers = await Task.WhenAll(asked.Select((p, i) => AnswerAsync(p, question, places[i], reply)));

        // "New chat" during a reply clears the conversation; this reply no longer belongs to it.
        if (_reply != reply) return;
        _reply = null;
        SetBusy(false);

        var usable = answers.Where(a => a.Text is not null).ToList();
        _history.Add(question, usable.Select(a => (a.Provider.Id, a.Text!)).ToList());
        if (usable.Count == 0)
        {
            // Nothing usable came back: hand the question back so it can be sent again.
            if (label is null && Input.Text.Length == 0)
            {
                Input.Text = typed;
                Input.CaretIndex = typed.Length;
            }
            if (attachment is not null && _attachment is null) Attach(attachment);
        }
        ResizeOpen();
        Scroll.ScrollToEnd();
        var failed = answers.FirstOrDefault(a => a.Failed);
        Notify(failed is not null ? $"{failed.Provider.Name} needs a look" : $"{string.Join(" and ", asked.Select(p => p.Name))} answered", failed is null ? Ready : Failed, View.Chat);
    }

    /// <summary>Text is null when nothing usable came back.</summary>
    private sealed record Answer(IChatProvider Provider, string? Text, bool Failed);

    /// <summary>Where each answer goes: straight into the conversation, or in two columns.</summary>
    private Panel[] AnswerPlaces(int count)
    {
        if (count == 1) return [Messages];
        var columns = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -8, 0) };
        var places = new Panel[count];
        for (var i = 0; i < count; i++) columns.Children.Add(places[i] = new StackPanel { Margin = new Thickness(0, 0, 8, 0) });
        Messages.Children.Add(columns);
        return places;
    }

    /// <summary>Shows one AI's answer as it arrives. Never throws: a problem is shown under the answer.</summary>
    private async Task<Answer> AnswerAsync(IChatProvider provider, ChatTurn question, Panel place, CancellationTokenSource reply)
    {
        var status = AddNote($"{provider.Name} is thinking…", place);
        Motion.Pulse(status, true);
        TextBox? bubble = null;
        var answer = new System.Text.StringBuilder();
        string? problem = null;
        var keep = true;
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await provider.StreamAsync(_settings.KeyFor(provider.Id) ?? "", _settings.ModelFor(provider), _history.For(provider.Id, question), piece =>
            {
                if (reply.IsCancellationRequested || piece.Length == 0) return;
                var follow = Scroll.VerticalOffset >= Scroll.ScrollableHeight - 24;
                if (bubble is null)
                {
                    place.Children.Remove(status);
                    bubble = AddBubble("", fromUser: false, provider.Name, place: place);
                }
                answer.Append(piece);
                bubble.Text = PlainText.From(answer.ToString());
                if (_view == View.Chat) ResizeOpen();
                if (follow) Scroll.ScrollToEnd();
            }, reply.Token);
        }
        catch (OperationCanceledException) { problem = "Stopped."; }
        catch (ChatException e) { problem = e.Message; keep = e.KeepPartial; }
        catch (Exception e) { problem = $"Something went wrong: {e.Message}"; keep = false; }

        if (_reply != reply) return new Answer(provider, null, false); // a new chat was started
        place.Children.Remove(status);
        if (bubble is not null && answer.Length > 0)
        {
            AddCopy(bubble, bubble.Text);
            if (place != Messages && problem is null) ((TextBlock)((StackPanel)bubble.Parent).Children[0]).Text = $"{provider.Name} · {started.Elapsed.TotalSeconds:0.0} s";
        }
        if (problem is null && answer.Length == 0) problem = $"{provider.Name} sent an empty answer.";
        if (problem is not null) AddNote(problem, place);
        return new Answer(provider, keep && answer.Length > 0 ? answer.ToString() : null, problem is not null);
    }

    private void SetBusy(bool busy)
    {
        Send.Content = busy ? "\uE71A" : "\uE74A";
        Send.ToolTip = busy ? "Stop" : "Send (Enter)";
        System.Windows.Automation.AutomationProperties.SetName(Send, busy ? "Stop" : "Send");
        AiChip.IsEnabled = !busy;
    }

    private TextBox AddBubble(string text, bool fromUser, string? name = null, Attachment? attachment = null, Panel? place = null)
    {
        // A read-only TextBox, so the text can be selected and copied.
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, FontSize = 14,
        };
        box.SetResourceReference(ForegroundProperty, fromUser ? "OnAccent" : "Text");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Text");
        // Let the wheel scroll the conversation instead of stopping at the bubble.
        box.PreviewMouseWheel += (_, e) => { Scroll.ScrollToVerticalOffset(Scroll.VerticalOffset - e.Delta / 2.0); e.Handled = true; };
        var content = new StackPanel();
        if (name is not null)
            content.Children.Add(Coloured(new TextBlock { Text = name, FontSize = 11.5, Margin = new Thickness(2, 0, 0, 2) }, "Muted"));
        if (attachment?.File is { IsPdf: false } image)
            content.Children.Add(new Image { Source = ReadImage(image, 520), MaxWidth = 260, MaxHeight = 130, Margin = new Thickness(0, 2, 0, 6), HorizontalAlignment = HorizontalAlignment.Left });
        content.Children.Add(box);
        if ((attachment?.Name ?? (attachment?.Text is { } quoted ? Short(quoted, 160) : null)) is { } source)
            content.Children.Add(Coloured(new TextBlock { Text = source, Opacity = 0.8, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 2, 0) }, "OnAccent"));
        var bubble = new Border
        {
            Child = content, CornerRadius = fromUser ? new CornerRadius(18, 18, 5, 18) : new CornerRadius(18, 18, 18, 5), Padding = new Thickness(11, 8, 11, 9), Margin = new Thickness(0, 0, 0, 8),
            MaxWidth = 470,
            HorizontalAlignment = fromUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        bubble.SetResourceReference(Border.BackgroundProperty, fromUser ? "Accent" : "Raised");
        place ??= Messages;
        if (place != Messages) (bubble.HorizontalAlignment, bubble.MaxWidth) = (HorizontalAlignment.Stretch, double.PositiveInfinity);
        place.Children.Add(bubble);
        ChatChanged(bubble, fromUser ? 24 : place == Messages ? -24 : 0);
        return box;
    }

    private TextBlock AddNote(string text, Panel? place = null)
    {
        var note = new TextBlock
        {
            Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 0, 6, 10),
        };
        Coloured(note, "Muted");
        (place ?? Messages).Children.Add(note);
        ChatChanged(note, 0);
        return note;
    }

    /// <summary>Lets a new message slide in and the island grow with it.</summary>
    private void ChatChanged(UIElement added, double fromSide)
    {
        ChatEmpty.Visibility = Visibility.Collapsed;
        if (!_open || _view != View.Chat) return;
        NewChat.Visibility = Visibility.Visible;
        Motion.Enter(added, fromSide, 10);
        ResizeOpen();
        Scroll.ScrollToEnd();
    }

    private void AddCopy(TextBox box, string text)
    {
        var copy = new Button { Content = "Copy", Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(-5, 3, 0, -3) };
        copy.Click += async (_, _) =>
        {
            try { Clipboard.SetDataObject(text, true); copy.Content = "Copied"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Could not copy"; }
            await Task.Delay(1500);
            copy.Content = "Copy";
        };
        ((StackPanel)box.Parent).Children.Add(copy);
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_reply is not null) _reply.Cancel(); else await SendAsync();
    }

    private void NewChat_Click(object sender, RoutedEventArgs e) => StartNewChat();

    private void StartNewChat()
    {
        var running = _reply;
        _reply = null;
        running?.Cancel();
        SetBusy(false);
        _history.Clear();
        Messages.Children.Clear();
        ChatEmpty.Visibility = Visibility.Visible;
        Attach(null);
        ShowView(View.Chat);
        Motion.Enter(ChatEmpty, 0, 12);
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
        if (_open) Dispatcher.BeginInvoke(() => ResizeOpen(), DispatcherPriority.Loaded); // a long question makes the bar grow
    }
}
