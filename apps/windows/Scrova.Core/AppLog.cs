using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Scrova.Core;

/// <summary>
/// Records exceptions the app recovers from, so a failure the user saw only as a short
/// message can still be diagnosed afterwards.
/// </summary>
/// <remarks>
/// Writes nowhere until <see cref="Start"/> is called, which keeps tests and tools out of the
/// user's log. Everything written passes through <see cref="LogRedaction"/>.
/// </remarks>
public static class AppLog
{
    private static RollingLogFile? _file;

    public static void Start(string filePath) =>
        Volatile.Write(ref _file, new RollingLogFile(filePath));

    /// <param name="operation">What Scrova was doing, e.g. <c>listenbrainz.validate</c>.</param>
    public static void Error(string operation, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var entry = LogRedaction.Describe(operation, error);
        Debug.WriteLine($"[Scrova] {entry}");
        Volatile.Read(ref _file)?.Write(entry);
    }
}

/// <summary>Formats exceptions for the log without anything that could authenticate as the user.</summary>
public static partial class LogRedaction
{
    private const int MaxEntryLength = 2000;

    public static string Describe(string operation, Exception error)
    {
        var text = new StringBuilder(operation);
        var separator = ": ";
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            text.Append(separator)
                .Append(current.GetType().FullName)
                .Append(": ")
                .Append(current.Message);
            separator = " <- ";
        }

        return Redact(text.ToString());
    }

    /// <summary>
    /// Drops URL queries (Last.fm puts the API key, token, session key and signature there)
    /// and the values of credential-like fields, and folds the text onto one line.
    /// </summary>
    public static string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        text = UrlQuery().Replace(text, "$1?[redacted]");
        text = AuthorizationHeader().Replace(text, "$1[redacted]");
        text = CredentialField().Replace(text, "$1[redacted]");
        text = OpaqueKey().Replace(text, "[redacted]");
        // Response bodies can contain line breaks, which would look like separate entries.
        text = LineBreaks().Replace(text, " ");
        return text.Length <= MaxEntryLength ? text : text[..MaxEntryLength] + "…";
    }

    [GeneratedRegex(@"(https?://[^\s?""'<>()]+)\?[^\s""'<>()]*", RegexOptions.IgnoreCase)]
    private static partial Regex UrlQuery();

    [GeneratedRegex(@"(\bauthorization\b[""']?\s*[:=]\s*[""']?)(?:(?:token|bearer|basic)\s+)?[^\s""',;]+", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex(@"(\b(?:user_?token|token|sk|session_?key|api_?key|api_?sig|(?:shared_?)?secret|password)\b[""']?\s*[:=]\s*[""']?)[^\s""',;&<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialField();

    // ListenBrainz tokens are UUIDs; Last.fm keys, tokens and signatures are 32 hex digits.
    [GeneratedRegex(@"\b(?:[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})\b", RegexOptions.IgnoreCase)]
    private static partial Regex OpaqueKey();

    [GeneratedRegex(@"\s*[\r\n]+\s*")]
    private static partial Regex LineBreaks();
}

/// <summary>Append-only text log that keeps the current file and one older one.</summary>
public sealed class RollingLogFile
{
    public const long DefaultMaxBytes = 1024 * 1024;

    // Playback is polled every second and sign-in every three, so one lasting failure would
    // otherwise push everything else out of the log.
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromMinutes(1);

    private readonly string _filePath;
    private readonly long _maxBytes;
    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private string? _lastEntry;
    private DateTimeOffset _lastWritten;

    public RollingLogFile(string filePath, long maxBytes = DefaultMaxBytes, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _maxBytes = maxBytes;
        _time = time ?? TimeProvider.System;
    }

    public string PreviousFilePath => _filePath + ".1";

    /// <summary>Appends one entry. Never throws: a full disk must not stop scrobbling.</summary>
    public void Write(string entry)
    {
        lock (_sync)
        {
            var now = _time.GetLocalNow();
            if (entry == _lastEntry && now - _lastWritten < RepeatInterval)
            {
                return;
            }

            try
            {
                var directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var line = $"{now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)} {entry}{Environment.NewLine}";
                var file = new FileInfo(_filePath);
                if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(line) > _maxBytes)
                {
                    File.Move(_filePath, PreviousFilePath, overwrite: true);
                }

                File.AppendAllText(_filePath, line);
                _lastEntry = entry;
                _lastWritten = now;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Debug.WriteLine($"[Scrova] log write failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
