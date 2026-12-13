using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Illuminase.Core.Settings;

/// <summary>
/// Loads and saves <see cref="IlluminaseProfile"/> files under %APPDATA%\Illuminase\profiles\, one JSON
/// file per profile. Mirrors <see cref="SettingsStore"/>'s atomic-write and
/// never-throw-on-load discipline exactly: the same "a crash mid-save must never corrupt a
/// file" and "a hand-edited or corrupt file degrades gracefully" reasoning applies here too.
/// </summary>
public sealed class ProfileStore
{
    private readonly string _directory;
    private readonly object _writeLock = new();

    public ProfileStore(string? directory = null)
    {
        _directory = directory ?? IlluminasePaths.ProfilesDirectory;
    }

    public IReadOnlyList<string> ListNames()
    {
        try
        {
            if (!Directory.Exists(_directory)) return [];

            return Directory.EnumerateFiles(_directory, "*.json")
                .Select(path => Desanitize(Path.GetFileNameWithoutExtension(path)))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not list profiles.", ex);
            return [];
        }
    }

    public bool Exists(string name) => File.Exists(PathFor(name));

    public IlluminaseProfile? Load(string name)
    {
        var path = PathFor(name);

        try
        {
            if (!File.Exists(path)) return null;

            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return null;

            // Reflection rather than the generated context, so that a profile saved by an older
            // build keeps the declared default of any setting it predates. See JsonRead.
            return JsonSerializer.Deserialize<IlluminaseProfile>(json, JsonRead.Options);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not load profile \"{name}\".", ex);
            return null;
        }
    }

    public void Save(IlluminaseProfile profile)
    {
        lock (_writeLock)
        {
            try
            {
                Directory.CreateDirectory(_directory);

                var path = PathFor(profile.Name);
                var json = JsonSerializer.Serialize(profile, IlluminaseJsonContext.Default.IlluminaseProfile);
                var temp = path + ".tmp";

                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(path))
                    File.Replace(temp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                else
                    File.Move(temp, path);
            }
            catch (Exception ex)
            {
                Log.Error($"Failed to save profile \"{profile.Name}\".", ex);
            }
        }
    }

    public void Delete(string name)
    {
        try
        {
            var path = PathFor(name);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not delete profile \"{name}\".", ex);
        }
    }

    /// <summary>
    /// Writes the brief's five example profiles the first time there are no profiles at all.
    /// Real, fully editable profile files written through the normal <see cref="Save"/> path
    /// - not hardcoded UI state - so nothing about them is faked. Never overwrites an
    /// existing profile, so it is safe to call unconditionally at every startup.
    /// </summary>
    public void SeedDefaultsIfEmpty()
    {
        if (ListNames().Count > 0) return;

        foreach (var profile in DefaultProfiles())
            Save(profile);
    }

    private static IEnumerable<IlluminaseProfile> DefaultProfiles()
    {
        yield return new IlluminaseProfile
        {
            Name = "Gaming",
            Lighting = new LightingSettings
            {
                PrimaryColor = "#F87171",
                SecondaryColor = "#7C3AED",
                Animation = AnimationMode.Pulse,
                AnimationSpeed = 0.6,
                Glow = 0.85,
                Thickness = 0.3,
            },
            Music = new MusicSettings { SyncMode = MusicSyncMode.Off },
            Performance = new PerformanceSettings { FpsLimit = 144, Quality = QualityLevel.High },
        };

        yield return new IlluminaseProfile
        {
            Name = "Spotify",
            Lighting = new LightingSettings { Animation = AnimationMode.MusicReactive, Glow = 0.75 },
            Music = new MusicSettings { SyncMode = MusicSyncMode.FullReactive, UseAlbumArtColors = true },
        };

        yield return new IlluminaseProfile
        {
            Name = "Work",
            Lighting = new LightingSettings
            {
                Animation = AnimationMode.Static,
                Glow = 0.35,
                Thickness = 0.2,
                UseGradient = false,
                PrimaryColor = "#A0A0AE",
                SecondaryColor = "#6E6E7C",
            },
            Music = new MusicSettings { SyncMode = MusicSyncMode.Off },
        };

        yield return new IlluminaseProfile
        {
            Name = "Chill",
            Lighting = new LightingSettings
            {
                Animation = AnimationMode.Breathing,
                AnimationSpeed = 0.25,
                Glow = 0.55,
                PrimaryColor = "#FB923C",
                SecondaryColor = "#7C3AED",
            },
            Music = new MusicSettings { SyncMode = MusicSyncMode.Pulse, Sensitivity = 0.4 },
        };

        yield return new IlluminaseProfile
        {
            Name = "Minimal",
            Lighting = new LightingSettings
            {
                Animation = AnimationMode.Static,
                Glow = 0.25,
                Thickness = 0.12,
                UseGradient = false,
            },
            Music = new MusicSettings { SyncMode = MusicSyncMode.Off },
        };
    }

    private string PathFor(string name) => Path.Combine(_directory, Sanitize(name) + ".json");

    /// <summary>Percent-encodes characters that cannot appear in a Windows file name, so any profile name the user types is representable.</summary>
    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);

        foreach (var c in name)
        {
            if (c == '%' || Array.IndexOf(invalid, c) >= 0)
                sb.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            else
                sb.Append(c);
        }

        return sb.ToString();
    }

    private static string Desanitize(string fileName)
    {
        var sb = new StringBuilder(fileName.Length);

        for (var i = 0; i < fileName.Length; i++)
        {
            if (fileName[i] == '%' && i + 2 < fileName.Length &&
                int.TryParse(fileName.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
            {
                sb.Append((char)code);
                i += 2;
            }
            else
            {
                sb.Append(fileName[i]);
            }
        }

        return sb.ToString();
    }
}
