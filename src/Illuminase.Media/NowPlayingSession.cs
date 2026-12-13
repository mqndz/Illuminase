using System.Runtime.Versioning;
using Illuminase.Core;
using Illuminase.Core.Media;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Illuminase.Media;

/// <summary>
/// Wraps the Windows System Media Transport Controls session manager: reads now-playing
/// metadata and album artwork from whatever app currently holds the active media session,
/// and can send transport commands back to it.
///
/// This is the entire mechanism behind "connect to Spotify and control it" - SMTC is an
/// OS-level API that any media app (Spotify, a browser, a video player) already publishes to
/// when it plays something, so there is no Spotify-specific code, no login, no network call
/// and nothing to authenticate. See docs/PRIVACY.md.
///
/// Structured like Illuminase.Audio's SystemAudioCapture: owns the OS subscription, publishes the
/// latest snapshot as a plain field read, and never throws - a missing or unsupported API
/// degrades to <see cref="IsSupported"/> = false rather than taking the app down.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class NowPlayingSession : IDisposable
{
    private readonly Lock _gate = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private bool _disposed;

    /// <summary>False when SMTC itself could not be reached - an older Windows build, or the API blocked by policy.</summary>
    public bool IsSupported { get; private set; } = true;

    public NowPlayingInfo Current { get; private set; } = NowPlayingInfo.None;
    public AlbumPalette Palette { get; private set; } = AlbumPalette.Failed;

    /// <summary>
    /// The current track's artwork, encoded (PNG/JPEG, whatever the session provided) - for
    /// display, not for the colour pipeline. Kept separate from <see cref="Current"/> per
    /// NowPlayingInfo's own design note: artwork is large and changes less often than the
    /// surrounding metadata, so a title-only update should not force a UI image re-decode.
    /// </summary>
    public byte[]? ArtworkBytes { get; private set; }

    /// <summary>
    /// Raised whenever now-playing metadata, playback state, or the extracted palette
    /// changes. Fires on whatever background thread the WinRT callback arrived on - the
    /// caller must marshal to the UI thread itself, exactly as for AudioAnalyzer.
    /// </summary>
    public event Action? NowPlayingChanged;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            AttachSession(_manager.GetCurrentSession());
        }
        catch (Exception ex)
        {
            Log.Warn("System media transport controls are not available; now-playing is disabled.", ex);
            IsSupported = false;
        }
    }

    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
        => AttachSession(sender.GetCurrentSession());

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        lock (_gate)
        {
            if (_disposed) return;

            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            }

            _session = session;

            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            }
        }

        _ = RefreshAsync(session);
    }

    private void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => _ = RefreshAsync(sender);

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => _ = RefreshAsync(sender);

    private async Task RefreshAsync(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session is null)
        {
            Current = NowPlayingInfo.None;
            Palette = AlbumPalette.Failed;
            NowPlayingChanged?.Invoke();
            return;
        }

        try
        {
            var playback = session.GetPlaybackInfo();
            var controls = playback?.Controls;
            var props = await session.TryGetMediaPropertiesAsync();

            var info = new NowPlayingInfo
            {
                HasSession = true,
                Title = string.IsNullOrWhiteSpace(props?.Title) ? null : props.Title,
                Artist = string.IsNullOrWhiteSpace(props?.Artist) ? null : props.Artist,
                AlbumTitle = string.IsNullOrWhiteSpace(props?.AlbumTitle) ? null : props.AlbumTitle,
                SourceAppName = ResolveAppName(session.SourceAppUserModelId),
                State = ToPlaybackState(playback?.PlaybackStatus),
                CanPlay = controls?.IsPlayEnabled ?? false,
                CanPause = controls?.IsPauseEnabled ?? false,
                CanSkipNext = controls?.IsNextEnabled ?? false,
                CanSkipPrevious = controls?.IsPreviousEnabled ?? false,
            };

            // The session can change again while this refresh was awaiting; a stale result
            // must not overwrite what a newer refresh already published.
            lock (_gate) { if (!ReferenceEquals(session, _session)) return; }

            Current = info;

            if (props?.Thumbnail is { } thumbnail)
            {
                // Two independent reads of the same thumbnail reference: one for the pixels
                // the colour extractor needs, one for the encoded bytes the UI displays.
                // IRandomAccessStreamReference.OpenReadAsync opens a fresh stream each call,
                // so this is safe, and a thumbnail is small enough that decoding it twice is
                // cheaper than plumbing a shared buffer through two very different consumers.
                ArtworkBytes = await ReadEncodedBytesAsync(thumbnail);
                Palette = await AlbumArtDecoder.DecodeAsync(thumbnail);
            }
            else
            {
                ArtworkBytes = null;
                Palette = AlbumPalette.Failed;
            }

            NowPlayingChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warn("Failed to read now-playing metadata.", ex);
            Current = NowPlayingInfo.None;
            Palette = AlbumPalette.Failed;
            NowPlayingChanged?.Invoke();
        }
    }

    private static async Task<byte[]?> ReadEncodedBytesAsync(IRandomAccessStreamReference thumbnailRef)
    {
        try
        {
            using var stream = await thumbnailRef.OpenReadAsync();
            if (stream.Size == 0) return null;

            using var reader = new DataReader(stream);
            await reader.LoadAsync((uint)stream.Size);
            var bytes = new byte[stream.Size];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read album artwork bytes.", ex);
            return null;
        }
    }

    private static PlaybackState ToPlaybackState(GlobalSystemMediaTransportControlsSessionPlaybackStatus? status)
        => status switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => PlaybackState.Playing,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => PlaybackState.Paused,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => PlaybackState.Stopped,
            _ => PlaybackState.Closed,
        };

    /// <summary>
    /// Turns the raw AppUserModelId SMTC reports into something presentable. Tries the
    /// packaged-app display name first; falls back to a lightly cleaned-up raw id, because
    /// SMTC gives no guarantee the source is a packaged app at all.
    /// </summary>
    private static string? ResolveAppName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return null;

        try
        {
            var info = global::Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(aumid);
            if (info?.DisplayInfo?.DisplayName is { Length: > 0 } name) return name;
        }
        catch
        {
            // Not a packaged app, or AppInfo could not resolve it - fall through.
        }

        var cleaned = aumid.Split('!')[0];
        if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[..^4];

        return cleaned;
    }

    // -- Transport controls ---------------------------------------------------------------
    // Each forwards to the session's own Try*Async call and never throws - a control that
    // silently fails to reach an app that closed mid-command is expected, not exceptional.

    public Task<bool> PlayAsync() => TryControl(s => s.TryPlayAsync());
    public Task<bool> PauseAsync() => TryControl(s => s.TryPauseAsync());
    public Task<bool> TogglePlayPauseAsync() => TryControl(s => s.TryTogglePlayPauseAsync());
    public Task<bool> SkipNextAsync() => TryControl(s => s.TrySkipNextAsync());
    public Task<bool> SkipPreviousAsync() => TryControl(s => s.TrySkipPreviousAsync());

    private async Task<bool> TryControl(Func<GlobalSystemMediaTransportControlsSession, IAsyncOperation<bool>> action)
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate) session = _session;
        if (session is null) return false;

        try
        {
            return await action(session);
        }
        catch (Exception ex)
        {
            Log.Warn("A transport command could not be delivered to the current media session.", ex);
            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            if (_manager is not null) _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            }

            _manager = null;
            _session = null;
        }
    }
}
