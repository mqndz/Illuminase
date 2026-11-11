namespace Lumn.Core.Settings;

/// <summary>
/// A saved bundle of look-and-feel settings that can be applied in one step: colours,
/// animation, glow, thickness, audio sensitivity, display target and FPS - exactly the field
/// list the brief specifies for profiles.
///
/// Deliberately excludes <see cref="GeneralSettings"/>: startup registration, fullscreen
/// policy and the low-battery threshold are machine/user-level preferences, not part of a
/// "look" a profile bundles, so switching profiles never touches them.
///
/// Reuses the existing nested settings records directly rather than duplicating their fields,
/// so a profile automatically tracks any field added to those sections later, and the normal
/// <see cref="LumnSettings.Validated"/> clamping still applies once a profile is merged back
/// into the running settings.
/// </summary>
public sealed record LumnProfile
{
    public required string Name { get; init; }

    public LightingSettings Lighting { get; init; } = new();
    public MusicSettings Music { get; init; } = new();
    public DisplaySettings Display { get; init; } = new();
    public PerformanceSettings Performance { get; init; } = new();

    public static LumnProfile FromSettings(string name, LumnSettings settings) => new()
    {
        Name = name,
        Lighting = settings.Lighting,
        Music = settings.Music,
        Display = settings.Display,
        Performance = settings.Performance,
    };

    /// <summary>Merges this profile's sections into an existing settings record and marks it active.</summary>
    public LumnSettings ApplyTo(LumnSettings baseSettings) => baseSettings with
    {
        Lighting = Lighting,
        Music = Music,
        Display = Display,
        Performance = Performance,
        ActiveProfile = Name,
    };
}
