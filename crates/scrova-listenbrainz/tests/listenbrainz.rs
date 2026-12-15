use std::time::{Duration, UNIX_EPOCH};

use scrova_listenbrainz::{Listen, ListenBrainzClient, ListenBrainzError, PlayingNow, RetryClass};
use serde_json::json;
use wiremock::matchers::{body_partial_json, header, method, path};
use wiremock::{Mock, MockServer, ResponseTemplate};

fn listen(seconds: u64) -> Listen {
    Listen {
        artist: "Artist".to_owned(),
        track: "Track".to_owned(),
        release: Some("Album".to_owned()),
        duration: Some(Duration::from_secs(200)),
        listened_at: UNIX_EPOCH + Duration::from_secs(seconds),
    }
}

#[tokio::test]
async fn validate_token_returns_the_user_name() {
    let server = MockServer::start().await;
    Mock::given(method("GET"))
        .and(path("/1/validate-token"))
        .and(header("Authorization", "Token secret"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "code": 200, "message": "Token valid.", "valid": true, "user_name": "alice"
        })))
        .mount(&server)
        .await;

    let client = ListenBrainzClient::with_base_url(server.uri());
    assert_eq!(
        client.validate_token(" secret\n").await.unwrap().as_deref(),
        Some("alice")
    );
}

#[tokio::test]
async fn validate_token_reports_an_invalid_token_as_none() {
    let server = MockServer::start().await;
    Mock::given(path("/1/validate-token"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "code": 200, "message": "Token invalid.", "valid": false
        })))
        .mount(&server)
        .await;

    let client = ListenBrainzClient::with_base_url(server.uri());
    assert_eq!(client.validate_token("wrong").await.unwrap(), None);
}

#[tokio::test]
async fn one_listen_is_submitted_as_single() {
    let server = MockServer::start().await;
    Mock::given(method("POST"))
        .and(path("/1/submit-listens"))
        .and(header("Authorization", "Token secret"))
        .and(body_partial_json(json!({
            "listen_type": "single",
            "payload": [{
                "listened_at": 1_700_000_000,
                "track_metadata": {
                    "artist_name": "Artist",
                    "track_name": "Track",
                    "release_name": "Album",
                    "additional_info": {
                        "duration_ms": 200_000,
                        "submission_client": "Scrova"
                    }
                }
            }]
        })))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({"status": "ok"})))
        .expect(1)
        .mount(&server)
        .await;

    let client = ListenBrainzClient::with_base_url(server.uri());
    client
        .submit_listens("secret", &[listen(1_700_000_000)])
        .await
        .unwrap();
}

#[tokio::test]
async fn several_listens_are_submitted_as_import() {
    let server = MockServer::start().await;
    Mock::given(path("/1/submit-listens"))
        .and(body_partial_json(json!({"listen_type": "import"})))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({"status": "ok"})))
        .expect(1)
        .mount(&server)
        .await;

    let client = ListenBrainzClient::with_base_url(server.uri());
    client
        .submit_listens("secret", &[listen(1), listen(2)])
        .await
        .unwrap();
}

#[tokio::test]
async fn playing_now_has_no_timestamp() {
    let server = MockServer::start().await;
    Mock::given(path("/1/submit-listens"))
        .and(body_partial_json(json!({"listen_type": "playing_now"})))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({"status": "ok"})))
        .expect(1)
        .mount(&server)
        .await;

    let client = ListenBrainzClient::with_base_url(server.uri());
    client
        .playing_now(
            "secret",
            &PlayingNow {
                artist: "Artist".to_owned(),
                track: "Track".to_owned(),
                release: None,
                duration: None,
            },
        )
        .await
        .unwrap();

    let requests = server.received_requests().await.unwrap();
    let body: serde_json::Value = serde_json::from_slice(&requests[0].body).unwrap();
    assert!(body["payload"][0].get("listened_at").is_none());
}

#[tokio::test]
async fn errors_are_classified_for_the_queue() {
    let server = MockServer::start().await;
    for (status, token) in [(401, "revoked"), (429, "busy"), (400, "bad"), (503, "down")] {
        Mock::given(path("/1/submit-listens"))
            .and(header("Authorization", format!("Token {token}").as_str()))
            .respond_with(
                ResponseTemplate::new(status)
                    .set_body_json(json!({"code": status, "error": "nope"})),
            )
            .mount(&server)
            .await;
    }

    let client = ListenBrainzClient::with_base_url(server.uri());
    let class = |token: &'static str| {
        let client = client.clone();
        async move {
            client
                .submit_listens(token, &[listen(1)])
                .await
                .unwrap_err()
                .retry_class()
        }
    };
    assert_eq!(class("revoked").await, RetryClass::Reauthenticate);
    assert_eq!(class("busy").await, RetryClass::RetryAfterBackoff);
    assert_eq!(class("bad").await, RetryClass::Permanent);
    assert_eq!(class("down").await, RetryClass::Retry);
}

#[tokio::test]
async fn error_messages_come_from_the_json_body() {
    let server = MockServer::start().await;
    Mock::given(path("/1/submit-listens"))
        .respond_with(
            ResponseTemplate::new(400).set_body_json(json!({"code": 400, "error": "bad listen"})),
        )
        .mount(&server)
        .await;

    let client = ListenBrainzClient::with_base_url(server.uri());
    match client.submit_listens("t", &[listen(1)]).await {
        Err(ListenBrainzError::Http { status, message }) => {
            assert_eq!(status, 400);
            assert_eq!(message, "bad listen");
        }
        other => panic!("unexpected {other:?}"),
    }
}

#[tokio::test]
async fn blank_metadata_is_rejected_before_sending() {
    let client = ListenBrainzClient::with_base_url("http://127.0.0.1:9");
    let mut blank = listen(1);
    blank.artist = " ".to_owned();
    let error = client.submit_listens("t", &[blank]).await.unwrap_err();
    assert_eq!(error.retry_class(), RetryClass::Permanent);
}
