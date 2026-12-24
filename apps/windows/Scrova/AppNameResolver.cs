using Windows.ApplicationModel;

namespace Scrova;

/// <summary>Turns the AppUserModelID of a media session into the name of its app. UI thread only.</summary>
internal sealed class AppNameResolver
{
    // Null when there is nothing worth showing. Playback asks every second, and reading a
    // package manifest is too slow for that.
    private readonly Dictionary<string, string?> _names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Human-readable name of the app that owns the session, or null when none can be
    /// determined. Packaged apps resolve through their manifest ("Apple Music");
    /// otherwise the AUMID is trimmed ("Spotify.exe" → "Spotify"). A bare entry-point
    /// name such as "App" ("Vendor.Product_hash!App") says nothing, so it yields null.
    /// </summary>
    public string? Resolve(string? appId)
    {
        if (appId is null)
        {
            return null;
        }

        if (!_names.TryGetValue(appId, out var name))
        {
            name = FromManifest(appId) ?? FromAppId(appId);
            _names[appId] = name;
        }

        return name;
    }

    private static string? FromManifest(string appId)
    {
        try
        {
            return Meaningful(AppInfo.GetFromAppUserModelId(appId)?.DisplayInfo?.DisplayName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not a packaged app (e.g. "Spotify.exe"), or the package is gone.
            return null;
        }
    }

    private static string? FromAppId(string appId)
    {
        var name = appId[(appId.LastIndexOf('!') + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return Meaningful(name);
    }

    private static string? Meaningful(string? name)
    {
        name = name?.Trim();
        return string.IsNullOrEmpty(name) || name.Equals("App", StringComparison.OrdinalIgnoreCase) ? null : name;
    }
}
