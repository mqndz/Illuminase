using System.Text.Json;
using System.Text.Json.Serialization;

namespace Illuminase.Core.Settings;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(IlluminaseSettings))]
[JsonSerializable(typeof(IlluminaseProfile))]
internal sealed partial class IlluminaseJsonContext : JsonSerializerContext;

/// <summary>
/// Options used for *reading* configuration, deliberately not the source-generated context.
///
/// The generator cannot assign init-only properties after construction, so it emits a single
/// object initialiser listing every property at once and fills the ones absent from the JSON
/// with the type default rather than the value the property declares. The effect is that any
/// key missing from a section that is otherwise present comes back as 0 or false instead of
/// its default: a config written by an older build, or edited by hand, silently loses settings
/// it never mentioned. Adding a property to a settings record is enough to trigger it for
/// every existing installation.
///
/// The reflection-based serialiser constructs the object first and then assigns only the
/// properties the JSON actually contains, so the declared defaults survive. Reading happens
/// once at startup on a small object, and nothing here is published trimmed, so the cost of
/// giving up the generated path on this side is nil. Writing still uses the generated context.
/// </summary>
internal static class JsonRead
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}

/// <summary>
/// Loads and saves <see cref="IlluminaseSettings"/> to %APPDATA%\Illuminase\config.json.
///
/// Two properties matter here:
///
/// 1. Writes are atomic. The app saves on every settings change, including while the user
///    drags a slider, so a crash or power loss during a write is a realistic event. The
///    file is written to a temporary sibling, flushed to disk, and then swapped in with
///    File.Replace, which is atomic on NTFS. A torn config.json is therefore impossible.
///
/// 2. Loading never throws. A corrupt, truncated, hand-edited or future-versioned file
///    degrades to defaults with a warning in the log. An ambient light utility that
///    refuses to start because of a stray comma would be indefensible.
///
/// Writing uses a source-generated context: no reflection, faster cold start, and no surprises
/// if the assembly is ever trimmed. Reading deliberately does not; see JsonRead for why.
/// </summary>
public sealed class SettingsStore
{
    private readonly string _path;
    private readonly object _writeLock = new();

    public SettingsStore(string? path = null)
    {
        _path = path ?? IlluminasePaths.ConfigFile;
    }

    public IlluminaseSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                Log.Info("No config found; starting from defaults.");
                return IlluminaseSettings.Default;
            }

            var json = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(json))
            {
                Log.Warn("Config file is empty; using defaults.");
                return IlluminaseSettings.Default;
            }

            var loaded = JsonSerializer.Deserialize<IlluminaseSettings>(json, JsonRead.Options);
            if (loaded is null)
            {
                Log.Warn("Config deserialised to null; using defaults.");
                return IlluminaseSettings.Default;
            }

            if (loaded.SchemaVersion > IlluminaseSettings.Default.SchemaVersion)
            {
                // A newer build wrote this. Unknown fields have already been dropped by the
                // deserialiser; the known ones are still meaningful, so use them rather
                // than throwing the user configuration away.
                Log.Warn($"Config schema v{loaded.SchemaVersion} is newer than supported " +
                         $"v{IlluminaseSettings.Default.SchemaVersion}; loading on a best-effort basis.");
            }

            return Migrate(loaded).Validated();
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load settings; falling back to defaults.", ex);
            TryQuarantineCorruptFile();
            return IlluminaseSettings.Default;
        }
    }

    public void Save(IlluminaseSettings settings)
    {
        lock (_writeLock)
        {
            try
            {
                IlluminasePaths.EnsureCreated();

                var json = JsonSerializer.Serialize(settings.Validated(), IlluminaseJsonContext.Default.IlluminaseSettings);
                var temp = _path + ".tmp";

                // Explicit flush-to-disk before the swap. Without it the rename can land
                // before the data does, which is exactly the torn write we are avoiding.
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(_path))
                {
                    // File.Replace is atomic and keeps no backup copy behind.
                    File.Replace(temp, _path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temp, _path);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Failed to save settings.", ex);
            }
        }
    }

    /// <summary>
    /// Applies any schema upgrades. Currently a no-op at v1; kept so that the call site in
    /// Load does not have to change when v2 arrives.
    /// </summary>
    private static IlluminaseSettings Migrate(IlluminaseSettings settings) => settings.SchemaVersion switch
    {
        <= 1 => settings with { SchemaVersion = 1 },
        _ => settings,
    };

    /// <summary>
    /// Moves an unreadable config aside instead of overwriting it, so the user can inspect
    /// or recover it, and so the next save starts from a clean file.
    /// </summary>
    private void TryQuarantineCorruptFile()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var broken = _path + ".corrupt";
            File.Move(_path, broken, overwrite: true);
            Log.Warn($"Moved unreadable config aside to {broken}");
        }
        catch (Exception ex)
        {
            Log.Warn("Could not quarantine the corrupt config file.", ex);
        }
    }
}
