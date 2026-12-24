using Scrova.Core;
using Xunit;

namespace Scrova.Core.Tests;

public class PlayerMetadataTests
{
    private const string AppleMusic = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";

    [Fact]
    public void AppleMusicJoinedArtistAndAlbumArtistAreSplit()
    {
        // Raw values Apple Music for Windows published for one track.
        const string joined = "イーグルス — Hotel California (40th Anniversary Expanded Edition)";

        var result = PlayerMetadata.Normalize(AppleMusic, joined, null, joined);

        Assert.Equal(
            ("イーグルス", "Hotel California (40th Anniversary Expanded Edition)", "イーグルス"),
            result);
    }

    [Fact]
    public void AppleMusicDistinctAlbumArtistLosesTheAlbumSuffix()
    {
        var result = PlayerMetadata.Normalize(
            AppleMusic, "Guest — Compilation", null, "Various Artists — Compilation");

        Assert.Equal(("Guest", "Compilation", "Various Artists"), result);
    }

    [Fact]
    public void AppleMusicSplitsAtTheFirstSeparator()
    {
        var result = PlayerMetadata.Normalize(AppleMusic, "Artist — Album — Deluxe", "", null);

        Assert.Equal(("Artist", "Album — Deluxe", (string?)null), result);
    }

    [Fact]
    public void AppleMusicAlbumSuffixIsStrippedWhenAlbumIsAlreadyKnown()
    {
        var result = PlayerMetadata.Normalize(AppleMusic, "B'z — Brotherhood", "Brotherhood", "B'z — Brotherhood");

        Assert.Equal(("B'z", "Brotherhood", "B'z"), result);
    }

    [Theory]
    [InlineData("Artist")]
    [InlineData("Artist —")]
    [InlineData("— Album")]
    [InlineData("Artist-Album")]
    public void AppleMusicArtistWithoutAUsableSeparatorIsKept(string artist)
    {
        var result = PlayerMetadata.Normalize(AppleMusic, artist, null, artist);

        Assert.Equal((artist, (string?)null, artist), result);
    }

    [Theory]
    [InlineData("Spotify.exe")]
    [InlineData(null)]
    public void OtherPlayersAreLeftAlone(string? appId)
    {
        var result = PlayerMetadata.Normalize(appId, "Artist — Album", null, "Artist — Album");

        Assert.Equal(("Artist — Album", (string?)null, "Artist — Album"), result);
    }
}
