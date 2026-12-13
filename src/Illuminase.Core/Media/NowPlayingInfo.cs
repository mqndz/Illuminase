namespace Illuminase.Core.Media;

public enum PlaybackState { Closed, Stopped, Paused, Playing }

/// <summary>
/// The now-playing state of whatever media session Windows currently considers active, at
/// one instant.
///
/// Lives in Illuminase.Core rather than Illuminase.Media so that the UI and lighting engine can consume
/// it without depending on the SMTC capture stack - the same reason
/// <see cref="Illuminase.Core.Audio.AudioSignal"/> lives here instead of in Illuminase.Audio. That keeps
/// this type trivially testable with synthetic values and means nothing downstream needs to
/// know that the data came from Windows.Media.Control.
///
/// Deliberately carries no artwork bytes: artwork is large and changes less often than the
/// metadata around it, so it travels alongside this record rather than inside it, and a
/// title/artist update does not force a UI image re-decode.
/// </summary>
public readonly record struct NowPlayingInfo
{
    public bool HasSession { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? AlbumTitle { get; init; }

    /// <summary>Friendly source name, e.g. "Spotify" or "Microsoft Edge" - whatever SMTC reports.</summary>
    public string? SourceAppName { get; init; }

    public PlaybackState State { get; init; }

    public bool CanPlay { get; init; }
    public bool CanPause { get; init; }
    public bool CanSkipNext { get; init; }
    public bool CanSkipPrevious { get; init; }

    public static NowPlayingInfo None => new()
    {
        HasSession = false,
        State = PlaybackState.Closed,
    };
}
