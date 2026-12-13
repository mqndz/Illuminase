namespace Illuminase.App.Motion;

/// <summary>
/// Global, UI-thread-only mirror of <c>GeneralSettings.ReducedMotion</c>.
///
/// The dramatic new motion this overhaul adds - spring overshoot, magnetic follow,
/// hover-reveal expansion, the notch's liquid morph - is exactly the kind of thing spec §30
/// asks to be able to turn off. Threading a settings reference through every button template,
/// attached behaviour and code-behind animation call site would be a lot of ceremony for one
/// boolean, so <see cref="AppHost"/>/<c>SettingsViewModel</c> instead push the current value
/// here whenever settings load or change, and <see cref="MotionHelper"/> plus the
/// hover-reveal/magnetic/cursor-glow behaviours read it directly at animation time.
///
/// Deliberately does not touch the pre-existing simple 120-260ms Storyboard fades already in
/// <c>Theme/Controls.xaml</c> (hover halos, the nav rail's selection marker, and so on) - those
/// are restrained enough already that reduced-motion guidance is not really aimed at them, and
/// only the new spring/expansion/morph motion this class gates is worth the complexity of a
/// runtime branch.
/// </summary>
public static class MotionPreferences
{
    public static bool ReducedMotion { get; set; }
}
