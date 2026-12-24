namespace Scrova.Core;

internal static class StoredAccount
{
    /// <summary>
    /// Deletes the credentials of an account that is being disconnected, which a locked file can
    /// prevent. Returns the notice to show: <paramref name="reason"/> when the user did not ask
    /// for this, else null unless the deletion failed.
    /// </summary>
    public static string? Remove(string operation, Action clear, string? reason)
    {
        try
        {
            clear();
            return reason;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error(operation, ex);
            return reason ?? CoreText.Get(CoreText.CredentialsNotRemoved);
        }
    }
}
