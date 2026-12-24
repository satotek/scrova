using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Scrova;

/// <summary>Loads the app icon that ships next to the executable.</summary>
internal static class AppIcon
{
    private const int SmallIconWidth = 49; // SM_CXSMICON

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "Assets", "Scrova.ico");

    /// <summary>Uses the icon for the title bar, the taskbar and Alt+Tab.</summary>
    public static void Apply(Window window) => window.AppWindow.SetIcon(FilePath);

    /// <summary>
    /// The frame that matches the notification area at the current scale. Letting Windows
    /// shrink a larger frame to 16 px blurs the note.
    /// </summary>
    public static System.Drawing.Icon LoadForTray()
    {
        var size = GetSystemMetrics(SmallIconWidth);
        return new System.Drawing.Icon(FilePath, size, size);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
