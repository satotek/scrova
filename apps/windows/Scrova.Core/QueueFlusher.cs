using System.Net.NetworkInformation;
using uniffi.scrova_core;
using uniffi.scrova_ffi;

namespace Scrova.Core;

/// <summary>
/// Sends the queue of the core after each scrobble, periodically and when the network returns,
/// and keeps the counts the pages show.
/// </summary>
internal sealed class QueueFlusher : IDisposable
{
    private readonly IScrova _scrova;
    private readonly AccountNotices _notices;
    private readonly Func<bool> _canSend;
    private readonly Func<Exception, bool> _tryClearRejectedAccount;
    private readonly Action _changed;
    private readonly bool _monitorNetwork;

    private readonly object _stateLock = new();
    // Never disposed: a send that is still running at quit releases it when it ends.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;
    private volatile bool _disposed;

    private bool _isSending;
    private ulong _pendingCount;
    private ulong _failedCount;
    private ScrobbleRecord? _lastScrobble;
    private long _historyRevision;

    /// <param name="canSend">Whether any account is connected.</param>
    /// <param name="tryClearRejectedAccount">
    /// Disconnects the account an error is about. Returns false for errors about anything else.
    /// </param>
    /// <param name="changed">Called on any thread after the queue or its notice changed.</param>
    public QueueFlusher(
        IScrova scrova,
        AccountNotices notices,
        Func<bool> canSend,
        Func<Exception, bool> tryClearRejectedAccount,
        Action changed,
        TimeSpan? interval,
        bool monitorNetwork)
    {
        _scrova = scrova;
        _notices = notices;
        _canSend = canSend;
        _tryClearRejectedAccount = tryClearRejectedAccount;
        _changed = changed;
        _monitorNetwork = monitorNetwork;

        Refresh();

        if (interval is { } period && period > TimeSpan.Zero)
        {
            _timer = new Timer(_ => _ = FlushAsync(), null, period, period);
        }

        if (_monitorNetwork)
        {
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        }
    }

    public bool IsSending
    {
        get { lock (_stateLock) return _isSending; }
    }

    public ulong PendingCount
    {
        get { lock (_stateLock) return _pendingCount; }
    }

    public ulong FailedCount
    {
        get { lock (_stateLock) return _failedCount; }
    }

    public ScrobbleRecord? LastScrobble
    {
        get { lock (_stateLock) return _lastScrobble; }
    }

    public long HistoryRevision
    {
        get { lock (_stateLock) return _historyRevision; }
    }

    public async Task<FlushReport?> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !_canSend())
        {
            return null;
        }

        // Non-blocking try-enter mirrors macOS AppModel's `!isSending` guard so overlapping
        // triggers (timer + scrobble + manual button) collapse cleanly.
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        SetSending(true);
        _changed();

        try
        {
            if (_disposed || !_canSend())
            {
                return null;
            }

            var report = await _scrova.Flush().ConfigureAwait(false);
            _notices.Clear(AccountNoticeKind.Sending);
            return report;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_tryClearRejectedAccount(ex))
            {
                AppLog.Error("queue.flush", ex);
                _notices.Set(AccountNoticeKind.Sending, ErrorText.Describe(ex));
            }

            return null;
        }
        finally
        {
            SetSending(false);
            Refresh();
            _gate.Release();
        }
    }

    public async Task<uint> RetryFailedAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return 0;
        }

        uint retried;
        try
        {
            retried = _scrova.RetryFailed();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("queue.retry-failed", ex);
            _notices.Set(AccountNoticeKind.Sending, ErrorText.Describe(ex));
            _changed();
            return 0;
        }

        Refresh();
        if (retried > 0)
        {
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        return retried;
    }

    /// <summary>Reads the queue again after something may have changed it.</summary>
    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var pending = _scrova.PendingCount();
            var failed = _scrova.FailedCount();
            var last = _scrova.RecentScrobbles(1).FirstOrDefault();

            lock (_stateLock)
            {
                _pendingCount = pending;
                _failedCount = failed;
                _lastScrobble = last;
                _historyRevision++;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("queue.refresh", ex);
        }

        _changed();
    }

    public void Dispose()
    {
        _disposed = true;

        if (_monitorNetwork)
        {
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        }

        _timer?.Dispose();
        _timer = null;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable && PendingCount > 0)
        {
            _ = FlushAsync();
        }
    }

    private void SetSending(bool value)
    {
        lock (_stateLock)
        {
            _isSending = value;
        }
    }
}
