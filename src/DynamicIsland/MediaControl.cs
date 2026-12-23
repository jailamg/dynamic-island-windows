using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace DynamicIsland;

public sealed record NowPlaying(string Title, string Artist, bool Playing, bool CanToggle, bool CanPrevious, bool CanNext, ImageSource? Art);

/// <summary>
/// What is playing in any app that reports to Windows (Spotify, browsers, Media Player…), and control of it.
/// This is the same information Windows shows in its own media flyout.
/// </summary>
public sealed class MediaControl(Dispatcher dispatcher)
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private int _refresh;

    public NowPlaying? Current { get; private set; }

    /// <summary>Raised on the UI thread.</summary>
    public event Action? Changed;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => dispatcher.BeginInvoke(FollowSession);
            FollowSession();
        }
        catch (Exception e) when (IsWindowsError(e)) { /* no media information on this PC: the row stays hidden */ }
    }

    public Task ToggleAsync() => Send(s => s.TryTogglePlayPauseAsync().AsTask());
    public Task PreviousAsync() => Send(s => s.TrySkipPreviousAsync().AsTask());
    public Task NextAsync() => Send(s => s.TrySkipNextAsync().AsTask());

    private void FollowSession()
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMediaChanged;
            _session.PlaybackInfoChanged -= OnPlaybackChanged;
        }
        try { _session = _manager?.GetCurrentSession(); }
        catch (Exception e) when (IsWindowsError(e)) { _session = null; }
        if (_session is not null)
        {
            _session.MediaPropertiesChanged += OnMediaChanged;
            _session.PlaybackInfoChanged += OnPlaybackChanged;
        }
        _ = RefreshAsync();
    }

    private void OnMediaChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => dispatcher.BeginInvoke(RefreshAsync);
    private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => dispatcher.BeginInvoke(RefreshAsync);

    private async Task RefreshAsync()
    {
        // Players send several changes at once; only the newest reading counts.
        var turn = ++_refresh;
        NowPlaying? now = null;
        if (_session is { } session)
        {
            try
            {
                var media = await session.TryGetMediaPropertiesAsync();
                var playback = session.GetPlaybackInfo();
                if (media is not null && playback is not null && !string.IsNullOrWhiteSpace(media.Title))
                    now = new NowPlaying(media.Title.Trim(), media.Artist?.Trim() ?? "",
                        playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                        playback.Controls.IsPlayPauseToggleEnabled || playback.Controls.IsPauseEnabled || playback.Controls.IsPlayEnabled,
                        playback.Controls.IsPreviousEnabled, playback.Controls.IsNextEnabled, await ReadArtAsync(media));
            }
            catch (Exception e) when (IsWindowsError(e)) { /* the player closed while we were asking */ }
        }
        if (turn != _refresh) return;
        Current = now;
        Changed?.Invoke();
    }

    private static async Task<ImageSource?> ReadArtAsync(GlobalSystemMediaTransportControlsSessionMediaProperties media)
    {
        if (media.Thumbnail is null) return null;
        try
        {
            using var source = await media.Thumbnail.OpenReadAsync();
            using var memory = new MemoryStream();
            await source.AsStreamForRead().CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 96;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (IsWindowsError(e) || e is NotSupportedException or IOException or ArgumentException) { return null; }
    }

    private async Task Send(Func<GlobalSystemMediaTransportControlsSession, Task> command)
    {
        if (_session is not { } session) return;
        try { await command(session); }
        catch (Exception e) when (IsWindowsError(e)) { /* the player closed */ }
    }

    private static bool IsWindowsError(Exception e) => e is COMException or UnauthorizedAccessException or InvalidOperationException or FileNotFoundException;
}
