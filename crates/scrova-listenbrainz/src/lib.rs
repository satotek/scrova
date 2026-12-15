//! ListenBrainz submission client.
//!
//! ListenBrainz authenticates every call with the user's personal token from
//! <https://listenbrainz.org/settings/>. Its OAuth scopes do not cover
//! submitting listens, so there is no app key or browser flow to manage here.
//!
//! The crate keeps its own wire types, like `scrova-lastfm`, so the engine's
//! model never has to match a JSON shape.

use std::time::{Duration, SystemTime, UNIX_EPOCH};

use reqwest::{Client, RequestBuilder, Response, StatusCode};
use serde::{Deserialize, Serialize};
use thiserror::Error;

/// ListenBrainz production API root.
pub const DEFAULT_BASE_URL: &str = "https://api.listenbrainz.org";

/// ListenBrainz accepts up to 1000 listens per request; smaller batches keep a
/// single rejected listen from holding back a large part of the queue.
pub const MAX_LISTENS_PER_REQUEST: usize = 100;

const BODY_SNIPPET_CHARS: usize = 200;

pub type Result<T> = std::result::Result<T, ListenBrainzError>;

#[derive(Debug, Error)]
pub enum ListenBrainzError {
    /// ListenBrainz answered with an error status. `message` is its `error`
    /// field when the body was JSON, otherwise a snippet of the body.
    #[error("ListenBrainz HTTP {status}: {message}")]
    Http { status: u16, message: String },

    #[error("transport error: {0}")]
    Transport(#[from] reqwest::Error),

    #[error("decode error: {0}")]
    Decode(String),

    #[error("invalid input: {0}")]
    InvalidInput(String),
}

/// How a caller should react to a failed request.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum RetryClass {
    Retry,
    RetryAfterBackoff,
    /// The token was revoked or mistyped; ask the user for a new one.
    Reauthenticate,
    /// The request itself is wrong (for example a listen ListenBrainz cannot
    /// accept). Sending it again will fail the same way.
    Permanent,
}

impl ListenBrainzError {
    #[must_use]
    pub fn retry_class(&self) -> RetryClass {
        match self {
            Self::Transport(_) | Self::Decode(_) => RetryClass::Retry,
            Self::InvalidInput(_) => RetryClass::Permanent,
            Self::Http { status, .. } => match status {
                401 => RetryClass::Reauthenticate,
                429 => RetryClass::RetryAfterBackoff,
                408 | 500..=599 => RetryClass::Retry,
                _ => RetryClass::Permanent,
            },
        }
    }
}

/// One listen to submit.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Listen {
    pub artist: String,
    pub track: String,
    pub release: Option<String>,
    pub duration: Option<Duration>,
    pub listened_at: SystemTime,
}

/// The track for a `playing_now` update; ListenBrainz takes no timestamp.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PlayingNow {
    pub artist: String,
    pub track: String,
    pub release: Option<String>,
    pub duration: Option<Duration>,
}

#[derive(Clone, Debug)]
pub struct ListenBrainzClient {
    http: Client,
    base_url: String,
    client_version: String,
}

impl Default for ListenBrainzClient {
    fn default() -> Self {
        Self::new()
    }
}

impl ListenBrainzClient {
    #[must_use]
    pub fn new() -> Self {
        Self::with_base_url(DEFAULT_BASE_URL)
    }

    /// `base_url` is the API root without `/1`, for example a mock server.
    #[must_use]
    pub fn with_base_url(base_url: impl AsRef<str>) -> Self {
        let builder = Client::builder()
            .user_agent(concat!("scrova-listenbrainz/", env!("CARGO_PKG_VERSION")))
            .timeout(Duration::from_secs(30));

        #[cfg(target_os = "android")]
        let builder = builder.tls_certs_only(webpki_root_certs::TLS_SERVER_ROOT_CERTS.iter().map(
            |certificate| {
                reqwest::Certificate::from_der(certificate.as_ref())
                    .expect("bundled Mozilla root must be valid DER")
            },
        ));

        Self {
            http: builder
                .build()
                .expect("reqwest client configuration should be valid"),
            base_url: base_url.as_ref().trim_end_matches('/').to_owned(),
            client_version: env!("CARGO_PKG_VERSION").to_owned(),
        }
    }

    /// Returns the user name the token belongs to, or `None` when ListenBrainz
    /// says the token is not valid.
    pub async fn validate_token(&self, token: &str) -> Result<Option<String>> {
        let token = checked_token(token)?;
        let response = self
            .authorized(self.http.get(self.url("/1/validate-token")), token)
            .send()
            .await?;
        if response.status() == StatusCode::UNAUTHORIZED {
            return Ok(None);
        }
        let body: ValidateTokenResponse = decode(response).await?;
        Ok(match (body.valid, body.user_name) {
            (true, Some(name)) if !name.is_empty() => Some(name),
            _ => None,
        })
    }

