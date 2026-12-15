//! UniFFI surface for Swift (Apple) and Kotlin (Android).
//!
//! This layer wires the engine, the queue and the Last.fm and ListenBrainz
//! clients together and
//! owns synchronisation and object lifetimes. Scrobble rules, persistence and
//! the wire protocol stay in their own crates, because Windows will need a
//! separate C ABI layer and nothing here should be the only way to reach them.
//!
//! The native app drives all network activity (`update_now_playing`, `flush`)
//! instead of a background task inside Rust: iOS only grants execution time to
//! the app itself, so the app must decide when sending is possible.

mod error;
mod records;

use std::collections::{HashMap, HashSet};
use std::sync::{Arc, Mutex};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use scrova_core::{
    EngineConfig, EngineOutput, KnownPlay, LibraryItem, LibraryState, NowPlayingHint,
    PlaybackEvent, RecentPlayedInput, RecoveryConfig, Scrobble, ScrobbleEngine, ScrobbleOrigin,
    ScrobbleRules, SessionProgress, TimestampAccuracy, Track, plan_recent_played_for_source,
    plan_recovery, recent_played_key, scrobble_threshold,
};
use scrova_lastfm::{
    Credentials, LastfmClient, LastfmError, NowPlaying, RetryClass, ScrobbleOutcome,
};
use scrova_listenbrainz::{
    ListenBrainzClient, ListenBrainzError, MAX_LISTENS_PER_REQUEST,
    RetryClass as ListenBrainzRetryClass,
};
use scrova_storage::{
    HistoryCursor as StorageHistoryCursor, HistoryPage as StorageHistoryPage, LASTFM_DESTINATION,
    LISTENBRAINZ_DESTINATION, LibraryScan, QueueId, QueueItem, Store,
};

pub use error::ScrovaError;
pub use records::{
    AuthRequest, DeliveryStatus, FlushReport, HistoryCursor, HistoryPage, LastfmAccount,
    ListenBrainzAccount, RecoveryReport, ScrobbleRecord, ScrovaConfig,
};

uniffi::setup_scaffolding!();

/// Last.fm's documented batch limit for `track.scrobble`.
const BATCH_SIZE: usize = 50;
/// Floor for the delay after a rate-limit response (error 29), on top of the
/// regular exponential backoff.
const RATE_LIMIT_BACKOFF: Duration = Duration::from_secs(5 * 60);
/// Retry cadence while the API key is suspended (error 26). Nothing we do will
/// fix it, so only check back occasionally.
const SUSPENDED_BACKOFF: Duration = Duration::from_secs(60 * 60);
/// Start times of one play estimated from two observations differ by polling
/// jitter and rounding, far less than this.
const RESTART_DUPLICATE_WINDOW: Duration = Duration::from_secs(30);

#[derive(uniffi::Object)]
pub struct Scrova {
    // Observers on Apple platforms call in from arbitrary threads/queues.
    engine: Mutex<ScrobbleEngine>,
    store: Store,
    lastfm: LastfmClient,
    listenbrainz: ListenBrainzClient,
    // Owned by the native secure storage; Rust only keeps it in memory.
    session_key: Mutex<Option<String>>,
    // Same ownership as the session key.
    listenbrainz_token: Mutex<Option<String>>,
    // Two overlapping flushes would claim disjoint batches and could send them
    // out of chronological order.
    flush_lock: tokio::sync::Mutex<()>,
}

#[uniffi::export(async_runtime = "tokio")]
impl Scrova {
    #[uniffi::constructor]
    pub fn new(config: ScrovaConfig) -> Result<Arc<Self>, ScrovaError> {
        let credentials = Credentials::new(config.lastfm_api_key, config.lastfm_shared_secret);
        let lastfm = match config.lastfm_base_url {
            Some(url) => LastfmClient::with_base_url(credentials, url),
            None => LastfmClient::new(credentials),
        };
        let listenbrainz = match config.listenbrainz_base_url {
            Some(url) => ListenBrainzClient::with_base_url(url),
            None => ListenBrainzClient::new(),
        };
        Self::with_parts(Store::open(&config.database_path)?, lastfm, listenbrainz)
    }

