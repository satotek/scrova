namespace Scrova.Core;

public enum NoticeSeverity
{
    Informational,
    Warning,
    Error,
}

/// <summary>Everything that decides which notice a page shows.</summary>
/// <param name="SetupFailure">Why the core could not start; the rest is meaningless then.</param>
public sealed record NoticeState(
    string? SetupFailure,
    AccountNotice? AccountNotice,
    string? LastError,
    AccountState Account,
    bool CanSendScrobbles,
    bool HasCredentials)
{
    /// <param name="service">Null when the core could not start.</param>
    public static NoticeState From(ScrovaService? service, string? setupFailure) =>
        new(
            setupFailure,
            service?.AccountNotice,
            service?.LastError,
            service?.Account ?? new AccountState.SignedOut(),
            service?.CanSendScrobbles ?? false,
            service?.HasCredentials ?? false);
}

/// <summary>The one notice at the top of a page: the most urgent of those that apply.</summary>
/// <param name="OffersSettings">Whether Settings is where the user can do something about it.</param>
public sealed record PageNotice(
    string Text,
    NoticeSeverity Severity,
    string? Title = null,
    bool OffersSettings = false)
{
    public static PageNotice? ForNowPlaying(NoticeState state) =>
        Failure(state) ?? state switch
        {
            { LastError: { } error } => new PageNotice(error, NoticeSeverity.Warning),
            { Account: AccountState.AwaitingApproval } => new PageNotice(
                LastfmApproval.PromptDetail,
                NoticeSeverity.Informational,
                LastfmApproval.PromptTitle,
                OffersSettings: true),
            { CanSendScrobbles: false } => new PageNotice(
                CoreText.Get(CoreText.NotConnected),
                NoticeSeverity.Informational,
                OffersSettings: true),
            _ => null,
        };

    /// <summary>Leaves out what the account cards below the notice already show.</summary>
    public static PageNotice? ForSettings(NoticeState state) =>
        Failure(state) ?? state switch
        {
            { HasCredentials: false, Account: AccountState.SignedOut } =>
                new PageNotice(LastfmCredentials.MissingCredentialsNotice, NoticeSeverity.Informational),
            _ => null,
        };

    private static PageNotice? Failure(NoticeState state) =>
        state switch
        {
            { SetupFailure: { } failure } => new PageNotice(failure, NoticeSeverity.Error),
            { AccountNotice: { } notice } => new PageNotice(notice.Text, NoticeSeverity.Warning, OffersSettings: true),
            _ => null,
        };
}
