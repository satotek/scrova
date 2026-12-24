using Scrova.Core;
using Xunit;

namespace Scrova.Core.Tests;

public class PlayerMetadataTests
{
    private const string AppleMusic = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";

    [Fact]
    public void AppleMusicArtistIsSplitIntoArtistAndAlbum()
    {
        var result = PlayerMetadata.Normalize(AppleMusic, "緑黄色社会 — 花になって - Single", null);

        Assert.Equal(("緑黄色社会", "花になって - Single"), result);
    }

    [Fact]
    public void AppleMusicSplitsAtTheFirstSeparator()
    {
        var result = PlayerMetadata.Normalize(AppleMusic, "Artist — Album — Deluxe", "");

        Assert.Equal(("Artist", "Album — Deluxe"), result);
    }

    [Fact]
    public void AppleMusicAlbumSuffixIsStrippedWhenAlbumIsAlreadyKnown()
    {
        var result = PlayerMetadata.Normalize(AppleMusic, "B'z — Brotherhood", "Brotherhood");

        Assert.Equal(("B'z", "Brotherhood"), result);
    }

    [Theory]
    [InlineData("Artist")]
    [InlineData("Artist —")]
    [InlineData("— Album")]
    [InlineData("Artist-Album")]
    public void AppleMusicArtistWithoutAUsableSeparatorIsKept(string artist)
    {
        var result = PlayerMetadata.Normalize(AppleMusic, artist, null);

        Assert.Equal((artist, (string?)null), result);
    }

    [Theory]
    [InlineData("Spotify.exe")]
    [InlineData(null)]
    public void OtherPlayersAreLeftAlone(string? appId)
    {
        var result = PlayerMetadata.Normalize(appId, "Artist — Album", null);

        Assert.Equal(("Artist — Album", (string?)null), result);
    }
}