    pub fn set_session_key(&self, session_key: Option<String>) {
        *lock(&self.session_key) = session_key;
    }

    /// Whether a Last.fm session is set.
    pub fn is_signed_in(&self) -> bool {
        lock(&self.session_key).is_some()
    }

    /// Sets or clears the ListenBrainz user token. Plays observed from now on
    /// are queued for ListenBrainz too; earlier ones are not backfilled.
    pub fn set_listenbrainz_token(&self, token: Option<String>) {
        let token = token
            .map(|token| token.trim().to_owned())
            .filter(|token| !token.is_empty());
        *lock(&self.listenbrainz_token) = token;
    }

    pub fn is_listenbrainz_connected(&self) -> bool {
        lock(&self.listenbrainz_token).is_some()
    }

    /// Checks a pasted token without storing it, so the UI can show whose
    /// account it is before saving it to secure storage.
    pub async fn validate_listenbrainz_token(
        &self,
        token: String,
    ) -> Result<ListenBrainzAccount, ScrovaError> {
        match self.listenbrainz.validate_token(&token).await {
            Ok(Some(username)) => Ok(ListenBrainzAccount { username }),
            Ok(None) => Err(ScrovaError::ListenBrainzTokenInvalid),
            Err(ListenBrainzError::InvalidInput(_)) => Err(ScrovaError::ListenBrainzTokenInvalid),
            Err(error) => Err(error.into()),
        }
    }

    /// Feeds one observation to the engine. Scrobbles are persisted before this
    /// returns, so they survive even if the app is killed right after.
    pub fn handle_playback_event(
        &self,
        event: PlaybackEvent,
    ) -> Result<Vec<EngineOutput>, ScrovaError> {
        let outputs = lock(&self.engine).handle(event);
        for output in &outputs {
            if let EngineOutput::Scrobble { scrobble } = output
                && !self.already_scrobbled(scrobble)?
            {
                self.store.enqueue_for(scrobble, &self.destinations())?;
            }
        }
        Ok(outputs)
    }

    /// Applies the user's scrobble timing. Values outside what Last.fm allows
    /// are clamped. Native apps call this at launch with the saved setting.
    pub fn set_scrobble_rules(&self, rules: ScrobbleRules) {
        lock(&self.engine).set_rules(rules);
    }

    pub fn scrobble_rules(&self) -> ScrobbleRules {
        lock(&self.engine).config().rules
    }

    pub fn session_progress(&self, source: String) -> Option<SessionProgress> {
        lock(&self.engine).progress(&source)
    }

