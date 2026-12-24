using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Scrova.Core;
using uniffi.scrova_ffi;
using static Scrova.XamlHelpers;

namespace Scrova.Pages;

/// <summary>Every scrobble stored on this device, and the queue of those not sent yet.</summary>
public sealed partial class HistoryPage : Page
{
    private const uint PageSize = 50;

    /// <summary>How far from the end the next page is loaded, so scrolling rarely has to wait.</summary>
    private const int PrefetchDistance = 10;

    private readonly ScrobbleRows _rows = [];
    private readonly DispatcherQueueTimer _ageTimer;

    private AppServices? _services;
    private HistoryCursor? _next;
    private long? _loadedRevision;
    private bool _isLoading;
    private bool _reloadRequested;

    public HistoryPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        HistoryList.ItemsSource = _rows;

        // Keeps "3m ago" true while the page stays open.
        _ageTimer = DispatcherQueue.CreateTimer();
        _ageTimer.Interval = TimeSpan.FromMinutes(1);
        _ageTimer.Tick += (_, _) => _rows.RefreshAges();
    }

    private ScrovaService? Scrobbler => _services?.Scrobbler;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _services = ((PageContext)e.Parameter).Services;
        _services.ScrobblerChanged += Render;
        _loadedRevision = null;
        _ageTimer.Start();
        Render();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _ageTimer.Stop();
        if (_services is not null)
        {
            _services.ScrobblerChanged -= Render;
        }
    }

    private void Render()
    {
        RenderQueue();

        if (Scrobbler is not { } scrobbler)
        {
            ErrorBar.Show(_services?.SetupFailure, InfoBarSeverity.Error);
            RenderContentState();
        }
        else if (scrobbler.HistoryRevision is var revision && revision != _loadedRevision)
        {
            _loadedRevision = revision;
            _ = ReloadAsync();
        }
    }

    private void RenderQueue()
    {
        var pending = Scrobbler?.PendingCount ?? 0;
        var failed = Scrobbler?.FailedCount ?? 0;

        List<string> parts = [];
        if (pending > 0)
        {
            parts.Add(Localized.Format("QueueWaiting", pending));
        }
        if (failed > 0)
        {
            parts.Add(Localized.Format("QueueNotSent", failed));
        }

        QueueText.Text = parts.Count > 0 ? string.Join(" · ", parts) : Localized.Get("QueueEmpty");
        QueueActions.Visibility = VisibleWhen(parts.Count > 0);
        SendNowButton.Visibility = VisibleWhen(pending > 0);
        RetryFailedButton.Visibility = VisibleWhen(failed > 0);

        var canSend = Scrobbler is { CanSendScrobbles: true, IsSending: false };
        SendNowButton.IsEnabled = canSend;
        RetryFailedButton.IsEnabled = Scrobbler is { IsSending: false };
    }

    /// <summary>Re-reads as much of the history as is already listed.</summary>
    private async Task ReloadAsync()
    {
        if (_isLoading)
        {
            // The running read may have started before the change that asked for this one.
            _reloadRequested = true;
            return;
        }

        do
        {
            _reloadRequested = false;
            await LoadAsync((uint)Math.Max(PageSize, _rows.Count), before: null);
        }
        while (_reloadRequested);
    }

    private async Task LoadAsync(uint limit, HistoryCursor? before)
    {
        if (Scrobbler is not { } scrobbler || _services is not { } services)
        {
            return;
        }

        _isLoading = true;
        try
        {
            var (page, scrobbles) = await Task.Run(() =>
            {
                var read = scrobbler.ScrobbleHistory(limit, before);
                return (read, read.Items.Select(record => ScrobbleWithCover.Find(record, services)).ToList());
            });
            if (before is null)
            {
                _rows.Sync(scrobbles);
            }
            else
            {
                _rows.Append(scrobbles);
            }

            _next = page.Next;
            ErrorBar.Show(null, InfoBarSeverity.Error);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("history.load", ex);
            ErrorBar.Show(Localized.Get("HistoryLoadFailed"), InfoBarSeverity.Error);
        }
        finally
        {
            _isLoading = false;
        }

        RenderContentState();
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not ScrobbleRow)
        {
            return;
        }

        // The list only creates containers near the viewport, so reaching the last rows means
        // the user is about to scroll past what is loaded.
        if (args.ItemIndex >= _rows.Count - PrefetchDistance && _next is { } cursor && !_isLoading)
        {
            _ = LoadNextPageAsync(cursor);
        }
    }

    private async Task LoadNextPageAsync(HistoryCursor cursor)
    {
        // Changing the collection while the list reports a container is not allowed.
        await Task.Yield();
        if (!_isLoading && _next == cursor)
        {
            await LoadAsync(PageSize, cursor);
            if (_reloadRequested)
            {
                await ReloadAsync();
            }
        }
    }

    /// <summary>
    /// Replaces the list and its queue card with the empty state when there is no history. An
    /// error keeps them, because the history may not be empty at all.
    /// </summary>
    private void RenderContentState()
    {
        var isEmpty = _rows.Count == 0 && !ErrorBar.IsOpen;
        EmptyState.Visibility = VisibleWhen(isEmpty);
        QueueCard.Visibility = VisibleWhen(!isEmpty);
    }

    private void OnSendNowClick(object sender, RoutedEventArgs e) =>
        _ = Scrobbler?.FlushAsync();

    private void OnRetryFailedClick(object sender, RoutedEventArgs e) =>
        _ = Scrobbler?.RetryFailedAsync();
}
