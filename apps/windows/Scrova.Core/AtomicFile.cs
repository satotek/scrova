namespace Scrova.Core;

/// <summary>Writes files that are either complete or not there.</summary>
public static class AtomicFile
{
    /// <summary>
    /// Replaces <paramref name="path"/>, creating its directory if needed. The rename means that
    /// neither a crash halfway nor someone reading at the same time sees part of the content.
    /// </summary>
    /// <remarks>Calls for the same path must not overlap: they share one temporary file.</remarks>
    public static void Write(string path, ReadOnlySpan<byte> content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = path + ".tmp";
        File.WriteAllBytes(temporaryPath, content);
        File.Move(temporaryPath, path, overwrite: true);
    }
}
