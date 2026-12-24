using uniffi.scrova_ffi;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class AppLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"scrova-log-test-{Guid.NewGuid():N}");

    private string LogPath => Path.Combine(_directory, "logs", "scrova.log");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void DescribesTypeMessageAndInnerExceptions()
    {
        var error = new ScrovaExceptionWrapper(
            "outer",
            new ScrovaException.Network("error sending request for url (https://api.listenbrainz.org/1/validate-token)"));

        var entry = LogRedaction.Describe("listenbrainz.validate", error);

        Assert.StartsWith("listenbrainz.validate: ", entry);
        Assert.Contains("ScrovaExceptionWrapper: outer <- ", entry);
        Assert.Contains("Network", entry);
        Assert.Contains("https://api.listenbrainz.org/1/validate-token", entry);
    }

    [Theory]
    [InlineData("request for url (https://ws.audioscrobbler.com/2.0/?method=auth.getSession&token=SECRET&api_key=SECRET&api_sig=SECRET) failed")]
    [InlineData("Authorization: Token SECRET")]
    [InlineData("{\"authorization\":\"Bearer SECRET\"}")]
    [InlineData("{\"token\": \"SECRET\", \"sk\":\"SECRET\"}")]
    [InlineData("session_key=SECRET&sessionKey=SECRET")]
    [InlineData("rejected 01234567-89ab-cdef-0123-456789abcdef")]
    [InlineData("rejected 0123456789abcdef0123456789ABCDEF")]
    [InlineData("api_sig: SECRET, shared_secret: SECRET")]
    public void RedactsCredentials(string message)
    {
        var redacted = LogRedaction.Redact(message);

        Assert.DoesNotContain("SECRET", redacted);
        Assert.DoesNotContain("cdef", redacted);
        Assert.Contains("[redacted]", redacted);
    }

    [Fact]
    public void KeepsEachEntryOnOneLine()
    {
        Assert.Equal("HTTP 502: Bad Gateway", LogRedaction.Redact("HTTP 502:\r\n  Bad Gateway"));
    }

    [Fact]
    public void RollsOverAndKeepsOneOldFile()
    {
        var log = new RollingLogFile(LogPath, maxBytes: 200);

        for (var index = 0; index < 20; index++)
        {
            log.Write($"entry {index:00} {new string('x', 40)}");
        }

        Assert.True(new FileInfo(LogPath).Length <= 200);
        Assert.True(new FileInfo(log.PreviousFilePath).Length <= 200);
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(LogPath)!).Length);
        Assert.Contains("entry 19", File.ReadAllText(LogPath));
    }

    [Fact]
    public void WritesARepeatedEntryAtMostOncePerMinute()
    {
        var time = new ManualTime();
        var log = new RollingLogFile(LogPath, time: time);

        log.Write("same");
        log.Write("same");
        Assert.Single(File.ReadAllLines(LogPath));

        time.Now += TimeSpan.FromMinutes(1);
        log.Write("same");
        log.Write("other");
        Assert.Equal(3, File.ReadAllLines(LogPath).Length);
    }

    private sealed class ScrovaExceptionWrapper(string message, Exception inner) : Exception(message, inner);

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
