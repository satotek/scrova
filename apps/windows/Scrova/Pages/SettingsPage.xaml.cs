using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Scrova.Core;
using uniffi.scrova_core;
using uniffi.scrova_ffi;
using Windows.System;

namespace Scrova.Pages;

/// <summary>Accounts, scrobble timing, startup registration and version information.</summary>
public sealed partial class SettingsPage : Page
{
    // Mirrors the Apple settings choices (ScrobbleTimingSection).
    private static readonly byte[] ScrobblePercentChoices = [50, 60, 70, 80, 90];

    private AppServices? _services;
    private bool _isConnectingListenBrainz;
    private bool _updatingStartupToggle;
    // Starts true so events fired while the controls are populated cannot overwrite the
    // saved rules before Render loads them.
    private bool _updatingScrobbleTiming = true;

    public SettingsPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;

        LastfmApprovalCard.Header = Localized.Get("ApprovalTitle");
        LastfmApprovalCard.Description = Localized.Get("ApprovalDetail");
        foreach (var percent in ScrobblePercentChoices)
        {
            ScrobblePercentCombo.Items.Add(Localized.Format(
                percent == ScrobbleTiming.LastfmDefault.Percent ? "ScrobblePercentDefault" : "ScrobblePercentOfTrack",
                percent));
        }
    }

    private ScrovaService? Scrobbler => _services?.Scrobbler;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _services = ((PageContext)e.Parameter).Services;
        _services.ScrobblerChanged += Render;
        RefreshStartupToggle();
        RenderAbout();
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

    // ---- Rendering ----

    private void Render()
    {
        RenderNotice();
        RenderLastfm();
        RenderListenBrainz();
        RenderScrobbleTiming();
    }

    private void RenderNotice()
    {
        var (message, severity) = Scrobbler switch
        {
            null => (_services?.SetupFailure, InfoBarSeverity.Error),
            { AccountNotice: { } notice } => (notice, InfoBarSeverity.Warning),
            { HasCredentials: false, Account: AccountState.SignedOut } =>
                (LastfmCredentials.MissingCredentialsNotice, InfoBarSeverity.Informational),
            _ => (null, InfoBarSeverity.Informational),
        };

        AccountNoticeBar.Severity = severity;
        AccountNoticeBar.Message = message ?? "";
        AccountNoticeBar.IsOpen = !string.IsNullOrWhiteSpace(message);
    }

    private void RenderLastfm()
    {
        var account = Scrobbler?.Account ?? new AccountState.SignedOut();
        SignInButton.IsEnabled = Scrobbler?.HasCredentials == true;
        LastfmSignedOutCard.Visibility = VisibleWhen(account is AccountState.SignedOut);
        LastfmApprovalCard.Visibility = VisibleWhen(account is AccountState.AwaitingApproval);
        LastfmSignedInCard.Visibility = VisibleWhen(account is AccountState.SignedIn);

        if (account is AccountState.SignedIn { Username: var username })
        {
            LastfmUsernameText.Text = username;
            ProfileLink.NavigateUri = new Uri($"https://www.last.fm/user/{Uri.EscapeDataString(username)}");
        }
    }

    private void RenderListenBrainz()
    {
        var username = Scrobbler?.ListenBrainzUsername;
        ListenBrainzExpander.Description = username is null
            ? Localized.Get("ListenBrainzNotConnected")
            : Localized.Format("ListenBrainzConnectedAs", username);
        ListenBrainzTokenPanel.Visibility = VisibleWhen(username is null);
        ListenBrainzDisconnectButton.Visibility = VisibleWhen(username is not null);

        ListenBrainzConnectProgress.IsActive = _isConnectingListenBrainz;
        var editable = Scrobbler is not null && !_isConnectingListenBrainz;
        ListenBrainzTokenBox.IsEnabled = editable;
        ListenBrainzConnectButton.IsEnabled = editable;
        ListenBrainzDisconnectButton.IsEnabled = editable;
    }

    private void ShowListenBrainzError(string? message)
    {
        ListenBrainzErrorText.Text = message ?? "";
        ListenBrainzErrorText.Visibility = VisibleWhen(!string.IsNullOrWhiteSpace(message));
    }

    private void RenderScrobbleTiming()
    {
        ScrobbleAfterCard.IsEnabled = Scrobbler is not null;
        ScrobbleCapCard.IsEnabled = Scrobbler is not null;
        if (Scrobbler is null)
        {
            return;
        }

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

    private void RenderAbout()
    {
        // Without the native library there is no core version to ask for.
        var core = Scrobbler is null ? "—" : ScrovaFfiMethods.CoreVersion();
        var app = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "—";
        AboutCard.Description = Localized.Format("AboutVersion", app, core);
    }

    private static Visibility VisibleWhen(bool condition) =>
        condition ? Visibility.Visible : Visibility.Collapsed;

    // ---- Last.fm ----

    private void OnSignInClick(object sender, RoutedEventArgs e) =>
        _ = Scrobbler?.StartSignInAsync();

    private void OnReopenApprovalClick(object sender, RoutedEventArgs e) =>
        Scrobbler?.ReopenApprovalPage();

    private void OnCancelSignInClick(object sender, RoutedEventArgs e) =>
        Scrobbler?.CancelSignIn();

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = Localized.Get("SignOutTitle"),
            Content = Localized.Get("SignOutBody"),
            PrimaryButtonText = Localized.Get("SignOutConfirm"),
            CloseButtonText = Localized.Get("Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            Scrobbler?.SignOut();
        }
    }

    // ---- ListenBrainz ----

    private void OnListenBrainzTokenKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = ConnectListenBrainzAsync();
        }
    }

    private void OnListenBrainzConnectClick(object sender, RoutedEventArgs e) =>
        _ = ConnectListenBrainzAsync();

    private async Task ConnectListenBrainzAsync()
    {
        if (Scrobbler is null || _isConnectingListenBrainz)
        {
            return;
        }

        _isConnectingListenBrainz = true;
        ShowListenBrainzError(null);
        RenderListenBrainz();

        var result = ListenBrainzConnectResult.NetworkError;
        try
        {
            result = await Scrobbler.ConnectListenBrainzAsync(ListenBrainzTokenBox.Password);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("listenbrainz.connect", ex);
        }
        finally
        {
            _isConnectingListenBrainz = false;
            RenderListenBrainz();
        }

        if (result == ListenBrainzConnectResult.Connected)
        {
            ListenBrainzTokenBox.Password = "";
        }

        ShowListenBrainzError(result switch
        {
            ListenBrainzConnectResult.Connected => null,
            ListenBrainzConnectResult.InvalidToken => Localized.Get("ListenBrainzInvalidToken"),
            ListenBrainzConnectResult.SaveFailed => Localized.Get("ListenBrainzSaveFailed"),
            _ => Localized.Get("ListenBrainzUnreachable"),
        });
    }

    private void OnListenBrainzDisconnectClick(object sender, RoutedEventArgs e) =>
        Scrobbler?.DisconnectListenBrainz();

    // ---- Scrobble timing ----

    private void OnScrobblePercentChanged(object sender, SelectionChangedEventArgs e) =>
        ApplyScrobbleTiming();

    private void OnScrobbleCapToggled(object sender, RoutedEventArgs e) =>
        ApplyScrobbleTiming();

    private void ApplyScrobbleTiming()
    {
        var index = ScrobblePercentCombo.SelectedIndex;
        if (_updatingScrobbleTiming || Scrobbler is null || index < 0)
        {
            return;
        }

        var rules = new ScrobbleRules(ScrobblePercentChoices[index], ScrobbleCapToggle.IsOn);
        if (rules != Scrobbler.ScrobbleRules)
        {
            Scrobbler.ScrobbleRules = rules;
        }
    }

    // ---- Startup ----

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_updatingStartupToggle)
        {
            return;
        }

        try
        {
            StartupRegistration.SetEnabled(StartupToggle.IsOn);
            StartupNoticeBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            AppLog.Error("startup.set", ex);
            StartupNoticeBar.Message = Localized.Format("StartupFailed", ex.Message);
            StartupNoticeBar.IsOpen = true;
            RefreshStartupToggle();
        }
    }
}
