using System.Text.Json;
using uniffi.scrova_core;

namespace Scrova.Core;

/// <summary>
/// Stores scrobble timing as JSON in <c>%LOCALAPPDATA%\Scrova\settings.json</c>.
/// </summary>
public sealed class JsonScrobbleSettingsStore : IScrobbleSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _filePath;
    private readonly object _sync = new();

    public JsonScrobbleSettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? ScrovaPaths.SettingsFilePath;
    }

    public ScrobbleRules Load()
    {
        lock (_sync)
        {
            if (!File.Exists(_filePath))
            {
                return ScrobbleTiming.LastfmDefault;
            }

            try
            {
                var payload = JsonSerializer.Deserialize<StoredSettings>(
                    File.ReadAllBytes(_filePath),
                    JsonOptions);
                if (payload is null)
                {
                    return ScrobbleTiming.LastfmDefault;
                }

                // Each field falls back independently so an older or hand-edited
                // file with one missing key still keeps the other setting. Out-of-range
                // percentages are left for Rust to clamp when they are applied.
                var percent = payload.Percent is { } stored
                    ? (byte)Math.Clamp(stored, byte.MinValue, byte.MaxValue)
                    : ScrobbleTiming.LastfmDefault.Percent;
                return new ScrobbleRules(
                    Percent: percent,
                    CapAtFourMinutes: payload.CapAtFourMinutes ?? ScrobbleTiming.LastfmDefault.CapAtFourMinutes);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                AppLog.Error("settings.load", ex);
                // Corrupt or unreadable file: behave as if the user never changed the default.
                return ScrobbleTiming.LastfmDefault;
            }
        }
    }

    public void Save(ScrobbleRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        lock (_sync)
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var payload = JsonSerializer.SerializeToUtf8Bytes(
                new StoredSettings(rules.Percent, rules.CapAtFourMinutes),
                JsonOptions);

            // Atomic replace prevents a half-written file if the process exits mid-save.
            var tempPath = _filePath + ".tmp";
            File.WriteAllBytes(tempPath, payload);
            File.Move(tempPath, _filePath, overwrite: true);
        }
    }

    private sealed record StoredSettings(int? Percent, bool? CapAtFourMinutes);
}
