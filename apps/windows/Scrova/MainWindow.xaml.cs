using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Scrova.Pages;
using Windows.System;

namespace Scrova;

/// <summary>The app's only window: a title bar, the section tabs and the selected page.</summary>
public sealed partial class MainWindow : Window
{
    // Effective pixels: wide enough for the cover, tall enough for the whole now playing page.
    private const int DefaultWidth = 400;
    private const int DefaultHeight = 720;

    /// <summary>Windows cuts tray tooltips off past 127 characters; stay below that.</summary>
    private const int MaxToolTipLength = 120;

    private readonly AppServices _services;
    private readonly PageContext _pageContext;
    private int _shownTabIndex = -1;
    private bool _isQuitting;

    public MainWindow()
    {
        InitializeComponent();
        WindowSizing.Resize(this, DefaultWidth, DefaultHeight);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        TitleBarTheming.Attach(this);
        AppIcon.Apply(this);

        TrayIcon.Icon = AppIcon.LoadForTray();
        TrayIcon.LeftClickCommand = new DelegateCommand(ShowMainWindow);
        // Ensure the tray icon is created immediately even when launched --minimized.
        TrayIcon.ForceCreate(enablesEfficiencyMode: false);

        _services = new AppServices(DispatcherQueue);
        _services.PlaybackChanged += UpdateTrayToolTip;
        _pageContext = new PageContext(_services, Show);

        // Ctrl+, opens Settings from any tab (VK_OEM_COMMA has no VirtualKey name).
        var settingsAccelerator = new KeyboardAccelerator
        {
            Key = (VirtualKey)188,
            Modifiers = VirtualKeyModifiers.Control,
        };
        settingsAccelerator.Invoked += (_, e) =>
        {
            Show(AppSection.Settings);
            e.Handled = true;
        };
        Root.KeyboardAccelerators.Add(settingsAccelerator);

        // Closing the window hides it to the system tray instead of exiting the process.
        AppWindow.Closing += (_, e) =>
        {
            if (!_isQuitting)
            {
                e.Cancel = true;
                AppWindow.Hide();
            }
        };

        Closed += (_, _) =>
        {
            _services.Dispose();
            TrayIcon.Dispose();
        };

        Show(AppSection.NowPlaying);
        _ = _services.StartObservingAsync();
    }

    // ---- Tray & window lifecycle ----

    public void ShowMainWindow()
    {
        AppWindow.Show();
        Activate();
    }

    private void OnTrayOpenClick(object sender, RoutedEventArgs e) => ShowMainWindow();

    private void OnTraySettingsClick(object sender, RoutedEventArgs e)
    {
        Show(AppSection.Settings);
        ShowMainWindow();
    }

    private void OnTrayQuitClick(object sender, RoutedEventArgs e) => QuitApplication();

    private void QuitApplication()
    {
        _isQuitting = true;
        Close();
        Application.Current.Exit();
    }

    private void UpdateTrayToolTip()
    {
        var playback = _services.Playback;
        if (!playback.HasTrack)
        {
            TrayIcon.ToolTipText = "Scrova";
            return;
        }

        var track = playback.Artist is null ? playback.Title : $"{playback.Artist} – {playback.Title}";
        var tooltip = $"Scrova · {track}";
        TrayIcon.ToolTipText = tooltip.Length <= MaxToolTipLength
            ? tooltip
            : tooltip[..(MaxToolTipLength - 1)] + "…";
    }

    // ---- Tabs ----

    private void Show(AppSection section) =>
        Tabs.SelectedItem = section switch
        {
            AppSection.History => HistoryTab,
            AppSection.Settings => SettingsTab,
            _ => NowPlayingTab,
        };

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not { } tab)
        {
            return;
        }

        var page = tab == HistoryTab ? typeof(HistoryPage)
            : tab == SettingsTab ? typeof(SettingsPage)
            : typeof(NowPlayingPage);

        // Slide towards the chosen tab, so the pages feel laid out in tab order.
        var index = sender.Items.IndexOf(tab);
        NavigationTransitionInfo transition = _shownTabIndex < 0
            ? new SuppressNavigationTransitionInfo()
            : new SlideNavigationTransitionInfo
            {
                Effect = index > _shownTabIndex
                    ? SlideNavigationTransitionEffect.FromRight
                    : SlideNavigationTransitionEffect.FromLeft,
            };
        _shownTabIndex = index;
        PageFrame.Navigate(page, _pageContext, transition);
    }
}
