using System.Reflection;

namespace Scrova.Core;

/// <summary>
/// Last.fm API credentials injected at build time. Empty values are allowed so
/// local builds without secrets compile cleanly and simply disable sign-in.
/// </summary>
public sealed record LastfmCredentials(string ApiKey, string SharedSecret)
{
    public const string ApiKeyMetadataKey = "Scrova.LastfmApiKey";
    public const string SharedSecretMetadataKey = "Scrova.LastfmSharedSecret";

    public const string MissingCredentialsNotice =
        "This build has no Last.fm API key, so it cannot sign in.";

    public static LastfmCredentials Empty { get; } = new("", "");

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(SharedSecret);

    public static LastfmCredentials FromAssembly(Assembly assembly)
    {
        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        string apiKey = "";
        string sharedSecret = "";

        foreach (var entry in metadata)
        {
            if (string.Equals(entry.Key, ApiKeyMetadataKey, StringComparison.Ordinal))
            {
                apiKey = entry.Value?.Trim() ?? "";
            }
            else if (string.Equals(entry.Key, SharedSecretMetadataKey, StringComparison.Ordinal))
            {
                sharedSecret = entry.Value?.Trim() ?? "";
            }
        }

        return new LastfmCredentials(apiKey, sharedSecret);
    }

    // Never expose the shared secret in logs or debugger output.
    public override string ToString() =>
        $"LastfmCredentials {{ Configured = {IsConfigured} }}";
}