    /// Compares one media-library snapshot with the stored baseline and queues
    /// plays that happened while the app could not observe playback.
    ///
    /// The first scan only establishes the baseline; it never replays the
    /// user's lifetime of plays.
    pub fn recover_library_history(
        &self,
        source: String,
        items: Vec<LibraryItem>,
    ) -> Result<RecoveryReport, ScrovaError> {
        let now = SystemTime::now();

        // A stable track ID is the only reliable join key across scans.
        let mut by_id: HashMap<String, LibraryItem> = HashMap::new();
        for item in items {
            if let Some(track_id) = item.track.source_track_id.as_deref()
                && !track_id.is_empty()
            {
                by_id.insert(track_id.to_owned(), item);
            }
        }
        let items: Vec<LibraryItem> = by_id.into_values().collect();
        let track_ids: Vec<String> = items
            .iter()
            .filter_map(|item| item.track.source_track_id.clone())
            .collect();

        let Some(baseline_at) = self.store.library_baseline(&source)? else {
            let states = items.iter().filter_map(library_state).collect::<Vec<_>>();
            self.store.apply_library_scan_for(
                &source,
                LibraryScan {
                    baseline: Some(now),
                    states: &states,
                    scrobbles: &[],
                },
                &self.destinations(),
            )?;
            return Ok(RecoveryReport {
                baseline_created: true,
                ..RecoveryReport::default()
            });
        };

        let previous = self.store.library_states(&source, &track_ids)?;
        let config = RecoveryConfig::default();
        let mut states = Vec::with_capacity(items.len());
        let mut recovered = Vec::new();
        let mut already_covered = 0_u32;

        for item in &items {
            let Some(track_id) = item.track.source_track_id.as_deref() else {
                continue;
            };
            let previous_state = previous.get(track_id);

            // Store the new snapshot even when no play can be placed. Otherwise
            // the same delta would be reconsidered on every scan.
            states.push((
                track_id.to_owned(),
                LibraryState {
                    play_count: item.play_count,
                    last_played_at: item.last_played_at,
                },
            ));

            let Some((from, to)) = recovery_query_range(item, previous_state, baseline_at, &config)
            else {
                continue;
            };
            let existing = self.store.existing_scrobble_starts(track_id, from, to)?;
            let plan = plan_recovery(item, previous_state, baseline_at, &existing, now, &config);
            already_covered = already_covered.saturating_add(plan.already_covered);

            for start in plan.starts {
                let Some(start_ms) = start
                    .duration_since(UNIX_EPOCH)
                    .ok()
                    .and_then(|duration| u64::try_from(duration.as_millis()).ok())
                else {
                    continue;
                };
                recovered.push(Scrobble {
                    track: item.track.clone(),
                    started_at: start,
                    timestamp_accuracy: TimestampAccuracy::Estimated,
                    origin: ScrobbleOrigin::HistoryRecovery,
                    source: source.clone(),
                    // Deterministic, so rerunning the same scan hits the
                    // scrobbles.session_id UNIQUE constraint instead of
                    // duplicating a listen.
                    session_id: format!("recovery:{source}:{track_id}:{start_ms}"),
                });
            }
        }

        // Keep the newest work when a long gap produces more than one call can
        // reasonably submit.
        recovered.sort_by_key(|scrobble| std::cmp::Reverse(scrobble.started_at));
        let mut seen = HashSet::new();
        recovered.retain(|scrobble| seen.insert(scrobble.session_id.clone()));
        recovered.truncate(config.max_scrobbles);

        let result = self.store.apply_library_scan_for(
            &source,
            LibraryScan {
                baseline: None,
                states: &states,
                scrobbles: &recovered,
            },
            &self.destinations(),
        )?;

        Ok(RecoveryReport {
            baseline_created: false,
            queued: result.queued,
            already_covered: already_covered.saturating_add(result.already_queued),
        })
    }

    /// Returns the first scan time for a source. The native side uses it to
    /// send only recently played items after the baseline.
    pub fn library_scanned_at(&self, source: String) -> Result<Option<SystemTime>, ScrovaError> {
        Ok(self.store.library_baseline(&source)?)
    }

    /// Recovers streamed plays from MusicKit's recently-played list.
    ///
    /// MusicKit has no timestamps, so the core planner chains durations
    /// backwards from `now`. Existing live/library plays are removed before the
    /// snapshot and queue commit together.
    pub fn recover_recently_played(
        &self,
        source: String,
        items: Vec<Track>,
        now_playing: Option<Track>,
        now_playing_position: Option<Duration>,
        now_playing_is_playing: bool,
    ) -> Result<RecoveryReport, ScrovaError> {
        let now = SystemTime::now();
        let previous = self.store.recent_snapshot(&source)?;
        let config = RecoveryConfig::default();

        let known = match previous.as_ref() {
            Some(previous) => {
                let since = previous
                    .taken_at
                    .checked_sub(Duration::from_secs(60 * 60))
                    .unwrap_or(UNIX_EPOCH);
                self.store.known_plays(&source, since)?
            }
            None => Vec::new(),
        };

        let now_playing = now_playing.map(|track| NowPlayingHint {
            key: recent_played_key(&track),
            position: now_playing_position,
            playing: now_playing_is_playing,
        });

        let plan = plan_recent_played_for_source(
            RecentPlayedInput {
                items,
                previous: previous.clone(),
                known,
                now_playing,
                now,
                config,
            },
            &source,
        );
        let baseline_created = previous.is_none();

        // The planner only looks one hour back for known plays. Widen the
        // duplicate check to the full recovery window so a play already
        // live-scrobbled or library-recovered earlier is not queued again.
        let dedupe_since = now.checked_sub(config.max_age).unwrap_or(UNIX_EPOCH);
        let existing = self.store.known_plays(&source, dedupe_since)?;
        let mut accepted = Vec::new();
        let mut already_covered = 0_u32;
        for scrobble in plan.plays {
            if has_known_play(&existing, &scrobble, &self.engine_config())
                || self.already_scrobbled(&scrobble)?
            {
                already_covered = already_covered.saturating_add(1);
                continue;
            }
            accepted.push(scrobble);
        }

        let result = self.store.apply_recent_played_for(
            &source,
            &plan.snapshot,
            &accepted,
            &self.destinations(),
        )?;

        Ok(RecoveryReport {
            baseline_created,
            queued: result.queued,
            already_covered: already_covered.saturating_add(result.already_queued),
        })
    }

