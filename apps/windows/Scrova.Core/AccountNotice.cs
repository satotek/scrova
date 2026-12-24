namespace Scrova.Core;

/// <summary>
/// What a notice is about, which decides what makes it go away. The most important kind is
/// first: only one notice is shown at a time.
/// </summary>
public enum AccountNoticeKind
{
    /// <summary>Goes away when the user signs in, cancels or signs out.</summary>
    Lastfm,

    /// <summary>Goes away when the user connects or disconnects ListenBrainz.</summary>
    ListenBrainz,

    /// <summary>Goes away with the next successful send.</summary>
    Sending,

    /// <summary>Goes away with the next change that is saved.</summary>
    Settings,
}

/// <summary>Something that went wrong and stays on the page until it is resolved.</summary>
public sealed record AccountNotice(AccountNoticeKind Kind, string Text);

/// <summary>
/// The latest unresolved notice of each kind. Keeping them apart means that sending to
/// ListenBrainz never hides that Last.fm needs a new sign-in. Safe to use from any thread.
/// </summary>
internal sealed class AccountNotices
{
    private readonly object _sync = new();
    private readonly SortedDictionary<AccountNoticeKind, string> _texts = [];

    public AccountNotice? Current
    {
        get
        {
            lock (_sync)
            {
                foreach (var (kind, text) in _texts)
                {
                    return new AccountNotice(kind, text);
                }

                return null;
            }
        }
    }

    /// <summary>Replaces the notice of this kind; a null <paramref name="text"/> means it is resolved.</summary>
    public void Set(AccountNoticeKind kind, string? text)
    {
        lock (_sync)
        {
            if (text is null)
            {
                _texts.Remove(kind);
            }
            else
            {
                _texts[kind] = text;
            }
        }
    }

    public void Clear(AccountNoticeKind kind) => Set(kind, null);
}
