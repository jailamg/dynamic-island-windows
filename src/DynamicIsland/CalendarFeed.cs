using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using DynamicIsland.Ai;

namespace DynamicIsland;

/// <summary>One event, in this PC's time. An all-day event ends at midnight after its last day.</summary>
public sealed record CalendarEntry(string Title, DateTime Start, DateTime End, bool AllDay, string Place, string? JoinUrl);

/// <summary>Reads calendars from private iCal links (Google, Outlook, iCloud and others). It can only read them, never change them.</summary>
public sealed partial class CalendarFeed
{
    public const int Days = 14;
    private const int LargestDownload = 30_000_000, MostEntries = 5000;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = LargestDownload };
    private readonly HashSet<(string, DateTime, bool)> _seen = [];
    private Dictionary<string, IReadOnlyList<CalendarEntry>> _byLink = [];
    private int _round;

    public IReadOnlyList<CalendarEntry> Entries { get; private set; } = [];
    /// <summary>Set when a calendar could not be updated; the events from last time are kept.</summary>
    public string? Problem { get; private set; }
    public bool Loaded { get; private set; }
    public event Action? Changed;

    public async Task RefreshAsync(IReadOnlyList<string> links)
    {
        var round = ++_round;
        var results = await Task.WhenAll(links.Distinct().Select(async link =>
        {
            try { return (Link: link, Found: (IReadOnlyList<CalendarEntry>?)(await LoadAsync(link, default)).Entries, Problem: (string?)null); }
            catch (ChatException e) { return (link, null, e.Message); }
        }));
        if (round != _round) return; // the links were changed meanwhile
        _byLink = results.ToDictionary(r => r.Link, r => r.Found ?? _byLink.GetValueOrDefault(r.Link) ?? []);
        Entries = _byLink.Values.SelectMany(e => e).Distinct().OrderBy(e => e.Start).ThenBy(e => e.End).ToList();
        Problem = results.Select(r => r.Problem).FirstOrDefault(p => p is not null);
        Loaded = true;
        Changed?.Invoke();
    }

    /// <summary>Events that are not over yet. All-day events come after the timed ones of the same day.</summary>
    public IEnumerable<CalendarEntry> Upcoming(DateTime now) => Entries.Where(e => e.End > now || e.Start >= now)
        .OrderBy(e => (e.Start < now.Date ? now.Date : e.Start.Date, e.AllDay)).ThenBy(e => e.Start);

    /// <summary>The event to remind about: about to start, or started within the last minute.</summary>
    public CalendarEntry? Soon(DateTime now, int minutesBefore) => minutesBefore <= 0 ? null : Entries.FirstOrDefault(e =>
        !e.AllDay && e.Start.AddMinutes(-minutesBefore) <= now && now < e.Start.AddMinutes(1) && !_seen.Contains((e.Title, e.Start, now >= e.Start)));

    /// <summary>Stops the reminder. One given before the start comes back once, when the event starts.</summary>
    public void MarkSeen(CalendarEntry e, DateTime now) => _seen.Add((e.Title, e.Start, now >= e.Start));

    public static async Task<(string Name, IReadOnlyList<CalendarEntry> Entries)> LoadAsync(string link, CancellationToken ct)
    {
        try
        {
            using var response = await Http.GetAsync(CleanLink(link) ?? throw new ChatException("This is not a calendar link. It must start with https:// or webcal://."), ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.Gone)
                throw new ChatException("The calendar link no longer works. Copy it again from your calendar.");
            if (!response.IsSuccessStatusCode) throw new ChatException($"The calendar could not be read ({(int)response.StatusCode}).");
            var text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(ct));
            // A calendar made to never end cannot be stopped, only left behind. It is not started a second time.
            if (Stuck.TryGetValue(link, out var earlier) && !earlier.IsCompleted) throw TooLong();
            var work = Task.Run(() => (NameIn(text), Read(text, DateTime.Now)), ct);
            try { return await work.WaitAsync(TimeSpan.FromSeconds(30), ct); }
            catch (TimeoutException) { Stuck[link] = work; throw TooLong(); }
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new ChatException("The calendar could not be reached. Check your internet connection.");
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> Stuck = new();

    private static ChatException TooLong() => new("The calendar took too long to read. One of its events may repeat without end.");

    /// <summary>Returns the https address, or null when this cannot be a calendar link.</summary>
    public static Uri? CleanLink(string link)
    {
        link = link.Trim();
        if (link.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) link = "https" + link[6..];
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return null;
#if DEBUG
        if (uri is { IsLoopback: true, Scheme: "http" }) return uri; // the test server
#endif
        return uri.Scheme == Uri.UriSchemeHttps ? uri : null;
    }

    private static string NameIn(string text) =>
        Regex.Match(text, @"^X-WR-CALNAME[^:\r\n]*:(.+?)\r?$", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value.Trim().Replace("\\,", ",") : "Calendar";

    /// <summary>The events from <paramref name="now"/> on, for <see cref="Days"/> days, with repeating events written out.</summary>
    public static IReadOnlyList<CalendarEntry> Read(string text, DateTime now)
    {
        if (!text.TrimStart('\uFEFF', ' ', '\r', '\n').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new ChatException("This link opens a web page, not a calendar. In Google Calendar, copy the \"Secret address in iCal format\".");
        try
        {
            var from = new CalDateTime(now.ToUniversalTime().AddDays(-1), "UTC");
            var until = now.Date.AddDays(Days + 1);
            var found = new List<CalendarEntry>();
            foreach (var calendar in CalendarCollection.Load(text))
            {
                // One event that cannot be read (an unknown time zone, say) must not hide all the others.
                foreach (var e in calendar.Events.ToList())
                {
                    try { if (e.Start is null || RepeatsTooOften(e)) calendar.Events.Remove(e); else foreach (var o in e.GetOccurrences(from).Take(1)) ToEntry(o); }
                    catch (Exception) { calendar.Events.Remove(e); }
                }
                // Occurrences come in order of time and may go on for ever. One extra day, as all-day events have no time zone.
                foreach (var o in calendar.GetOccurrences<CalendarEvent>(from).TakeWhile(o => LocalTime(o.Period.StartTime) < until.AddDays(1)))
                {
                    if (((CalendarEvent)o.Source).Status != "CANCELLED" && ToEntry(o) is var entry && entry.Start < until && (entry.End > now || entry.Start >= now))
                    {
                        found.Add(entry);
                        if (found.Count == MostEntries) break;
                    }
                }
            }
            return found;
        }
        catch (Exception e) when (e is not ChatException) { throw new ChatException("The calendar sent something the app could not read."); }
    }

    /// <summary>An invitation can come from anyone, and one that repeats every second would keep the PC busy for ever.</summary>
#pragma warning disable CS0618 // old, but a calendar may still use them
    private static bool RepeatsTooOften(CalendarEvent e) => e.RecurrenceRules.Concat(e.ExceptionRules).Any(r =>
        r.Frequency is FrequencyType.Secondly or FrequencyType.Minutely || (long)Math.Max(1, r.ByHour.Count) * Math.Max(1, r.ByMinute.Count) * Math.Max(1, r.BySecond.Count) > 24);
#pragma warning restore CS0618

    private static CalendarEntry ToEntry(Occurrence o)
    {
        var e = (CalendarEvent)o.Source;
        var start = LocalTime(o.Period.StartTime);
        var allDay = !o.Period.StartTime.HasTime;
        var end = o.Period.EffectiveEndTime is { } t ? LocalTime(t) : start;
        if (allDay && end <= start) end = start.AddDays(1);
        var title = string.IsNullOrWhiteSpace(e.Summary) ? "Busy" : OneLine(e.Summary);
        var extra = e.Properties.Where(p => p.Name is "X-GOOGLE-CONFERENCE" or "X-MICROSOFT-SKYPETEAMSMEETINGURL").Select(p => p.Value?.ToString());
        var join = MeetingLink().Match(string.Join('\n', [.. extra, e.Location, e.Url?.ToString(), e.Description]));
        // A meeting link as the place says nothing: the Join button covers it.
        var place = OneLine(e.Location ?? "");
        return new(title, start, end, allDay, place.StartsWith("https://") ? "" : place, join.Success ? SafeLink(WebUtility.HtmlDecode(join.Value)) : null);
    }

    private static DateTime LocalTime(CalDateTime t) => !t.HasTime || t.IsFloating
        ? DateTime.SpecifyKind(t.Value, DateTimeKind.Unspecified)
        : DateTime.SpecifyKind(t.AsUtc.ToLocalTime(), DateTimeKind.Unspecified);

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The address as a browser reads it, with quotes and spaces encoded, if it is still a meeting service.</summary>
    private static string? SafeLink(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 && uri.IsDefaultPort && MeetingLink().Match(uri.AbsoluteUri) is { Success: true, Index: 0 }
            ? uri.AbsoluteUri.Replace("'", "%27") : null;

    // Only known meeting services: an invitation can come from anyone.
    [GeneratedRegex(@"https://(?:meet\.google\.com|(?:[\w-]+\.)*zoom\.us|teams\.microsoft\.com|teams\.live\.com|(?:[\w-]+\.)+webex\.com)/[^\s""'<>\\)\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex MeetingLink();

    // ---- How events are written ----

    public static string Day(DateTime day, DateTime now) => (day.Date - now.Date).Days switch
    {
        <= 0 => "Today", 1 => "Tomorrow", _ => day.ToString("ddd d MMM", CultureInfo.InvariantCulture),
    };

    public static string When(CalendarEntry e, DateTime now) =>
        e.AllDay ? $"{Day(e.Start, now)}, all day"
        : e.Start <= now ? $"Now, until {(e.End.Date > now.Date ? Day(e.End, now) + " " : "")}{Clock(e.End)}"
        : $"{Day(e.Start, now)} {Clock(e.Start)}";

    /// <summary>The time comes first, so it stays readable when a long title is cut off.</summary>
    public static string Reminder(CalendarEntry e, DateTime now) =>
        now >= e.Start ? $"Now · {e.Title}" : $"In {Math.Ceiling((e.Start - now).TotalMinutes)} min · {e.Title}";

    /// <summary>The calendar as text, for the AI.</summary>
    public string ForAi(DateTime now)
    {
        var text = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"Now: {now:dddd d MMMM yyyy HH:mm}. My events for the next {Days} days:");
        foreach (var e in Upcoming(now))
        {
            text.Append(CultureInfo.InvariantCulture, $"- {e.Start:ddd d MMM yyyy}");
            if (!e.AllDay) text.Append(CultureInfo.InvariantCulture, $" {e.Start:HH:mm} to {(e.End.Date > e.Start.Date ? e.End.ToString("ddd d MMM ", CultureInfo.InvariantCulture) : "")}{e.End:HH:mm}");
            else if (e.End > e.Start.AddDays(1)) text.Append(CultureInfo.InvariantCulture, $" to {e.End.AddDays(-1):ddd d MMM yyyy}, all day");
            else text.Append(", all day");
            text.Append(": ").Append(e.Title);
            if (e.Place.Length > 0) text.Append(" (").Append(e.Place).Append(')');
            text.AppendLine();
        }
        return text.ToString().TrimEnd();
    }

    private static string Clock(DateTime t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);
}