    /// Step 1 of the desktop auth flow: open `url` in a browser, then call
    /// [`Self::complete_authorization`] with `token` once the user is back.
    pub async fn begin_authorization(&self) -> Result<AuthRequest, ScrovaError> {
        let token = self.lastfm.get_token().await?;
        let url = self.lastfm.authorize_url(&token);
        Ok(AuthRequest { token, url })
    }

    /// Exchanges an approved token for a session. Returns
    /// [`ScrovaError::AuthorizationPending`] while the user has not approved
    /// yet, so callers can simply try again.
    pub async fn complete_authorization(
        &self,
        token: String,
    ) -> Result<LastfmAccount, ScrovaError> {
        let session = self
            .lastfm
            .get_session(&token)
            .await
            .map_err(|error| match error {
                // auth.getSession documents 14 as "token not yet authorized".
                LastfmError::Api { code: 14, .. } => ScrovaError::AuthorizationPending,
                other => other.into(),
            })?;
        self.set_session_key(Some(session.key.clone()));
        Ok(LastfmAccount {
            username: session.name,
            session_key: session.key,
            subscriber: session.subscriber,
        })
    }

    /// Best effort: Last.fm asks clients not to retry failed Now Playing
    /// updates, so the caller should just log the error.
    ///
    /// Goes to every connected service. A Last.fm failure is reported in
    /// preference to a ListenBrainz one, since it is the primary account.
    pub async fn update_now_playing(&self, track: Track) -> Result<(), ScrovaError> {
        let session_key = lock(&self.session_key).clone();
        let token = lock(&self.listenbrainz_token).clone();
        if session_key.is_none() && token.is_none() {
            return Err(ScrovaError::NotSignedIn);
        }

        let listenbrainz_result = match &token {
            Some(token) => {
                let result = self
                    .listenbrainz
                    .playing_now(token, &records::playing_now(&track))
                    .await;
                self.forget_token_if_invalid(result).map_err(Into::into)
            }
            None => Ok(()),
        };
        let lastfm_result = match session_key {
            Some(session_key) => self.lastfm_now_playing(&session_key, track).await,
            None => Ok(()),
        };
        lastfm_result.and(listenbrainz_result)
    }

    /// Sends every due scrobble to every connected service, oldest first.
    ///
    /// Each service drains its own deliveries, so one being down never holds
    /// back the other. When both fail, the Last.fm error is the one returned.
    pub async fn flush(&self) -> Result<FlushReport, ScrovaError> {
        let _guard = self.flush_lock.lock().await;
        let session_key = lock(&self.session_key).clone();
        let token = lock(&self.listenbrainz_token).clone();
        if session_key.is_none() && token.is_none() {
            return Err(ScrovaError::NotSignedIn);
        }

        let mut report = FlushReport::default();
        let lastfm_result = match &session_key {
            Some(session_key) => self.flush_lastfm(session_key, &mut report).await,
            None => Ok(()),
        };
        let listenbrainz_result = match &token {
            Some(token) => self.flush_listenbrainz(token, &mut report).await,
            None => Ok(()),
        };
        lastfm_result.and(listenbrainz_result)?;

        report.remaining = self.pending_count()?;
        Ok(report)
    }

