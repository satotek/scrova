using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scrova.Core;

/// <summary>
/// Stores the Last.fm session encrypted with Windows DPAPI (<see cref="DataProtectionScope.CurrentUser"/>).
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

    private readonly string _filePath;
    private readonly object _sync = new();

    public DpapiSessionStore(string? filePath = null)
    {
        _filePath = filePath ?? ScrovaPaths.SessionFilePath;
    }

    public LastfmSession? Load()
    {
        lock (_sync)
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            try
            {
                var encrypted = File.ReadAllBytes(_filePath);
                if (encrypted.Length == 0)
                {
                    return null;
                }

                var plaintext = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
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
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var plaintext = JsonSerializer.SerializeToUtf8Bytes(
                new StoredSession(session.Username, session.SessionKey));
            var encrypted = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);

            // Atomic replace prevents a half-written file if the process exits mid-save.
            var tempPath = _filePath + ".tmp";
            File.WriteAllBytes(tempPath, encrypted);
            File.Move(tempPath, _filePath, overwrite: true);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
        }
    }

    private sealed record StoredSession(string Username, string SessionKey);
}
