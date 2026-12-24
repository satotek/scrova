namespace Scrova.Core;

/// <summary>Last.fm sign-in state presented to the Windows UI.</summary>
public abstract record AccountState
{
    public sealed record SignedOut : AccountState;

    /// <summary>
    /// Browser is showing Last.fm's approval page while Scrova polls for session approval.
    /// </summary>
    public sealed record AwaitingApproval(Uri ApprovalUrl) : AccountState;

    public sealed record SignedIn(string Username) : AccountState;
}