    /// Scrobbles waiting for at least one connected service.
    pub fn pending_count(&self) -> Result<u64, ScrovaError> {
        Ok(self.store.pending_scrobble_count(&self.destinations())?)
    }

    /// Scrobbles a connected service rejected permanently (for example bad
    /// metadata). They remain in the database until the user retries them.
    pub fn failed_count(&self) -> Result<u64, ScrovaError> {
        Ok(self.store.failed_scrobble_count(&self.destinations())?)
    }

    /// Returns permanently failed scrobbles to the send queue. Call `flush`
    /// afterwards so they go out immediately.
    pub fn retry_failed(&self) -> Result<u32, ScrovaError> {
        let mut count = 0_usize;
        for destination in self.destinations() {
            count += self.store.retry_failed(destination)?;
        }
        Ok(u32::try_from(count).unwrap_or(u32::MAX))
    }

    pub fn recent_scrobbles(&self, limit: u32) -> Result<Vec<ScrobbleRecord>, ScrovaError> {
        Ok(self
            .store
            .recent_preferring(limit as usize, &self.destinations())?
            .into_iter()
            .map(ScrobbleRecord::from)
            .collect())
    }

    /// Returns one History page ordered by playback time, newest first.
    ///
    /// `before` is the opaque `next` value from the previous page. Passing it
    /// back keeps paging stable even when several plays share a timestamp.
    /// Each play shows the status of the first connected service, Last.fm
    /// before ListenBrainz.
    pub fn scrobble_history(
        &self,
        limit: u32,
        before: Option<HistoryCursor>,
    ) -> Result<HistoryPage, ScrovaError> {
        let before = before.map(|cursor| StorageHistoryCursor {
            started_at: cursor.started_at,
            id: cursor.id,
        });
        let page: StorageHistoryPage =
            self.store
                .history_page_preferring(limit as usize, before, &self.destinations())?;
        Ok(HistoryPage {
            items: page.items.into_iter().map(ScrobbleRecord::from).collect(),
            next: page.next.map(|cursor| HistoryCursor {
                started_at: cursor.started_at,
                id: cursor.id,
            }),
        })
    }
}

impl Scrova {
    async fn lastfm_now_playing(&self, session_key: &str, track: Track) -> Result<(), ScrovaError> {
        let now_playing = NowPlaying {
            artist: track.artist,
            track: track.title,
            album: track.album,
            album_artist: track.album_artist,
            duration: track.duration,
            track_number: None,
        };
        let result = self
            .lastfm
            .update_now_playing(session_key, &now_playing)
            .await;
        self.forget_session_if_invalid(result).map_err(Into::into)
    }

