using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Scrova;

internal static class XamlHelpers
{
    public static Visibility VisibleWhen(bool condition) =>
        condition ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Opens the bar with <paramref name="message"/>, or closes it when there is none.</summary>
    public static void Show(this InfoBar bar, string? message, InfoBarSeverity severity)
    {
        bar.Severity = severity;
        bar.Message = message ?? "";
        bar.IsOpen = !string.IsNullOrWhiteSpace(message);
    }
}
