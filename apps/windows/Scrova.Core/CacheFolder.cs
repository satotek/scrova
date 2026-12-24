namespace Scrova.Core;

/// <summary>Bounds a folder whose files can all be recreated or done without.</summary>
public static class CacheFolder
{
    /// <summary>
    /// Deletes the files that were written longest ago until at most <paramref name="maxFiles"/>
    /// match <paramref name="pattern"/>.
    /// </summary>
    public static void Trim(string directory, string pattern, int maxFiles)
    {
        var surplus = new DirectoryInfo(directory)
            .GetFiles(pattern)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .Skip(maxFiles);
        foreach (var file in surplus)
        {
            try
            {
                file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Probably being shown right now; the next trim gets another chance.
                AppLog.Error("cache.trim", ex);
            }
        }
    }
}