    /// Drains the Last.fm queue in batches of 50.
    ///
    /// Stops at the first request-level failure and reschedules that batch, so
    /// a flaky connection does not burn through the whole queue's attempts.
    async fn flush_lastfm(
        &self,
        session_key: &str,
        report: &mut FlushReport,
    ) -> Result<(), ScrovaError> {
        loop {
            let now = SystemTime::now();
            let batch = self
                .store
                .claim_batch(LASTFM_DESTINATION, now, BATCH_SIZE)?;
            if batch.is_empty() {
                return Ok(());
            }
            let requests: Vec<_> = batch.iter().map(records::scrobble_request).collect();
            let ids: Vec<QueueId> = batch.iter().map(|item| item.id).collect();

            match self.lastfm.scrobble(session_key, &requests).await {
                Ok(outcomes) => self.record_outcomes(&batch, outcomes, report)?,
                Err(error) => {
                    let message = error.to_string();
                    let retry_at = |floor: Duration| {
                        now + scrova_storage::backoff(max_attempts(&batch) + 1).max(floor)
                    };
                    match error.retry_class() {
                        RetryClass::Retry => {
                            self.store
                                .mark_retry(&ids, retry_at(Duration::ZERO), &message)?;
                            report.retry_scheduled += ids.len() as u32;
                        }
                        RetryClass::RetryAfterBackoff => {
                            self.store
                                .mark_retry(&ids, retry_at(RATE_LIMIT_BACKOFF), &message)?;
                            report.retry_scheduled += ids.len() as u32;
                        }
                        RetryClass::Reauthenticate => {
                            // Keep the batch due immediately: it is fine once
                            // the user signs in again.
                            self.store.mark_retry(&ids, now, &message)?;
                            self.set_session_key(None);
                            return Err(ScrovaError::SessionInvalid);
                        }
                        RetryClass::Suspended => {
                            self.store
                                .mark_retry(&ids, now + SUSPENDED_BACKOFF, &message)?;
                            return Err(ScrovaError::ApiKeySuspended);
                        }
                        RetryClass::Permanent => {
                            // Kept in the database as failed rather than
                            // deleted, so a fix on our side can resend them.
                            self.store.mark_failed(&ids, &message)?;
                            report.failed += ids.len() as u32;
                        }
                    }
                    return Ok(());
                }
            }
        }
    }

    /// Drains the ListenBrainz queue. ListenBrainz accepts or rejects a whole
    /// request, so a rejected batch is retried one listen at a time to find
    /// the listen it objects to instead of failing its neighbours with it.
    async fn flush_listenbrainz(
        &self,
        token: &str,
        report: &mut FlushReport,
    ) -> Result<(), ScrovaError> {
        loop {
            let now = SystemTime::now();
            let batch =
                self.store
                    .claim_batch(LISTENBRAINZ_DESTINATION, now, MAX_LISTENS_PER_REQUEST)?;
            if batch.is_empty() {
                return Ok(());
            }
            let listens: Vec<_> = batch.iter().map(records::listen).collect();
            match self.listenbrainz.submit_listens(token, &listens).await {
                Ok(()) => {
                    let ids: Vec<QueueId> = batch.iter().map(|item| item.id).collect();
                    self.store.mark_submitted(&ids)?;
                    report.submitted += ids.len() as u32;
                }
                Err(error)
                    if batch.len() > 1
                        && error.retry_class() == ListenBrainzRetryClass::Permanent =>
                {
                    for (item, listen) in batch.iter().zip(&listens) {
                        let result = self
                            .listenbrainz
                            .submit_listens(token, std::slice::from_ref(listen))
                            .await;
                        if !self.record_listenbrainz_result(&[item], result, now, report)? {
                            return Ok(());
                        }
                    }
                }
                Err(error) => {
                    let items: Vec<&QueueItem> = batch.iter().collect();
                    self.record_listenbrainz_result(&items, Err(error), now, report)?;
                    return Ok(());
                }
            }
        }
    }

    /// Applies one ListenBrainz response to its deliveries. Returns whether
    /// the flush can carry on; a request-level failure stops it, as for
    /// Last.fm. An invalid token is forgotten and reported to the caller.
    fn record_listenbrainz_result(
        &self,
        items: &[&QueueItem],
        result: Result<(), ListenBrainzError>,
        now: SystemTime,
        report: &mut FlushReport,
    ) -> Result<bool, ScrovaError> {
        let ids: Vec<QueueId> = items.iter().map(|item| item.id).collect();
        let error = match result {
            Ok(()) => {
                self.store.mark_submitted(&ids)?;
                report.submitted += ids.len() as u32;
                return Ok(true);
            }
            Err(error) => error,
        };
        let message = error.to_string();
        let attempts = items.iter().map(|item| item.attempts).max().unwrap_or(0);
        let retry_at = |floor: Duration| now + scrova_storage::backoff(attempts + 1).max(floor);
        match error.retry_class() {
            ListenBrainzRetryClass::Retry => {
                self.store
                    .mark_retry(&ids, retry_at(Duration::ZERO), &message)?;
                report.retry_scheduled += ids.len() as u32;
                Ok(false)
            }
            ListenBrainzRetryClass::RetryAfterBackoff => {
                self.store
                    .mark_retry(&ids, retry_at(RATE_LIMIT_BACKOFF), &message)?;
                report.retry_scheduled += ids.len() as u32;
                Ok(false)
            }
            ListenBrainzRetryClass::Reauthenticate => {
                self.store.mark_retry(&ids, now, &message)?;
                self.set_listenbrainz_token(None);
                Err(ScrovaError::ListenBrainzTokenInvalid)
            }
            ListenBrainzRetryClass::Permanent => {
                self.store.mark_failed(&ids, &message)?;
                report.failed += ids.len() as u32;
                Ok(true)
            }
        }
    }