    /// Submits finished listens. One listen goes out as `single`, more as
    /// `import`, which is what ListenBrainz asks of clients sending a backlog.
    pub async fn submit_listens(&self, token: &str, listens: &[Listen]) -> Result<()> {
        if listens.is_empty() {
            return Ok(());
        }
        if listens.len() > MAX_LISTENS_PER_REQUEST {
            return Err(ListenBrainzError::InvalidInput(format!(
                "at most {MAX_LISTENS_PER_REQUEST} listens per request"
            )));
        }
        let payload = listens
            .iter()
            .map(|listen| {
                let listened_at = listen
                    .listened_at
                    .duration_since(UNIX_EPOCH)
                    .map_err(|_| {
                        ListenBrainzError::InvalidInput("listen predates the Unix epoch".to_owned())
                    })?
                    .as_secs();
                Ok(ListenPayload {
                    listened_at: Some(listened_at),
                    track_metadata: self.metadata(
                        &listen.artist,
                        &listen.track,
                        listen.release.as_deref(),
                        listen.duration,
                    )?,
                })
            })
            .collect::<Result<Vec<_>>>()?;
        let listen_type = if payload.len() == 1 {
            "single"
        } else {
            "import"
        };
        self.submit(token, listen_type, payload).await
    }

    /// Best effort, like Last.fm's now playing: ListenBrainz keeps it only
    /// for the track's duration and nothing depends on it arriving.
    pub async fn playing_now(&self, token: &str, track: &PlayingNow) -> Result<()> {
        let payload = vec![ListenPayload {
            listened_at: None,
            track_metadata: self.metadata(
                &track.artist,
                &track.track,
                track.release.as_deref(),
                track.duration,
            )?,
        }];
        self.submit(token, "playing_now", payload).await
    }

    async fn submit(
        &self,
        token: &str,
        listen_type: &'static str,
        payload: Vec<ListenPayload<'_>>,
    ) -> Result<()> {
        let token = checked_token(token)?;
        let response = self
            .authorized(self.http.post(self.url("/1/submit-listens")), token)
            .json(&SubmitRequest {
                listen_type,
                payload,
            })
            .send()
            .await?;
        let _: serde_json::Value = decode(response).await?;
        Ok(())
    }

    fn metadata<'a>(
        &'a self,
        artist: &'a str,
        track: &'a str,
        release: Option<&'a str>,
        duration: Option<Duration>,
    ) -> Result<TrackMetadata<'a>> {
        if artist.trim().is_empty() || track.trim().is_empty() {
            return Err(ListenBrainzError::InvalidInput(
                "artist and track are required".to_owned(),
            ));
        }
        Ok(TrackMetadata {
            artist_name: artist,
            track_name: track,
            release_name: release.filter(|release| !release.trim().is_empty()),
            additional_info: AdditionalInfo {
                duration_ms: duration
                    .filter(|duration| !duration.is_zero())
                    .and_then(|duration| u64::try_from(duration.as_millis()).ok()),
                submission_client: "Scrova",
                submission_client_version: &self.client_version,
            },
        })
    }

    fn url(&self, path: &str) -> String {
        format!("{}{path}", self.base_url)
    }

    fn authorized(&self, request: RequestBuilder, token: &str) -> RequestBuilder {
        request.header("Authorization", format!("Token {token}"))
    }
}

fn checked_token(token: &str) -> Result<&str> {
    let token = token.trim();
    if token.is_empty() {
        return Err(ListenBrainzError::InvalidInput("token is empty".to_owned()));
    }
    Ok(token)
}

async fn decode<T: for<'de> Deserialize<'de>>(response: Response) -> Result<T> {
    let status = response.status();
    let body = response.text().await?;
    if !status.is_success() {
        let message = serde_json::from_str::<ErrorResponse>(&body)
            .ok()
            .and_then(|error| error.error)
            .unwrap_or_else(|| body.chars().take(BODY_SNIPPET_CHARS).collect());
        return Err(ListenBrainzError::Http {
            status: status.as_u16(),
            message,
        });
    }
    serde_json::from_str(&body).map_err(|error| ListenBrainzError::Decode(error.to_string()))
}

#[derive(Serialize)]
struct SubmitRequest<'a> {
    listen_type: &'static str,
    payload: Vec<ListenPayload<'a>>,
}

#[derive(Serialize)]
struct ListenPayload<'a> {
    #[serde(skip_serializing_if = "Option::is_none")]
    listened_at: Option<u64>,
    track_metadata: TrackMetadata<'a>,
}

#[derive(Serialize)]
struct TrackMetadata<'a> {
    artist_name: &'a str,
    track_name: &'a str,
    #[serde(skip_serializing_if = "Option::is_none")]
    release_name: Option<&'a str>,
    additional_info: AdditionalInfo<'a>,
}

#[derive(Serialize)]
struct AdditionalInfo<'a> {
    #[serde(skip_serializing_if = "Option::is_none")]
    duration_ms: Option<u64>,
    submission_client: &'static str,
    submission_client_version: &'a str,
}

#[derive(Deserialize)]
struct ValidateTokenResponse {
    #[serde(default)]
    valid: bool,
    user_name: Option<String>,
}

#[derive(Deserialize)]
struct ErrorResponse {
    error: Option<String>,
}
