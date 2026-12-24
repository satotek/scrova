using System.Diagnostics;
using uniffi.scrova_ffi;

namespace Scrova.Core;

public sealed class LastfmApprovalExpiredException()
    : Exception(CoreText.Get(CoreText.ApprovalExpired));

/// <summary>
/// Polls <c>auth.getSession</c> until the user approves the token in their browser.
/// </summary>
/// <remarks>
/// Mirrors <c>apps/apple/Shared/LastfmApproval.swift</c>: Last.fm's desktop auth flow
/// has no callback into the app, so the app polls every few seconds until approved or
/// the 60-minute token expires.
/// </remarks>
public static class LastfmApproval
{
    /// <summary><c>auth.getToken</c> documents a 60-minute token lifetime.</summary>
    public static readonly TimeSpan DefaultTokenLifetime = TimeSpan.FromMinutes(60);

    /// <summary>Fast enough to feel immediate after approval, well below rate limits.</summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(3);

    /// <summary>What to ask of the user while the approval page is open.</summary>
    public static string PromptTitle => CoreText.Get(CoreText.ApprovalTitle);

    public static string PromptDetail => CoreText.Get(CoreText.ApprovalDetail);

    public static async Task<LastfmAccount> WaitForSessionAsync(
        IScrova scrova,
        string token,
        TimeSpan? pollInterval = null,
        TimeSpan? tokenLifetime = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scrova);

        var interval = pollInterval ?? DefaultPollInterval;
        var lifetime = tokenLifetime ?? DefaultTokenLifetime;
        var started = Stopwatch.GetTimestamp();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                return await scrova.CompleteAuthorization(token).ConfigureAwait(false);
            }
            catch (ScrovaException.AuthorizationPending)
            {
                // User has not clicked "Yes, allow access" yet.
            }
            catch (ScrovaException.Network ex)
            {
                AppLog.Error("lastfm.poll-approval", ex);
                // A transient drop during a long wait should not force re-approval;
                // the token remains valid until its lifetime expires.
            }

            var elapsed = Stopwatch.GetElapsedTime(started);
            if (elapsed + interval >= lifetime)
            {
                throw new LastfmApprovalExpiredException();
            }

            await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
        }
    }
}