    /// Services a new play is queued for: each connected one. With none
    /// connected, plays still wait for Last.fm so the time before the first
    /// sign-in is not lost.
    fn destinations(&self) -> Vec<&'static str> {
        let mut destinations = Vec::with_capacity(2);
        if lock(&self.session_key).is_some() {
            destinations.push(LASTFM_DESTINATION);
        }
        if lock(&self.listenbrainz_token).is_some() {
            destinations.push(LISTENBRAINZ_DESTINATION);
        }
        if destinations.is_empty() {
            destinations.push(LASTFM_DESTINATION);
        }
        destinations
    }

    fn forget_token_if_invalid<T>(
        &self,
        result: Result<T, ListenBrainzError>,
    ) -> Result<T, ListenBrainzError> {
        if let Err(error) = &result
            && error.retry_class() == ListenBrainzRetryClass::Reauthenticate
        {
            self.set_listenbrainz_token(None);
        }
        result
    }
}

impl Scrova {
    fn with_parts(
        store: Store,
        lastfm: LastfmClient,
        listenbrainz: ListenBrainzClient,
    ) -> Result<Arc<Self>, ScrovaError> {
        // A previous process may have died mid-request; see Store::recover_in_flight.
        store.recover_in_flight()?;
        Ok(Arc::new(Self {
            engine: Mutex::new(ScrobbleEngine::new(EngineConfig::default())),
            store,
            lastfm,
            listenbrainz,
            session_key: Mutex::new(None),
            listenbrainz_token: Mutex::new(None),
            flush_lock: tokio::sync::Mutex::new(()),
        }))
    }

    /// A copy, so duplicate checks never hold the engine lock while they query the store.
    fn engine_config(&self) -> EngineConfig {
        lock(&self.engine).config().clone()
    }

    /// The engine forgets its sessions when the app restarts. Joining the same
    /// play again midway credits the playhead and would scrobble it a second
    /// time; its estimated start lands next to the first one.
    fn already_scrobbled(&self, scrobble: &Scrobble) -> Result<bool, ScrovaError> {
        // A start estimated after a pause lands later by the time spent
        // paused, so look back a whole threshold. A real second play cannot
        // start that soon after the first: the first had to be listened to
        // for at least the threshold before it was scrobbled.
        let threshold =
            scrobble_threshold(scrobble.track.duration, &self.engine_config()).unwrap_or_default();
        let from = scrobble.started_at - threshold.max(RESTART_DUPLICATE_WINDOW);
        let to = scrobble.started_at + RESTART_DUPLICATE_WINDOW;
        let track = &scrobble.track;
        let starts = match track.source_track_id.as_deref() {
            Some(track_id) => self.store.existing_scrobble_starts(track_id, from, to)?,
            None => self.store.existing_scrobble_starts_by_metadata(
                &track.title,
                &track.artist,
                from,
                to,
            )?,
        };
        Ok(!starts.is_empty())
    }

    fn forget_session_if_invalid<T>(
        &self,
        result: Result<T, LastfmError>,
    ) -> Result<T, LastfmError> {
        if let Err(error) = &result
            && error.retry_class() == RetryClass::Reauthenticate
        {
            self.set_session_key(None);
        }
        result
    }

