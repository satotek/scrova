using uniffi.scrova_ffi;

namespace Scrova.Core;

public static class ErrorText
{
    /// <summary>What to tell the user. Technical details belong in the log, not on the page.</summary>
    public static string Describe(Exception error) =>
        error switch
        {
            ScrovaException.Network => CoreText.Get(CoreText.ServerUnreachable),
            ScrovaException.ApiKeySuspended => CoreText.Get(CoreText.ApiKeySuspended),
            ScrovaException.NotSignedIn => CoreText.Get(CoreText.NotConnected),
            ScrovaException.SessionInvalid => CoreText.Get(CoreText.SessionInvalid),
            ScrovaException.ListenBrainzTokenInvalid => CoreText.Get(CoreText.ListenBrainzTokenRejected),
            ScrovaException.ListenBrainz listenBrainz =>
                CoreText.Format(CoreText.ListenBrainzError, listenBrainz.status, listenBrainz.detail),
            ScrovaException.Lastfm lastfm =>
                CoreText.Format(CoreText.LastfmError, lastfm.code, lastfm.detail),
            LastfmApprovalExpiredException expired => expired.Message,
            ScrovaException.Storage or IOException or UnauthorizedAccessException => CoreText.Get(CoreText.StorageFailed),
            _ => CoreText.Get(CoreText.UnexpectedError),
        };
}
