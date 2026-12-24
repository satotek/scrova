using uniffi.scrova_core;
using Xunit;

namespace Scrova.Core.Tests;

public sealed class ArtworkKeyTests
{
    // Expected names are SHA-256 digests computed outside .NET, so a change to the key text
    // or the hash is caught instead of silently orphaning every cached cover.
    [Theory]
    [InlineData("So What", "Miles Davis", "Kind of Blue", null, "76044faaacfcab858b149851e97ba2a2.jpg")]
    [InlineData("So What", "Miles Davis", "Kind of Blue", "Various Artists", "8177b35a71c34b448dfde6b33f55d6b2.jpg")]
    [InlineData("So What", "Miles Davis", null, null, "ed1cd8a575a584b753e746e29641c98e.jpg")]
    [InlineData("Automatic", "宇多田ヒカル", "First Love", null, "fb4dfadbbc19eff49cdfaacf3e661c04.jpg")]
    public void NamesTheFileAfterTheAlbumOrTrack(
        string title, string artist, string? album, string? albumArtist, string expected)
    {
        Assert.Equal(expected, ArtworkKey.FileName(NewTrack(title, artist, album, albumArtist)));
    }

    [Fact]
    public void TracksOfOneAlbumShareACover()
    {
        Assert.Equal(
            ArtworkKey.FileName(NewTrack("So What", "Miles Davis", "Kind of Blue")),
            ArtworkKey.FileName(NewTrack("Blue in Green", "MILES DAVIS", "kind of blue")));
    }

    [Fact]
    public void AlbumArtistDoesNotAffectTracksWithoutAnAlbum()
    {
        Assert.Equal(
            ArtworkKey.FileName(NewTrack("So What", "Miles Davis")),
            ArtworkKey.FileName(NewTrack("So What", "Miles Davis", albumArtist: "Someone")));
    }

    private static Track NewTrack(string title, string artist, string? album = null, string? albumArtist = null) =>
        new(title, artist, album, albumArtist, TimeSpan.FromSeconds(200), null);
}