    fn record_outcomes(
        &self,
        batch: &[QueueItem],
        outcomes: Vec<ScrobbleOutcome>,
        report: &mut FlushReport,
    ) -> Result<(), ScrovaError> {
        let mut accepted = Vec::new();
        for (item, outcome) in batch.iter().zip(outcomes) {
            match outcome {
                ScrobbleOutcome::Accepted { .. } => accepted.push(item.id),
                ScrobbleOutcome::Ignored { code, message } => {
                    self.store.mark_ignored(item.id, code.into(), &message)?;
                    report.ignored += 1;
                }
            }
        }
        self.store.mark_submitted(&accepted)?;
        report.submitted += accepted.len() as u32;
        Ok(())
    }
}

fn library_state(item: &LibraryItem) -> Option<(String, LibraryState)> {
    let track_id = item.track.source_track_id.as_ref()?;
    if track_id.is_empty() {
        return None;
    }
    Some((
        track_id.clone(),
        LibraryState {
            play_count: item.play_count,
            last_played_at: item.last_played_at,
        },
    ))
}

fn has_known_play(existing: &[KnownPlay], scrobble: &Scrobble, config: &EngineConfig) -> bool {
    let key = recent_played_key(&scrobble.track);
    let threshold = scrobble_threshold(scrobble.track.duration, config).unwrap_or_default();
    let before = threshold.max(RESTART_DUPLICATE_WINDOW);
    let Some(from) = scrobble.started_at.checked_sub(before) else {
        return false;
    };
    let Some(to) = scrobble.started_at.checked_add(RESTART_DUPLICATE_WINDOW) else {
        return false;
    };

    existing
        .iter()
        .any(|known| known.key == key && known.started_at >= from && known.started_at <= to)
}

/// Broad range of existing scrobbles that could affect this item.
///
/// It covers both the tolerance matching around every candidate and the exact
/// `(old.last_played_at - duration, last_played_at]` window used by the count
/// rule, so storage can return one list for the planner.
fn recovery_query_range(
    item: &LibraryItem,
    previous: Option<&LibraryState>,
    baseline_scanned_at: SystemTime,
    config: &RecoveryConfig,
) -> Option<(SystemTime, SystemTime)> {
    let duration = item.track.duration.filter(|duration| !duration.is_zero())?;
    let last_played_at = item.last_played_at?;
    let latest_start = last_played_at.checked_sub(duration)?;

    if config.max_scrobbles == 0 {
        return None;
    }

    let plays = match previous {
        None => {
            if last_played_at <= baseline_scanned_at {
                return None;
            }
            1
        }
        Some(old) => {
            if item.play_count <= old.play_count {
                return None;
            }
            if old
                .last_played_at
                .is_some_and(|old_last| last_played_at <= old_last)
            {
                return None;
            }
            let delta = item.play_count - old.play_count;
            usize::try_from(delta)
                .unwrap_or(usize::MAX)
                .min(config.max_scrobbles)
        }
    };
    if plays == 0 {
        return None;
    }

    let span = duration.checked_mul(u32::try_from(plays - 1).ok()?)?;
    let earliest_start = latest_start.checked_sub(span)?;
    let tolerance = std::cmp::max(duration / 2, Duration::from_secs(30));

    let mut from = earliest_start.checked_sub(tolerance)?;
    if let Some(old_last) = previous.and_then(|state| state.last_played_at)
        && let Some(count_from) = old_last.checked_sub(duration)
        && count_from < from
    {
        from = count_from;
    }

    Some((from, last_played_at.checked_add(tolerance)?))
}

fn max_attempts(batch: &[QueueItem]) -> u32 {
    batch.iter().map(|item| item.attempts).max().unwrap_or(0)
}

/// A panic while holding one of these locks cannot leave the guarded value
/// half-updated in a way that matters more than losing the whole app state.
fn lock<T>(mutex: &Mutex<T>) -> std::sync::MutexGuard<'_, T> {
    mutex
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

#[uniffi::export]
pub fn core_version() -> String {
    env!("CARGO_PKG_VERSION").to_owned()
}

#[cfg(test)]
mod tests;
