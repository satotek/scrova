using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Scrova.Core.Tests;

/// <summary>
/// The resource files are only compiled by the WinUI project. Reading them here catches a
/// missing or mismatched translation on every platform the tests run on.
/// </summary>
public sealed partial class LocalizationTests
{
    [Fact]
    public void LanguagesHaveTheSameKeysAndPlaceholders()
    {
        var english = Load("en-US");
        var japanese = Load("ja-JP");

        Assert.Equal(english.Keys.Order(), japanese.Keys.Order());
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(japanese[key]), key);
            Assert.True(Placeholders(text).SequenceEqual(Placeholders(japanese[key])), key);
        }
    }

    [Fact]
    public void CoreEnglishMatchesTheEnglishResources()
    {
        var resources = Load("en-US")
            .Where(entry => entry.Key.StartsWith("Core", StringComparison.Ordinal))
            .OrderBy(entry => entry.Key);

        Assert.Equal(CoreText.English.OrderBy(entry => entry.Key), resources);
    }

    private static IEnumerable<string> Placeholders(string text) =>
        Placeholder().Matches(text).Select(match => match.Value).Order();

    private static Dictionary<string, string> Load(string language, [CallerFilePath] string thisFile = "")
    {
        var path = Path.Combine(
            Path.GetDirectoryName(thisFile)!, "..", "Scrova", "Strings", language, "Resources.resw");
        return XDocument.Load(path).Root!
            .Elements("data")
            .ToDictionary(data => data.Attribute("name")!.Value, data => data.Element("value")!.Value);
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();
}
