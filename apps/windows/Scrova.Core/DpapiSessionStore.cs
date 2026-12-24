using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scrova.Core;

/// <summary>
/// Stores the Last.fm session and the ListenBrainz token encrypted with Windows DPAPI
/// (<see cref="DataProtectionScope.CurrentUser"/>).
/// </summary>
/// <remarks>
/// Unpackaged WinUI 3 apps have no package identity, so a DPAPI-encrypted file under
/// <c>%LOCALAPPDATA%\Scrova</c> avoids Credential Locker packaging caveats while still
/// binding the ciphertext to the signed-in Windows user account.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class DpapiSessionStore : ISessionStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Scrova.LastfmSession.v1");
    private static readonly byte[] ListenBrainzEntropy = Encoding.UTF8.GetBytes("Scrova.ListenBrainzSession.v1");

    private readonly string _filePath;
    private readonly string _listenBrainzFilePath;
    private readonly object _sync = new();

    public DpapiSessionStore(string? filePath = null, string? listenBrainzFilePath = null)
    {
        _filePath = filePath ?? ScrovaPaths.SessionFilePath;
        _listenBrainzFilePath = listenBrainzFilePath ?? ScrovaPaths.ListenBrainzSessionFilePath;
    }

    public LastfmSession? Load()
    {
        lock (_sync)
        {
            try
            {
                var plaintext = ReadProtected(_filePath, Entropy);
                if (plaintext is null)
                {
                    return null;
                }

                var payload = JsonSerializer.Deserialize<StoredSession>(plaintext);
                if (payload is null
                    || string.IsNullOrWhiteSpace(payload.Username)
                    || string.IsNullOrWhiteSpace(payload.SessionKey))
                {
                    return null;
                }

                return new LastfmSession(payload.Username, payload.SessionKey);
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
            {
                AppLog.Error("session.load-lastfm", ex);
                // Corrupt file or data encrypted under a different Windows profile: treat as signed out.
                return null;
            }
        }
    }

    public void Save(LastfmSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        lock (_sync)
        {
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(
                new StoredSession(session.Username, session.SessionKey));
            WriteProtected(_filePath, Entropy, plaintext);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            DeleteIfExists(_filePath);
        }
    }

    public ListenBrainzSession? LoadListenBrainz()
    {
        lock (_sync)
        {
            try
            {
                var plaintext = ReadProtected(_listenBrainzFilePath, ListenBrainzEntropy);
                if (plaintext is null)
                {
                    return null;
                }

                var payload = JsonSerializer.Deserialize<StoredListenBrainzSession>(plaintext);
                if (payload is null
                    || string.IsNullOrWhiteSpace(payload.Username)
                    || string.IsNullOrWhiteSpace(payload.Token))
                {
                    return null;
                }

                return new ListenBrainzSession(payload.Username, payload.Token);
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
            {
                AppLog.Error("session.load-listenbrainz", ex);
                // Corrupt file or data encrypted under a different Windows profile: treat as disconnected.
                return null;
            }
        }
    }

    public void SaveListenBrainz(ListenBrainzSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        lock (_sync)
        {
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(
                new StoredListenBrainzSession(session.Username, session.Token));
            WriteProtected(_listenBrainzFilePath, ListenBrainzEntropy, plaintext);
        }
    }

    public void ClearListenBrainz()
    {
        lock (_sync)
        {
            DeleteIfExists(_listenBrainzFilePath);
        }
    }

    private static byte[]? ReadProtected(string filePath, byte[] entropy)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        var encrypted = File.ReadAllBytes(filePath);
        if (encrypted.Length == 0)
        {
            return null;
        }

        return ProtectedData.Unprotect(encrypted, entropy, DataProtectionScope.CurrentUser);
    }

    private static void WriteProtected(string filePath, byte[] entropy, byte[] plaintext)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var encrypted = ProtectedData.Protect(plaintext, entropy, DataProtectionScope.CurrentUser);

        // Atomic replace prevents a half-written file if the process exits mid-save.
        var tempPath = filePath + ".tmp";
        File.WriteAllBytes(tempPath, encrypted);
        File.Move(tempPath, filePath, overwrite: true);
    }

    private static void DeleteIfExists(string filePath)
    {
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
    }

    private sealed record StoredSession(string Username, string SessionKey);

    private sealed record StoredListenBrainzSession(string Username, string Token);
}
