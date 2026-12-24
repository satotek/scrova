namespace Scrova.Core;

/// <summary>
/// Resolves per-user storage paths under <c>%LOCALAPPDATA%\Scrova</c> on Windows
/// (or the platform equivalent of <see cref="Environment.SpecialFolder.LocalApplicationData"/>).
/// </summary>
public static class ScrovaPaths
{
    public static string DataDirectory
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var directory = Path.Combine(root, "Scrova");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    public static string DatabasePath => Path.Combine(DataDirectory, "scrova.sqlite");

    public static string SessionFilePath => Path.Combine(DataDirectory, "lastfm-session.bin");

    public static string ListenBrainzSessionFilePath => Path.Combine(DataDirectory, "listenbrainz-session.bin");

    public static string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");

    public static string ArtworkDirectory => Path.Combine(DataDirectory, "Artwork");

    public static string LogFilePath => Path.Combine(DataDirectory, "logs", "scrova.log");
}
