using uniffi.scrova_core;
using uniffi.scrova_ffi;

namespace Scrova.Core.Tests;

/// <summary>A core without a database or a network, whose answers each test chooses.</summary>
internal sealed class FakeScrova : IScrova
{
    public string? SessionKey { get; private set; }
    public string? ListenBrainzToken { get; private set; }
    public string ValidListenBrainzToken { get; set; } = "lb-valid";
    public string ListenBrainzUsername { get; set; } = "carol";
    public int BeginAuthorizationCalls { get; private set; }
    public int FlushCalls { get; private set; }
    public int RetryFailedCalls { get; private set; }
    public int ValidateListenBrainzCalls { get; private set; }
    public uint RetryFailedResult { get; set; }
    public Queue<Task<AuthRequest>> AuthorizationRequests { get; } = new();
    public Queue<Func<LastfmAccount>> CompleteResults { get; } = new();
    public Func<string, Task<LastfmAccount>>? OnCompleteAuthorizationAsync { get; set; }
    public Func<string, LastfmAccount>? OnCompleteAuthorization { get; set; }
    public Func<string, ListenBrainzAccount>? OnValidateListenBrainzToken { get; set; }
    public Func<FlushReport>? OnFlush { get; set; }
    public Func<Task<FlushReport>>? OnFlushAsync { get; set; }
    public Func<PlaybackEvent, EngineOutput[]>? OnPlaybackEvent { get; set; }
    public Action? OnUpdateNowPlaying { get; set; }
    public ScrobbleRules Rules { get; private set; } = ScrobbleTiming.LastfmDefault;
    public List<PlaybackEvent> ObservedEvents { get; } = [];

    public Task<AuthRequest> BeginAuthorization()
    {
        BeginAuthorizationCalls++;
        return AuthorizationRequests.TryDequeue(out var request)
            ? request
            : Task.FromResult(ApprovalRequest("tok-1"));
    }

    public static AuthRequest ApprovalRequest(string token) =>
        new(token, $"https://www.last.fm/api/auth/?api_key=key&token={token}");

    public Task<LastfmAccount> CompleteAuthorization(string token)
    {
        if (OnCompleteAuthorizationAsync is not null)
        {
            return OnCompleteAuthorizationAsync(token);
        }

        if (OnCompleteAuthorization is not null)
        {
            return Task.FromResult(OnCompleteAuthorization(token));
        }

        var next = CompleteResults.Dequeue();
        return Task.FromResult(next());
    }

    public ulong FailedCount() => 0;

    public Task<FlushReport> Flush()
    {
        FlushCalls++;
        if (OnFlushAsync is not null)
        {
            return OnFlushAsync();
        }

        if (OnFlush is not null)
        {
            return Task.FromResult(OnFlush());
        }

        return Task.FromResult(new FlushReport(0, 0, 0, 0, 0));
    }

    public EngineOutput[] HandlePlaybackEvent(PlaybackEvent @event)
    {
        ObservedEvents.Add(@event);
        return OnPlaybackEvent?.Invoke(@event) ?? [];
    }
    public bool IsListenbrainzConnected() => ListenBrainzToken is not null;
    public bool IsSignedIn() => SessionKey is not null;
    public DateTime? LibraryScannedAt(string source) => null;
    public ulong PendingCount() => 0;
    public ScrobbleRecord[] RecentScrobbles(uint limit) => [];
    public RecoveryReport RecoverLibraryHistory(string source, LibraryItem[] items) => new(false, 0, 0);
    public RecoveryReport RecoverRecentlyPlayed(string source, Track[] items, Track? nowPlaying, TimeSpan? nowPlayingPosition, bool nowPlayingIsPlaying) => new(false, 0, 0);

    public uint RetryFailed()
    {
        RetryFailedCalls++;
        return RetryFailedResult;
    }

    public HistoryPage ScrobbleHistory(uint limit, HistoryCursor? before) => new([], null);
    public ScrobbleRules ScrobbleRules() => Rules;
    public SessionProgress? SessionProgress(string source) => null;
    public void SetListenbrainzToken(string? token) => ListenBrainzToken = token;
    public void SetSessionKey(string? sessionKey) => SessionKey = sessionKey;
    public void SetScrobbleRules(ScrobbleRules rules) => Rules = rules;
    public Task UpdateNowPlaying(Track track)
    {
        OnUpdateNowPlaying?.Invoke();
        return Task.CompletedTask;
    }

    public Task<ListenBrainzAccount> ValidateListenbrainzToken(string token)
    {
        ValidateListenBrainzCalls++;
        if (OnValidateListenBrainzToken is not null)
        {
            return Task.FromResult(OnValidateListenBrainzToken(token));
        }

        if (!string.Equals(token, ValidListenBrainzToken, StringComparison.Ordinal))
        {
            throw new ScrovaException.ListenBrainzTokenInvalid();
        }

        return Task.FromResult(new ListenBrainzAccount(ListenBrainzUsername));
    }
}
