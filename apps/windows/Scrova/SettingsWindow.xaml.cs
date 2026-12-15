using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scrova.Core;
using uniffi.scrova_core;

namespace Scrova;

/// <summary>Settings window for Last.fm sign-in, send queue controls, scrobble timing, and startup registration.</summary>
public sealed partial class SettingsWindow : Window
{
    // Mirrors the Apple settings choices (ScrobbleTimingSection).
    private static readonly byte[] ScrobblePercentChoices = [50, 60, 70, 80, 90];

    private readonly ScrovaService? _service;
    private readonly string? _setupFailure;
    private bool _updatingStartupToggle;
    private bool _isConnectingListenBrainz;
    // Starts true so events fired while InitializeComponent populates the controls
    // cannot overwrite the saved rules before Render loads them.
    private bool _updatingScrobbleTiming = true;

    public SettingsWindow(ScrovaService? service, string? setupFailure)
    {
        _service = service;
        _setupFailure = setupFailure;

        InitializeComponent();
        WindowSizing.Resize(this, 480, 960);
        TitleBarTheming.Attach(this);

        if (_service is not null)
        {
            _service.StateChanged += OnServiceStateChanged;
        }

        Closed += (_, _) =>
        {
            if (_service is not null)
            {
                _service.StateChanged -= OnServiceStateChanged;
            }
        };

        RefreshStartupToggle();
        Render();
    }

    private void OnServiceStateChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(Render);

    private void Render()
    {
        RefreshScrobbleTiming();
        RefreshListenBrainz();

        if (_service is null)
        {
            SignedOutPanel.Visibility = Visibility.Visible;
            AwaitingApprovalPanel.Visibility = Visibility.Collapsed;
            SignedInPanel.Visibility = Visibility.Collapsed;
            SignInButton.IsEnabled = false;
            SendNowButton.IsEnabled = false;
            RetryFailedButton.Visibility = Visibility.Collapsed;
            ShowAccountNotice(_setupFailure, InfoBarSeverity.Error);
            return;
        }

        switch (_service.Account)
        {
            case AccountState.SignedOut:
                SignedOutPanel.Visibility = Visibility.Visible;
                AwaitingApprovalPanel.Visibility = Visibility.Collapsed;
                SignedInPanel.Visibility = Visibility.Collapsed;
                SignInButton.IsEnabled = _service.HasCredentials;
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

        PendingCountText.Text = $"Waiting to send: {_service.PendingCount}";
        if (_service.FailedCount > 0)
        {
            FailedCountText.Text = $"Failed to send: {_service.FailedCount}";
            FailedCountText.Visibility = Visibility.Visible;
            RetryFailedButton.Visibility = Visibility.Visible;
            RetryFailedButton.IsEnabled = !_service.IsSending;
        }
        else
        {
            FailedCountText.Visibility = Visibility.Collapsed;
            RetryFailedButton.Visibility = Visibility.Collapsed;
        }

        SendNowButton.IsEnabled = _service.CanSendScrobbles
            && !_service.IsSending
            && _service.PendingCount > 0;

        if (_service.AccountNotice is not null)
        {
            ShowAccountNotice(_service.AccountNotice, InfoBarSeverity.Warning);
        }
        else if (_service.Account is AccountState.SignedOut && !_service.HasCredentials)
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
        if (_service?.ListenBrainzUsername is { } username)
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

        var editable = _service is not null && !connecting;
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
        if (_service is null)
        {
            ScrobblePercentCombo.IsEnabled = false;
            ScrobbleCapToggle.IsEnabled = false;
            return;
        }

        ScrobblePercentCombo.IsEnabled = true;
        ScrobbleCapToggle.IsEnabled = true;

        var rules = _service.ScrobbleRules;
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
        if (_updatingScrobbleTiming || _service is null)
        {
            return;
        }

        var index = ScrobblePercentCombo.SelectedIndex;
        if (index < 0 || index >= ScrobblePercentChoices.Length)
        {
            return;
        }

        var rules = new ScrobbleRules(ScrobblePercentChoices[index], ScrobbleCapToggle.IsOn);
        if (rules == _service.ScrobbleRules)
        {
            return;
        }

        _service.ScrobbleRules = rules;
    }

    // ---- Handlers ----

    private void OnSignInClick(object sender, RoutedEventArgs e)
    {
        if (_service is not null)
        {
            _ = _service.StartSignInAsync();
        }
    }

    private void OnReopenApprovalClick(object sender, RoutedEventArgs e) =>
        _service?.ReopenApprovalPage();

    private void OnCancelSignInClick(object sender, RoutedEventArgs e) =>
        _service?.CancelSignIn();

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        if (_service is null)
        {
            return;
        }

        if (Content?.XamlRoot is not { } xamlRoot)
        {
            _service.SignOut();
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
            _service.SignOut();
        }
    }

    private async void OnListenBrainzConnectClick(object sender, RoutedEventArgs e)
    {
        if (_service is null || _isConnectingListenBrainz)
        {
            return;
        }

        _isConnectingListenBrainz = true;
        ShowListenBrainzError(null);
        ApplyListenBrainzBusyState();

        var result = ListenBrainzConnectResult.NetworkError;
        try
        {
            result = await _service.ConnectListenBrainzAsync(ListenBrainzTokenBox.Password ?? "");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[Scrova] ListenBrainz connect failed: {ex.GetType().Name}: {ex.Message}");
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
        _service?.DisconnectListenBrainz();
    }

    private void OnSendNowClick(object sender, RoutedEventArgs e)
    {
        if (_service is not null)
        {
            _ = _service.FlushAsync();
        }
    }

    private void OnRetryFailedClick(object sender, RoutedEventArgs e)
    {
        if (_service is not null)
        {
            _ = _service.RetryFailedAsync();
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
            StartupNoticeText.Text = $"Could not update startup setting: {ex.Message}";
            StartupNoticeText.Visibility = Visibility.Visible;
            RefreshStartupToggle();
        }
    }

    private void OnScrobblePercentChanged(object sender, SelectionChangedEventArgs e) =>
        ApplyScrobbleTiming();

    private void OnScrobbleCapToggled(object sender, RoutedEventArgs e) =>
        ApplyScrobbleTiming();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
