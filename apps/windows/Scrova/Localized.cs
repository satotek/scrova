using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Windows.ApplicationModel.Resources;
using Scrova.Core;

namespace Scrova;

/// <summary>Text from <c>Strings/&lt;language&gt;/Resources.resw</c> for code; XAML uses <c>x:Uid</c>.</summary>
internal static class Localized
{
    private static readonly ResourceLoader Loader = new();

    public static string Get(string key) => Find(key) ?? key;

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>Gives Scrova.Core, which has no access to Windows resources, its text.</summary>
    public static void ApplyToCore() => CoreText.Localize(Find);

    private static string? Find(string key)
    {
        try
        {
            var value = Loader.GetString(key);
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch (COMException)
        {
            return null;
        }
    }
}
