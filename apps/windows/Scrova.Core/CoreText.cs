using System.Globalization;

namespace Scrova.Core;

/// <summary>User-visible text produced by Scrova.Core.</summary>
/// <remarks>
/// This library also runs where there are no Windows resources (tests on macOS), so it carries
/// its English text and the app swaps in the OS language once at startup. The same keys are in
/// <c>Scrova/Strings/*/Resources.resw</c>; a test keeps the two in step.
/// </remarks>
public static class CoreText
{
    internal const string MissingCredentials = "CoreMissingCredentials";
    internal const string NoApprovalPage = "CoreNoApprovalPage";
    internal const string BrowserUnavailable = "CoreBrowserUnavailable";
    internal const string ApprovalExpired = "CoreApprovalExpired";
    internal const string SessionInvalid = "CoreSessionInvalid";
    internal const string LastfmUnreachable = "CoreLastfmUnreachable";
    internal const string ServerUnreachable = "CoreServerUnreachable";
    internal const string ApiKeySuspended = "CoreApiKeySuspended";
    internal const string LastfmError = "CoreLastfmError";
    internal const string NotConnected = "CoreNotConnected";
    internal const string ListenBrainzTokenRejected = "CoreListenBrainzTokenRejected";
    internal const string ListenBrainzError = "CoreListenBrainzError";
    internal const string SettingsNotSaved = "CoreSettingsNotSaved";
    internal const string CredentialsNotRemoved = "CoreCredentialsNotRemoved";
    internal const string StorageFailed = "CoreStorageFailed";
    internal const string UnexpectedError = "CoreUnexpectedError";
    internal const string Scrobbled = "CoreScrobbled";
    internal const string ScrobblesIn = "CoreScrobblesIn";
    internal const string TooShort = "CoreTooShort";
    internal const string MissingDetails = "CoreMissingDetails";
    internal const string TimeJustNow = "CoreTimeJustNow";
    internal const string TimeMinutesAgo = "CoreTimeMinutesAgo";
    internal const string TimeHoursAgo = "CoreTimeHoursAgo";
    internal const string QueueEmpty = "CoreQueueEmpty";
    internal const string QueueWaiting = "CoreQueueWaiting";
    internal const string QueueNotSent = "CoreQueueNotSent";
    internal const string FailedOne = "CoreFailedOne";
    internal const string FailedMany = "CoreFailedMany";
    internal const string ApprovalTitle = "CoreApprovalTitle";
    internal const string ApprovalDetail = "CoreApprovalDetail";

    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>
    {
        [MissingCredentials] = "This build has no Last.fm API key, so it cannot sign in.",
        [NoApprovalPage] = "Last.fm did not return an approval page.",
        [BrowserUnavailable] = "Could not open a browser. Open the approval page again once a browser is available.",
        [ApprovalExpired] = "The Last.fm sign-in timed out. Try again.",
        [SessionInvalid] = "Last.fm signed Scrova out. Sign in again; queued scrobbles are kept.",
        [LastfmUnreachable] = "Last.fm is unreachable. Scrobbles stay queued.",
        [ServerUnreachable] = "The server is unreachable. Scrobbles stay queued.",
        [ApiKeySuspended] = "Last.fm has suspended this build's API key.",
        [LastfmError] = "Last.fm error {0}: {1}",
        [NotConnected] = "Connect Last.fm or ListenBrainz to send scrobbles.",
        [ListenBrainzTokenRejected] = "ListenBrainz rejected your token. Paste a new one in Settings.",
        [ListenBrainzError] = "ListenBrainz error {0}: {1}",
        [SettingsNotSaved] = "The change could not be saved on this device.",
        [CredentialsNotRemoved] = "The saved sign-in could not be removed. Scrova may connect again the next time it starts.",
        [StorageFailed] = "Scrova could not read or save its data on this device.",
        [UnexpectedError] = "Something went wrong. The details are in Scrova's log.",
        [Scrobbled] = "Scrobbled",
        [ScrobblesIn] = "Scrobbles in {0}",
        [TooShort] = "Too short to scrobble",
        [MissingDetails] = "Can't scrobble without a title and artist",
        [TimeJustNow] = "Just now",
        [TimeMinutesAgo] = "{0}m ago",
        [TimeHoursAgo] = "{0}h ago",
        [QueueEmpty] = "Nothing waiting to send",
        [QueueWaiting] = "{0} waiting to send",
        [QueueNotSent] = "{0} not sent",
        [FailedOne] = "1 scrobble was not sent",
        [FailedMany] = "{0} scrobbles were not sent",
        [ApprovalTitle] = "Approve Scrova on Last.fm",
        [ApprovalDetail] = "Scrova signs in once you allow access in the browser.",
    };

    private static IReadOnlyDictionary<string, string> _current = English;

    /// <summary>
    /// Looks every string up once, on the calling thread, so background threads never touch the
    /// resource system. A null result keeps the English text.
    /// </summary>
    public static void Localize(Func<string, string?> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        Volatile.Write(
            ref _current,
            English.ToDictionary(entry => entry.Key, entry => lookup(entry.Key) ?? entry.Value));
    }

    internal static string Get(string key) => Volatile.Read(ref _current)[key];

    internal static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
