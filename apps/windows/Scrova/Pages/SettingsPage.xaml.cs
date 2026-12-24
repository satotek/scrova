using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Scrova.Core;
using uniffi.scrova_core;

namespace Scrova.Pages;

/// <summary>Settings for Last.fm sign-in, send queue controls, scrobble timing, and startup registration.</summary>
public sealed partial class SettingsPage : Page
{
    // Mirrors the Apple settings choices (ScrobbleTimingSection).
    private static readonly byte[] ScrobblePercentChoices = [50, 60, 70, 80, 90];

    private AppServices? _services;
    private bool _updatingStartupToggle;
    private bool _isConnectingListenBrainz;
    // Starts true so events fired while InitializeComponent populates the controls
    // cannot overwrite the saved rules before Render loads them.
    private bool _updatingScrobbleTiming = true;

    public SettingsPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
    }

    private ScrovaService? Scrobbler => _services?.Scrobbler;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _services = ((PageContext)e.Parameter).Services;
        _services.ScrobblerChanged += Render;
        RefreshStartupToggle();
        Render();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_services is not null)
        {
            _services.ScrobblerChanged -= Render;
        }
    }

    private void Render()
    {
        RefreshScrobbleTiming();
        RefreshListenBrainz();

        if (Scrobbler is null)
        {
            SignedOutPanel.Visibility = Visibility.Visible;
            AwaitingApprovalPanel.Visibility = Visibility.Collapsed;
            SignedInPanel.Visibility = Visibility.Collapsed;
            SignInButton.IsEnabled = false;
            SendNowButton.IsEnabled = false;
            RetryFailedButton.Visibility = Visibility.Collapsed;
            ShowAccountNotice(_services?.SetupFailure, InfoBarSeverity.Error);
            return;
        }

        switch (Scrobbler.Account)
        {
            case AccountState.SignedOut:
                SignedOutPanel.Visibility = Visibility.Visible;
                AwaitingApprovalPanel.Visibility = Visibility.Collapsed;
                SignedInPanel.Visibility = Visibility.Collapsed;
                SignInButton.IsEnabled = Scrobbler.HasCredentials;
                break;

            case AccountState.AwaitingApproval:
                SignedOutPanel.Visibility = Visibility.Collapsed;
                AwaitingApprovalPanel.Visibility = Visibility.Visible;
                SignedInPanel.Visibility = Visibility.Collapsed;
                break;

            case AccountState.SignedIn signedIn:
                SignedOutPanel.Visibility = Visibility.Collapsed;
                AwaitingApprovalPanel.Visibility = Visibility.Collapsed;
                SignedInPanel.Visibility = Visibility.Visible;
                UsernameText.Text = signedIn.Username;
                ProfileLink.NavigateUri = new Uri($"https://www.last.fm/user/{Uri.EscapeDataString(signedIn.Username)}");
                break;
        }

        PendingCountText.Text = $"Waiting to send: {Scrobbler.PendingCount}";
        if (Scrobbler.FailedCount > 0)
        {
            FailedCountText.Text = $"Failed to send: {Scrobbler.FailedCount}";
            FailedCountText.Visibility = Visibility.Visible;
            RetryFailedButton.Visibility = Visibility.Visible;
            RetryFailedButton.IsEnabled = !Scrobbler.IsSending;
        }
        else
        {
            FailedCountText.Visibility = Visibility.Collapsed;
            RetryFailedButton.Visibility = Visibility.Collapsed;
        }

        SendNowButton.IsEnabled = Scrobbler.CanSendScrobbles
            && !Scrobbler.IsSending
            && Scrobbler.PendingCount > 0;

        if (Scrobbler.AccountNotice is not null)
        {
            ShowAccountNotice(Scrobbler.AccountNotice, InfoBarSeverity.Warning);
        }
        else if (Scrobbler.Account is AccountState.SignedOut && !Scrobbler.HasCredentials)
        {
            ShowAccountNotice(LastfmCredentials.MissingCredentialsNotice, InfoBarSeverity.Informational);
        }
        else
        {
            ShowAccountNotice(null, InfoBarSeverity.Informational);
        }
    }

    private void ShowAccountNotice(string? message, InfoBarSeverity severity)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            AccountNoticeBar.IsOpen = false;
            AccountNoticeBar.Message = "";
            return;
        }

        AccountNoticeBar.Severity = severity;
        AccountNoticeBar.Message = message;
        AccountNoticeBar.IsOpen = true;
    }

    private void RefreshListenBrainz()
    {
        if (Scrobbler?.ListenBrainzUsername is { } username)
        {
            ListenBrainzDisconnectedPanel.Visibility = Visibility.Collapsed;
            ListenBrainzConnectedPanel.Visibility = Visibility.Visible;
            ListenBrainzUsernameText.Text = $"Connected as {username}";
        }
        else
        {
            ListenBrainzDisconnectedPanel.Visibility = Visibility.Visible;
            ListenBrainzConnectedPanel.Visibility = Visibility.Collapsed;
        }

        ApplyListenBrainzBusyState();
    }

    private void ApplyListenBrainzBusyState()
    {
        var connecting = _isConnectingListenBrainz;
        ListenBrainzConnectProgress.IsActive = connecting;
        ListenBrainzConnectProgress.Visibility = connecting ? Visibility.Visible : Visibility.Collapsed;

        var editable = Scrobbler is not null && !connecting;
        ListenBrainzTokenBox.IsEnabled = editable;
        ListenBrainzConnectButton.IsEnabled = editable;
        ListenBrainzDisconnectButton.IsEnabled = editable;
    }

    private void ShowListenBrainzError(string? message)
    {
        ListenBrainzErrorText.Text = message ?? "";
        ListenBrainzErrorText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void RefreshStartupToggle()
    {
        _updatingStartupToggle = true;
        try
        {
            StartupToggle.IsOn = StartupRegistration.IsEnabled();
        }
        finally
        {
            _updatingStartupToggle = false;
        }
    }

    private void RefreshScrobbleTiming()
    {
        if (Scrobbler is null)
        {
            ScrobblePercentCombo.IsEnabled = false;
            ScrobbleCapToggle.IsEnabled = false;
            return;
        }

        ScrobblePercentCombo.IsEnabled = true;
        ScrobbleCapToggle.IsEnabled = true;

        var rules = Scrobbler.ScrobbleRules;
        var index = Array.IndexOf(ScrobblePercentChoices, rules.Percent);
        _updatingScrobbleTiming = true;
        try
        {
            if (index >= 0)
            {
                ScrobblePercentCombo.SelectedIndex = index;
            }
            ScrobbleCapToggle.IsOn = rules.CapAtFourMinutes;
        }
        finally
        {
            _updatingScrobbleTiming = false;
        }
    }

    private void ApplyScrobbleTiming()
    {
        if (_updatingScrobbleTiming || Scrobbler is null)
        {
            return;
        }

        var index = ScrobblePercentCombo.SelectedIndex;
        if (index < 0 || index >= ScrobblePercentChoices.Length)
        {
            return;
        }

        var rules = new ScrobbleRules(ScrobblePercentChoices[index], ScrobbleCapToggle.IsOn);
        if (rules == Scrobbler.ScrobbleRules)
        {
            return;
        }

        Scrobbler.ScrobbleRules = rules;
    }

    // ---- Handlers ----

    private void OnSignInClick(object sender, RoutedEventArgs e)
    {
        if (Scrobbler is not null)
        {
            _ = Scrobbler.StartSignInAsync();
        }
    }

    private void OnReopenApprovalClick(object sender, RoutedEventArgs e) =>
        Scrobbler?.ReopenApprovalPage();

    private void OnCancelSignInClick(object sender, RoutedEventArgs e) =>
        Scrobbler?.CancelSignIn();

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        if (Scrobbler is null)
        {
            return;
        }

        if (Content?.XamlRoot is not { } xamlRoot)
        {
            Scrobbler.SignOut();
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Sign out of Last.fm?",
            Content = "Scrobbles that are waiting to send stay on this device.",
            PrimaryButtonText = "Sign out",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            Scrobbler.SignOut();
        }
    }

    private async void OnListenBrainzConnectClick(object sender, RoutedEventArgs e)
    {
        if (Scrobbler is null || _isConnectingListenBrainz)
        {
            return;
        }

        _isConnectingListenBrainz = true;
        ShowListenBrainzError(null);
        ApplyListenBrainzBusyState();

        var result = ListenBrainzConnectResult.NetworkError;
        try
        {
            result = await Scrobbler.ConnectListenBrainzAsync(ListenBrainzTokenBox.Password ?? "");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("listenbrainz.connect", ex);
        }
        finally
        {
            _isConnectingListenBrainz = false;
            ApplyListenBrainzBusyState();
        }

        switch (result)
        {
            case ListenBrainzConnectResult.Connected:
                ListenBrainzTokenBox.Password = "";
                ShowListenBrainzError(null);
                break;

            case ListenBrainzConnectResult.InvalidToken:
                ShowListenBrainzError("That token was not accepted.");
                break;

            default:
                ShowListenBrainzError("Could not reach ListenBrainz.");
                break;
        }
    }

    private void OnListenBrainzDisconnectClick(object sender, RoutedEventArgs e)
    {
        Scrobbler?.DisconnectListenBrainz();
    }

    private void OnSendNowClick(object sender, RoutedEventArgs e)
    {
        if (Scrobbler is not null)
        {
            _ = Scrobbler.FlushAsync();
        }
    }

    private void OnRetryFailedClick(object sender, RoutedEventArgs e)
    {
        if (Scrobbler is not null)
        {
            _ = Scrobbler.RetryFailedAsync();
        }
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_updatingStartupToggle)
        {
            return;
        }

        try
        {
            StartupRegistration.SetEnabled(StartupToggle.IsOn);
            StartupNoticeText.Visibility = Visibility.Collapsed;
            StartupNoticeText.Text = "";
        }
        catch (Exception ex)
        {
            AppLog.Error("startup.set", ex);
            StartupNoticeText.Text = $"Could not update startup setting: {ex.Message}";
            StartupNoticeText.Visibility = Visibility.Visible;
            RefreshStartupToggle();
        }
    }

    private void OnScrobblePercentChanged(object sender, SelectionChangedEventArgs e) =>
        ApplyScrobbleTiming();

    private void OnScrobbleCapToggled(object sender, RoutedEventArgs e) =>
        ApplyScrobbleTiming();
}
