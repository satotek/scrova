using Xunit;

namespace Scrova.Core.Tests;

public sealed class CacheFolderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"scrova-cache-test-{Guid.NewGuid():N}");

    public CacheFolderTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void KeepsTheNewestFilesAndIgnoresOthers()
    {
        AddFile("old.jpg", minutesAgo: 3);
        AddFile("newest.jpg", minutesAgo: 1);
        AddFile("middle.jpg", minutesAgo: 2);
        AddFile("unrelated.txt", minutesAgo: 9);

        CacheFolder.Trim(_directory, "*.jpg", maxFiles: 2);

        Assert.Equal(
            ["middle.jpg", "newest.jpg", "unrelated.txt"],
            Directory.GetFiles(_directory).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void KeepsEverythingWithinTheLimit()
    {
        AddFile("a.jpg", minutesAgo: 1);

        CacheFolder.Trim(_directory, "*.jpg", maxFiles: 1);

        Assert.Single(Directory.GetFiles(_directory));
    }

    private void AddFile(string name, int minutesAgo)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, "");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesAgo));
    }
}
