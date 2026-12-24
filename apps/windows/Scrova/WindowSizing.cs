using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Scrova;

/// <summary>Sizes windows in effective pixels so they look the same at every display scale.</summary>
/// <remarks>
/// <see cref="AppWindow.Resize"/> takes physical pixels. Passing design sizes straight through
/// makes windows shrink as the scale grows (400×720 is only 267×480 effective pixels at 150%).
/// </remarks>
internal static class WindowSizing
{
    private const double BaseDpi = 96.0;

    /// <summary>Resizes <paramref name="window"/> to the given effective size, kept inside the work area.</summary>
    public static void Resize(Window window, int width, int height)
    {
        var appWindow = window.AppWindow;
        var dpi = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(appWindow.Id));
        // GetDpiForWindow returns 0 for an invalid handle; fall back to 100%.
        var scale = dpi == 0 ? 1.0 : dpi / BaseDpi;

        var physicalWidth = (int)Math.Round(width * scale);
        var physicalHeight = (int)Math.Round(height * scale);

        var position = appWindow.Position;
        if (DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary)?.WorkArea is { } area)
        {
            // A tall window at a high scale can exceed a small screen; keep the caption buttons reachable.
            physicalWidth = Math.Min(physicalWidth, area.Width);
            physicalHeight = Math.Min(physicalHeight, area.Height);

            // Windows cascades new windows down the screen without regard to this height.
            position.X = Math.Clamp(position.X, area.X, area.X + area.Width - physicalWidth);
            position.Y = Math.Clamp(position.Y, area.Y, area.Y + area.Height - physicalHeight);
        }

        appWindow.MoveAndResize(new RectInt32(position.X, position.Y, physicalWidth, physicalHeight));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}
