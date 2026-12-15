using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Scrova;

/// <summary>Sizes windows in effective pixels so they look the same at every display scale.</summary>
/// <remarks>
/// <see cref="AppWindow.Resize"/> takes physical pixels. Passing design sizes straight through
/// makes windows shrink as the scale grows (480×560 is only 320×373 effective pixels at 150%),
/// which pushed the Settings content past the bottom edge.
/// </remarks>
internal static class WindowSizing
{
    private const double BaseDpi = 96.0;

    /// <summary>Resizes <paramref name="window"/> to the given effective size, clamped to the work area.</summary>
    public static void Resize(Window window, int width, int height)
    {
        var appWindow = window.AppWindow;
        var dpi = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(appWindow.Id));
        // GetDpiForWindow returns 0 for an invalid handle; fall back to 100%.
        var scale = dpi == 0 ? 1.0 : dpi / BaseDpi;

        var physicalWidth = (int)Math.Round(width * scale);
        var physicalHeight = (int)Math.Round(height * scale);

        // A tall window at a high scale can exceed a small screen; keep the caption buttons reachable.
        var workArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary)?.WorkArea;
        if (workArea is { } area)
        {
            physicalWidth = Math.Min(physicalWidth, area.Width);
            physicalHeight = Math.Min(physicalHeight, area.Height);
        }

        appWindow.Resize(new SizeInt32(physicalWidth, physicalHeight));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}
