using Xunit;

namespace Scrova.Core.Tests;

public sealed class CacheFolderTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void KeepsTheNewestFilesAndIgnoresOthers()
    {
        AddFile("old.jpg", minutesAgo: 3);
        AddFile("newest.jpg", minutesAgo: 1);
        AddFile("middle.jpg", minutesAgo: 2);
        AddFile("unrelated.txt", minutesAgo: 9);

        CacheFolder.Trim(_directory.Path, "*.jpg", maxFiles: 2);

        Assert.Equal(
            ["middle.jpg", "newest.jpg", "unrelated.txt"],
            Directory.GetFiles(_directory.Path).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void KeepsEverythingWithinTheLimit()
    {
        AddFile("a.jpg", minutesAgo: 1);

        CacheFolder.Trim(_directory.Path, "*.jpg", maxFiles: 1);

        Assert.Single(Directory.GetFiles(_directory.Path));
    }

    private void AddFile(string name, int minutesAgo)
    {
        var path = _directory.File(name);
        File.WriteAllText(path, "");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesAgo));
    }
}
