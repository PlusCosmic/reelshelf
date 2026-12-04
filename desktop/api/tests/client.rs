//! The client against a local mock server: the headers it sends, how each status maps, and the token poll's codes.

use chrono::{TimeZone, Utc};
use reelshelf_api::*;
use reqwest::StatusCode;
use serde_json::json;
use uuid::Uuid;
use wiremock::matchers::{body_json, header, method, path, query_param};
use wiremock::{Mock, MockServer, Request, ResponseTemplate};

const VERSION: &str = "1.2.3";
const TOKEN: &str = "rsd_test-token";

fn client(server: &MockServer) -> ApiClient {
    ApiClient::new(&server.uri(), VERSION).unwrap()
}

fn signed_in(server: &MockServer) -> ApiClient {
    let client = client(server);
    client.set_token(Some(TOKEN.to_owned()));
    client
}

fn monitor(server: &MockServer) -> ApiClient {
    let client = ApiClient::for_app(reqwest::Client::new(), ClientApp::Monitor, &server.uri(), VERSION);
    client.set_token(Some(TOKEN.to_owned()));
    client
}

fn plan_json() -> serde_json::Value {
    json!({
        "tier": "free", "clip_count": 3, "clip_limit": null, "new_clips_last30_days": 3, "new_clip_limit": null,
        "max_clip_seconds": 900, "storage_used_bytes": 1024, "has_transcripts": false, "billing_enabled": true,
        "can_manage_billing": false, "subscription": null, "clips_over_limit": 0, "over_limit_deletes_at": null,
        "free_clip_limit": null, "over_limit_grace_days": 14, "can_change_plan": false, "granted_tier": null,
        "used_seconds": 180, "limit_seconds": 6000, "new_seconds_last30_days": 180, "new_seconds_limit": 12000,
        "min_billable_clip_seconds": 10, "seconds_over_limit": 0, "free_limit_seconds": 6000,
        "unknown_future_field": true
    })
}

fn problem(title: &str, detail: &str) -> serde_json::Value {
    json!({ "type": null, "title": title, "status": 0, "detail": detail, "instance": "/api" })
}

fn device_auth_json() -> serde_json::Value {
    json!({
        "device_code": "dc", "user_code": "BCDFGHJK", "verification_uri": "https://reelshelf.app/device",
        "verification_uri_complete": "https://reelshelf.app/device?code=BCDF-GHJK", "interval": 5, "expires_in": 600
    })
}

#[tokio::test]
async fn auth_and_client_headers_follow_token_lifecycle_and_app_identity() {
    let server = MockServer::start().await;
    Mock::given(method("GET"))
        .and(path("/api/me/plan"))
        .and(header("authorization", format!("Bearer {TOKEN}").as_str()))
        .and(header(CLIENT_HEADER, "uploader/1.2.3"))
        .respond_with(ResponseTemplate::new(200).set_body_json(plan_json()))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("POST"))
        .and(path("/api/devices/authorize"))
        .and(header(CLIENT_HEADER, "uploader/1.2.3"))
        .and(body_json(json!({ "device_name": "Desk PC" })))
        .respond_with(ResponseTemplate::new(200).set_body_json(device_auth_json()))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("POST"))
        .and(path("/api/devices/authorize"))
        .and(header(CLIENT_HEADER, "monitor/1.2.3"))
        .and(body_json(json!({ "device_name": "Studio Mac", "client": "monitor" })))
        .respond_with(ResponseTemplate::new(200).set_body_json(device_auth_json()))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/games/categories"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!([])))
        .expect(2)
        .mount(&server)
        .await;

    // Unsigned uploader sends client header without authorization.
    let uploader = client(&server);
    let started = uploader.authorize_device("Desk PC").await.unwrap();
    assert_eq!(started.user_code, "BCDFGHJK");
    assert_eq!(started.interval, 5);

    // Setting a token sends Bearer auth, while Debug never leaks the secret.
    uploader.set_token(Some(TOKEN.to_owned()));
    assert!(!format!("{uploader:?}").contains(TOKEN));
    assert!(format!("{uploader:?}").contains("signed_in: true"));
    uploader.plan().await.unwrap();

    // Clearing via None or an empty string stops sending Authorization.
    uploader.set_token(None);
    assert!(uploader.game_categories().await.unwrap().is_empty());

    uploader.set_token(Some(String::new()));
    assert_eq!(uploader.token(), None);
    assert!(uploader.game_categories().await.unwrap().is_empty());

    // Monitor identifies itself in both the client header and authorize payload.
    let monitor_client = ApiClient::for_app(reqwest::Client::new(), ClientApp::Monitor, &server.uri(), VERSION);
    monitor_client.authorize_device("Studio Mac").await.unwrap();

    let requests = server.received_requests().await.unwrap();
    assert_eq!(requests.len(), 5);
    assert!(requests[0].headers.get("authorization").is_none());
    assert!(requests[1].headers.get("authorization").is_some());
    assert!(requests[2].headers.get("authorization").is_none());
    assert!(requests[3].headers.get("authorization").is_none());
    assert!(requests[4].headers.get("authorization").is_none());
}

#[tokio::test]
async fn uploader_reads_plan_and_books_ignoring_extra_fields() {
    let server = MockServer::start().await;
    let id = Uuid::new_v4();
    Mock::given(method("GET"))
        .and(path("/api/me/plan"))
        .respond_with(ResponseTemplate::new(200).set_body_json(plan_json()))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/games/categories"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!([{
            "id": id, "name": "Apex Legends", "slug": "apex-legends", "cover_url": null, "key_art_url": null,
            "game_logo_url": null, "is_custom": false, "cloth_color": "#336699", "extra": "ignored"
        }])))
        .expect(1)
        .mount(&server)
        .await;

    let client = signed_in(&server);
    let plan = client.plan().await.unwrap();
    assert_eq!(plan.max_clip_seconds, Some(900));
    assert_eq!(plan.limit_seconds, Some(6000));
    assert_eq!(plan.subscription, None);

    let books = client.game_categories().await.unwrap();
    assert_eq!(books.len(), 1);
    assert_eq!(books[0].id, id);
    assert_eq!(books[0].cloth_color.as_deref(), Some("#336699"));
}

#[tokio::test]
async fn create_video_sends_optional_query_params_and_maps_conflict() {
    let server = MockServer::start().await;
    let category = Uuid::new_v4();
    let conflict_category = Uuid::new_v4();
    let clip = Uuid::new_v4();
    Mock::given(method("POST"))
        .and(path(format!("/api/clips/categories/{category}/videos")))
        .and(query_param("videoTitle", "Clutch win"))
        .and(query_param("fileSize", "12345"))
        .and(query_param("createdAt", "2026-11-08T12:30:00Z"))
        .and(query_param("md5Hash", "abc123"))
        .and(query_param("durationSeconds", "45.5"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "clip_id": clip, "video_id": clip,
            "upload": {
                "protocol": "s3-multipart", "endpoint": format!("/api/clips/videos/{clip}/upload"),
                "headers": {}, "metadata": {}, "expires_at": "2026-11-09T12:30:00Z",
                "multipart": { "upload_id": "up-1", "part_size": 8388608, "part_count": 2 }
            }
        })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("POST"))
        .and(path(format!("/api/clips/categories/{conflict_category}/videos")))
        .respond_with(ResponseTemplate::new(409).set_body_json("A video with this MD5 hash already exists"))
        .expect(1)
        .mount(&server)
        .await;

    let client = signed_in(&server);
    let created = client
        .create_video(
            category,
            &CreateVideoQuery {
                video_title: "Clutch win".into(),
                file_size: 12345,
                created_at: Some(Utc.with_ymd_and_hms(2026, 11, 8, 12, 30, 0).unwrap()),
                md5_hash: Some("abc123".into()),
                duration_seconds: Some(45.5),
            },
        )
        .await
        .unwrap();
    assert_eq!(created.clip_id, clip);
    assert_eq!(created.upload.protocol, UploadTarget::S3_MULTIPART);
    assert_eq!(created.upload.multipart.unwrap().part_count, 2);

    let error = client
        .create_video(
            conflict_category,
            &CreateVideoQuery {
                video_title: "Clip".into(),
                file_size: 1,
                created_at: None,
                md5_hash: None,
                duration_seconds: None,
            },
        )
        .await
        .unwrap_err();
    let ApiError::Conflict(problem) = error else {
        panic!("{error:?}")
    };
    assert_eq!(problem.message(), Some("A video with this MD5 hash already exists"));

    let requests = server.received_requests().await.unwrap();
    assert_eq!(requests[1].url.query(), Some("videoTitle=Clip&fileSize=1"));
}

#[tokio::test]
async fn multipart_upload_flow_and_unknown_status_fallback() {
    let server = MockServer::start().await;
    let clip = Uuid::new_v4();
    let future_clip = Uuid::new_v4();
    let base = format!("/api/clips/videos/{clip}/upload");
    Mock::given(method("POST"))
        .and(path(format!("{base}/parts")))
        .and(body_json(json!({ "upload_id": "up-1", "part_numbers": [1, 2] })))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "parts": [{ "part_number": 1, "url": "https://r2/1" }, { "part_number": 2, "url": "https://r2/2" }],
            "expires_at": "2026-11-08T13:00:00Z"
        })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path(format!("{base}/parts")))
        .and(query_param("uploadId", "up-1"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "parts": [{ "part_number": 1, "etag": "\"e1\"", "size": 8388608 }]
        })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("POST"))
        .and(path(format!("{base}/complete")))
        .and(body_json(json!({
            "upload_id": "up-1",
            "parts": [{ "part_number": 1, "etag": "\"e1\"" }, { "part_number": 2, "etag": "\"e2\"" }]
        })))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({ "clip_id": clip, "status": "uploaded" })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("POST"))
        .and(path(format!("/api/clips/videos/{future_clip}/upload/complete")))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({ "clip_id": future_clip, "status": "queued" })))
        .expect(1)
        .mount(&server)
        .await;

    let client = signed_in(&server);
    let urls = client
        .presign_parts(
            clip,
            &PresignUploadPartsRequest {
                upload_id: "up-1".into(),
                part_numbers: vec![1, 2],
            },
        )
        .await
        .unwrap();
    assert_eq!(urls.parts[1].url, "https://r2/2");

    let held = client.list_parts(clip, "up-1").await.unwrap();
    assert_eq!(held.parts[0].etag, "\"e1\"");

    let completed = client
        .complete_upload(
            clip,
            &CompleteUploadRequest {
                upload_id: "up-1".into(),
                parts: vec![
                    CompletedUploadPart {
                        part_number: 1,
                        etag: "\"e1\"".into(),
                    },
                    CompletedUploadPart {
                        part_number: 2,
                        etag: "\"e2\"".into(),
                    },
                ],
            },
        )
        .await
        .unwrap();
    assert_eq!(completed.status, ClipVideoStatus::Uploaded);

    let unknown = client
        .complete_upload(
            future_clip,
            &CompleteUploadRequest {
                upload_id: "u".into(),
                parts: vec![],
            },
        )
        .await
        .unwrap();
    assert_eq!(unknown.status, ClipVideoStatus::Unknown);
}

#[tokio::test]
async fn delete_clip_and_sign_out_handle_empty_bodies_and_forbidden() {
    let server = MockServer::start().await;
    let allowed = Uuid::new_v4();
    let forbidden = Uuid::new_v4();
    Mock::given(method("DELETE"))
        .and(path(format!("/api/clips/videos/{allowed}")))
        .respond_with(ResponseTemplate::new(200))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("DELETE"))
        .and(path(format!("/api/clips/videos/{forbidden}")))
        .respond_with(ResponseTemplate::new(403))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("DELETE"))
        .and(path("/api/devices/current"))
        .and(header("authorization", format!("Bearer {TOKEN}").as_str()))
        .respond_with(ResponseTemplate::new(204))
        .expect(1)
        .mount(&server)
        .await;

    let client = signed_in(&server);
    client.delete_clip(allowed).await.unwrap();
    client.sign_out_device().await.unwrap();

    let error = client.delete_clip(forbidden).await.unwrap_err();
    assert!(
        matches!(
            error,
            ApiError::Forbidden(Problem {
                title: None,
                detail: None
            })
        ),
        "{error:?}"
    );
    assert!(!error.is_transient());
}

#[tokio::test]
async fn auth_and_version_errors_distinguish_token_presence_and_body() {
    let server = MockServer::start().await;
    Mock::given(method("GET"))
        .and(path("/api/me/plan"))
        .respond_with(ResponseTemplate::new(401).set_body_json(json!(null)))
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/games/categories"))
        .respond_with(ResponseTemplate::new(426).set_body_json(json!({
            "error": "client_too_old", "minimum_version": "1.3"
        })))
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/me"))
        .respond_with(ResponseTemplate::new(426))
        .mount(&server)
        .await;

    let error = signed_in(&server).plan().await.unwrap_err();
    assert!(matches!(error, ApiError::SignedOut), "{error:?}");
    assert!(!error.is_transient());

    let error = client(&server).plan().await.unwrap_err();
    assert!(
        matches!(
            error,
            ApiError::Status {
                status: StatusCode::UNAUTHORIZED,
                ..
            }
        ),
        "{error:?}"
    );

    let error = signed_in(&server).game_categories().await.unwrap_err();
    let ApiError::UpdateRequired { minimum_version } = error else {
        panic!("{error:?}")
    };
    assert_eq!(minimum_version.as_deref(), Some("1.3"));

    // Even a request without a token or body maps 426 to UpdateRequired.
    let error = client(&server).me().await.unwrap_err();
    assert!(
        matches!(error, ApiError::UpdateRequired { minimum_version: None }),
        "{error:?}"
    );
    assert!(!error.is_transient());
}

#[tokio::test]
async fn http_problem_statuses_transience_and_decode_failures() {
    let server = MockServer::start().await;

    // Problem::message falls back from detail to title, or None when empty.
    assert_eq!(
        Problem {
            title: Some("Title".into()),
            detail: Some("Detail".into()),
        }
        .message(),
        Some("Detail")
    );
    assert_eq!(
        Problem {
            title: Some("Only Title".into()),
            detail: None,
        }
        .message(),
        Some("Only Title")
    );
    assert_eq!(Problem::default().message(), None);

    let mount_plan = |status: u16, body: serde_json::Value| {
        Mock::given(method("GET"))
            .and(path("/api/me/plan"))
            .respond_with(ResponseTemplate::new(status).set_body_json(body))
            .up_to_n_times(1)
    };

    // 403 plan-limit vs generic 403
    mount_plan(403, problem("Plan Limit Reached", "Your plan keeps 100 clips."))
        .mount(&server)
        .await;
    let err = signed_in(&server).plan().await.unwrap_err();
    let ApiError::Forbidden(p) = &err else {
        panic!("{err:?}")
    };
    assert!(p.is_plan_limit());
    assert_eq!(p.message(), Some("Your plan keeps 100 clips."));
    assert!(!err.is_transient());

    mount_plan(403, problem("Forbidden", "No.")).mount(&server).await;
    let err = signed_in(&server).plan().await.unwrap_err();
    let ApiError::Forbidden(p) = &err else {
        panic!("{err:?}")
    };
    assert!(!p.is_plan_limit());
    assert!(!err.is_transient());

    // 404, 422, 503
    mount_plan(404, problem("Resource Not Found", "Clip x was not found"))
        .mount(&server)
        .await;
    let err = signed_in(&server).plan().await.unwrap_err();
    assert!(matches!(err, ApiError::NotFound(_)) && !err.is_transient(), "{err:?}");

    mount_plan(
        422,
        problem("Unprocessable Content", "The clip is longer than 60 seconds"),
    )
    .mount(&server)
    .await;
    let err = signed_in(&server).plan().await.unwrap_err();
    let ApiError::Unprocessable(p) = &err else {
        panic!("{err:?}")
    };
    assert_eq!(p.message(), Some("The clip is longer than 60 seconds"));
    assert!(!err.is_transient());

    mount_plan(503, problem("Service Unavailable", "try again"))
        .mount(&server)
        .await;
    let err = signed_in(&server).plan().await.unwrap_err();
    assert!(matches!(err, ApiError::Unavailable(_)) && err.is_transient(), "{err:?}");

    // 500, 400 (plain JSON string), 429
    mount_plan(500, problem("An error occurred", "later"))
        .mount(&server)
        .await;
    let err = signed_in(&server).plan().await.unwrap_err();
    assert!(
        matches!(&err, ApiError::Status { status: StatusCode::INTERNAL_SERVER_ERROR, problem } if problem.title.as_deref() == Some("An error occurred")),
        "{err:?}"
    );
    assert!(err.is_transient());

    mount_plan(400, json!("Give the device a name")).mount(&server).await;
    let err = signed_in(&server).plan().await.unwrap_err();
    assert!(
        matches!(&err, ApiError::Status { status: StatusCode::BAD_REQUEST, problem } if problem.message() == Some("Give the device a name")),
        "{err:?}"
    );
    assert!(!err.is_transient());

    mount_plan(429, json!(null)).mount(&server).await;
    let err = signed_in(&server).plan().await.unwrap_err();
    assert!(err.is_transient(), "{err:?}");

    // 200 with unreadable JSON -> Decode (not transient)
    mount_plan(200, json!({ "tier": 3 })).mount(&server).await;
    let err = signed_in(&server).plan().await.unwrap_err();
    assert!(matches!(err, ApiError::Decode(_)) && !err.is_transient(), "{err:?}");

    // Ops endpoints keep flag-off (404) and permission-refused (403) apart.
    Mock::given(method("GET"))
        .and(path("/api/admin/ops/storage"))
        .respond_with(ResponseTemplate::new(404))
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/admin/ops/ai"))
        .respond_with(ResponseTemplate::new(403))
        .mount(&server)
        .await;
    let mon = monitor(&server);
    assert!(matches!(mon.ops_storage().await, Err(ApiError::NotFound(_))));
    assert!(matches!(mon.ops_ai().await, Err(ApiError::Forbidden(_))));
}

#[tokio::test]
async fn no_server_is_a_transient_network_error() {
    let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
    let uri = format!("http://{}", listener.local_addr().unwrap());
    drop(listener);

    let error = ApiClient::new(&uri, VERSION).unwrap().plan().await.unwrap_err();
    assert!(matches!(error, ApiError::Network(_)), "{error:?}");
    assert!(error.is_transient());
}

#[tokio::test]
async fn device_token_poll_handles_grant_rfc8628_codes_and_errors() {
    let server = MockServer::start().await;
    let mount_poll = |status: u16, body: serde_json::Value| {
        Mock::given(method("POST"))
            .and(path("/api/devices/token"))
            .and(body_json(json!({ "device_code": "dc" })))
            .respond_with(ResponseTemplate::new(status).set_body_json(body))
            .up_to_n_times(1)
    };
    let client = client(&server);

    // Granted token stays out of Debug.
    mount_poll(200, json!({ "access_token": TOKEN, "token_type": "Bearer" }))
        .mount(&server)
        .await;
    let DeviceTokenPoll::Granted(token) = client.poll_device_token("dc").await.unwrap() else {
        panic!("expected granted token");
    };
    assert_eq!(token.access_token, TOKEN);
    assert!(!format!("{token:?}").contains(TOKEN));

    // Every RFC 8628 code + unknown fallback.
    for (code, expected) in [
        ("authorization_pending", DeviceTokenErrorCode::AuthorizationPending),
        ("slow_down", DeviceTokenErrorCode::SlowDown),
        ("expired_token", DeviceTokenErrorCode::ExpiredToken),
        ("access_denied", DeviceTokenErrorCode::AccessDenied),
        ("invalid_grant", DeviceTokenErrorCode::Other("invalid_grant".into())),
    ] {
        mount_poll(400, json!({ "error": code })).mount(&server).await;
        let poll = client.poll_device_token("dc").await.unwrap();
        assert_eq!(poll, DeviceTokenPoll::Refused(expected), "{code}");
    }

    // Non-RFC errors: 426, non-object 400, transient 429.
    mount_poll(426, json!({ "error": "client_too_old", "minimum_version": "2.0" }))
        .mount(&server)
        .await;
    assert!(matches!(
        client.poll_device_token("dc").await,
        Err(ApiError::UpdateRequired { .. })
    ));

    mount_poll(400, json!("not an error object")).mount(&server).await;
    assert!(matches!(
        client.poll_device_token("dc").await,
        Err(ApiError::Status {
            status: StatusCode::BAD_REQUEST,
            ..
        })
    ));

    mount_poll(429, json!(null)).mount(&server).await;
    assert!(client.poll_device_token("dc").await.unwrap_err().is_transient());
}

#[tokio::test]
async fn put_part_sends_raw_bytes_without_auth_checks_etag_and_maps_storage_errors() {
    let server = MockServer::start().await;
    Mock::given(method("PUT"))
        .and(path("/bucket/uploads/clip"))
        .and(query_param("partNumber", "1"))
        .and(header("content-length", "5"))
        .respond_with(ResponseTemplate::new(200).insert_header("ETag", "\"abc\""))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("PUT"))
        .and(path("/unavailable"))
        .respond_with(ResponseTemplate::new(503))
        .mount(&server)
        .await;
    Mock::given(method("PUT"))
        .and(path("/forbidden"))
        .respond_with(ResponseTemplate::new(403))
        .mount(&server)
        .await;
    Mock::given(method("PUT"))
        .and(path("/no-etag"))
        .respond_with(ResponseTemplate::new(200))
        .mount(&server)
        .await;

    let client = signed_in(&server);
    let url = format!("{}/bucket/uploads/clip?partNumber=1&X-Amz-Signature=sig", server.uri());
    let etag = client.put_part(&url, b"hello".to_vec(), 5).await.unwrap();
    assert_eq!(etag, "\"abc\"");

    let request: &Request = &server.received_requests().await.unwrap()[0];
    assert!(request.headers.get("authorization").is_none());
    assert!(request.headers.get(CLIENT_HEADER).is_none());
    assert_eq!(request.body, b"hello");

    let unavailable = client
        .put_part(&format!("{}/unavailable", server.uri()), b"x".to_vec(), 1)
        .await
        .unwrap_err();
    assert!(matches!(
        unavailable,
        ApiError::Storage(StatusCode::SERVICE_UNAVAILABLE)
    ));
    assert!(unavailable.is_transient());

    let forbidden = client
        .put_part(&format!("{}/forbidden", server.uri()), b"x".to_vec(), 1)
        .await
        .unwrap_err();
    assert!(matches!(forbidden, ApiError::Storage(StatusCode::FORBIDDEN)));
    assert!(!forbidden.is_transient());

    let missing_etag = client
        .put_part(&format!("{}/no-etag", server.uri()), b"x".to_vec(), 1)
        .await
        .unwrap_err();
    assert!(matches!(missing_etag, ApiError::MissingEtag));
    assert!(!missing_etag.is_transient());
}

#[tokio::test]
async fn monitor_reads_me_features_and_ops_endpoints() {
    let server = MockServer::start().await;
    let me_id = Uuid::new_v4();
    let user_id = Uuid::new_v4();
    let run_id = Uuid::new_v4();
    let clip_id = Uuid::new_v4();

    Mock::given(method("GET"))
        .and(path("/api/me"))
        .and(header(CLIENT_HEADER, "monitor/1.2.3"))
        .and(header("authorization", format!("Bearer {TOKEN}").as_str()))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "id": me_id, "username": "grace", "global_name": "Grace", "avatar": null,
            "email": "grace@example.com", "suggested_email": null, "needs_onboarding": false,
            "needs_username": false, "can_set_username": true, "is_admin": true, "color_scheme": "dark"
        })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/me/features"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "enabled": ["ops-monitor", "paid-plans"]
        })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/admin/ops/storage"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "generated_at": "2026-11-12T09:00:00Z",
            "store": {
                "configured": true, "kind": "s3", "region": "eu-central-1",
                "endpoint_host": null, "bucket": "reelshelf-media", "media_base_url": "https://cdn.example.com"
            },
            "total": { "clips": 420, "bytes": 987654321, "binned_clips": 5, "binned_bytes": 12345 },
            "by_tier": [{ "tier": "pro", "accounts": 3, "clips": 300, "bytes": 700000000 }],
            "top_accounts": [{ "user_id": user_id, "username": "ada", "tier": "pro", "clips": 150, "bytes": 400000000 }],
            "exports": { "held": 1, "held_bytes": 500000, "pending": 0, "running": 0 }
        })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/admin/ops/transcoding"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "generated_at": "2026-11-12T09:00:00Z",
            "types": [{
                "name": "transcode", "pending": 3, "retrying": 1, "running": 2, "stale_running": 0,
                "oldest_pending_age_seconds": 42.5,
                "last_hour": { "succeeded": 10, "failed": 1, "exhausted": 0 },
                "last_day": { "succeeded": 200, "failed": 4, "exhausted": 1 }
            }],
            "recent_failures": [{
                "run_id": run_id, "clip_id": clip_id,
                "type": "transcode", "error": "ffmpeg exited 1", "attempts": 3, "finished_at": null
            }],
            "overflow": { "enabled": true, "max_tasks": 10, "running": null,
                "pools": [{ "name": "ecs", "max_tasks": 4, "running": null }] },
            "aac_backfill": { "enabled": false, "remaining": 12 }
        })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/admin/ops/ai"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "generated_at": "2026-11-12T09:00:00Z",
            "queues": [{
                "queue": "clip_summary",
                "triggers": [{
                    "name": "upload", "pending": 1, "retrying": 0, "running": 1, "stale_running": 0,
                    "oldest_pending_age_seconds": 5.0,
                    "last_hour": { "succeeded": 8, "failed": 0, "exhausted": 0 },
                    "last_day": { "succeeded": 90, "failed": 2, "exhausted": 0 }
                }],
                "recent_failures": [{
                    "run_id": run_id, "clip_id": clip_id, "trigger": "upload",
                    "provider": "openrouter", "model": "claude-haiku", "error": "rate limited",
                    "attempts": 2, "completed_at": null
                }]
            }],
            "spend": [{
                "queue": "clip_summary", "provider": "openrouter", "model": "claude-haiku",
                "last_day": { "runs": 90, "input_tokens": 12000, "output_tokens": 3000, "cost_usd": 0.42, "unpriced_runs": 0 },
                "last_month": { "runs": 1200, "input_tokens": 160000, "output_tokens": 40000, "cost_usd": 5.5, "unpriced_runs": 1 }
            }]
        })))
        .expect(1)
        .mount(&server)
        .await;

    let client = monitor(&server);
    let me = client.me().await.unwrap();
    assert_eq!(me.id, me_id);
    assert!(me.is_admin);

    let features = client.features().await.unwrap();
    assert!(features.has(FeatureFlags::OPS_MONITOR));
    assert!(!features.has("nonexistent"));

    let storage = client.ops_storage().await.unwrap();
    assert_eq!(storage.total.clips, 420);
    assert_eq!(storage.top_accounts[0].user_id, user_id);
    assert!(storage.bucket.is_none());

    let transcoding = client.ops_transcoding().await.unwrap();
    assert_eq!(transcoding.types[0].oldest_pending_age_seconds, 42.5);
    assert_eq!(transcoding.recent_failures[0].job_type, "transcode");
    assert_eq!(transcoding.overflow.pools[0].running, None);

    let ai = client.ops_ai().await.unwrap();
    assert_eq!(ai.queues[0].queue, "clip_summary");
    assert_eq!(ai.spend[0].last_day.cost_usd, Some(0.42));
}

#[tokio::test]
async fn monitor_reads_costs() {
    let server = MockServer::start().await;
    Mock::given(method("GET"))
        .and(path("/api/admin/ops/costs"))
        .and(header(CLIENT_HEADER, "monitor/1.2.3"))
        .and(header("authorization", format!("Bearer {TOKEN}").as_str()))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "generated_at": "2026-11-12T09:00:00Z",
            "month_to_date_usd": 41.5,
            "providers": [{
                "provider": "aws", "kind": "cost", "status": "ok", "error": null,
                "last_success_at": "2026-11-12T08:00:00Z", "currency": "USD", "month_to_date": 41.5,
                "last_month": 88.25, "daily": [{ "date": "2026-11-12", "amount": 1.25 }],
                "breakdown": [{ "name": "Amazon Simple Storage Service", "amount": 30 }],
                "balance": null, "revenue": null
            }, {
                "provider": "stripe", "kind": "revenue", "status": "ok", "error": null,
                "last_success_at": "2026-11-12T08:00:00Z", "currency": "USD", "month_to_date": 120.0,
                "last_month": 95.0, "daily": [], "breakdown": [], "balance": null,
                "revenue": {
                    "gross_month_to_date": 120.0, "net_month_to_date": 110.0,
                    "gross_last_month": 95.0, "net_last_month": 88.0
                }
            }, {
                "provider": "anthropic", "kind": "cost", "status": "not_configured", "error": null,
                "last_success_at": null, "currency": null, "month_to_date": null, "last_month": null,
                "daily": [], "breakdown": [], "balance": null, "revenue": null
            }]
        })))
        .expect(1)
        .mount(&server)
        .await;

    let costs = monitor(&server).ops_costs().await.unwrap();
    assert_eq!(costs.month_to_date_usd, 41.5);
    let aws = &costs.providers[0];
    assert_eq!(
        aws.daily[0].date,
        chrono::NaiveDate::from_ymd_opt(2026, 11, 12).unwrap()
    );
    assert_eq!(aws.breakdown[0].amount, 30.0);
    assert!(costs.providers[1].is_revenue());
    assert_eq!(costs.providers[2].status, "not_configured");
    assert!(!costs.providers[2].is_revenue());
}

fn account_detail(id: &str, role: &str, granted: Option<&str>) -> serde_json::Value {
    json!({
        "account": {
            "id": id, "username": "ada", "global_name": "Ada", "avatar_url": null, "role": role,
            "granted_tier": granted, "suspended_at": null,
            "identities": [{ "provider": "discord", "provider_user_id": "42", "username": "ada" }]
        },
        "tier": granted.unwrap_or("free"),
        "changes": [{
            "id": "00000000-0000-0000-0000-0000000000c1", "field": "role", "old_value": "editor", "new_value": role,
            "reason": "Moderator", "changed_by_name": "Grace", "changed_at": "2026-11-12T09:00:00Z"
        }]
    })
}

#[tokio::test]
async fn admin_accounts_query_and_mutations() {
    let server = MockServer::start().await;
    let id = "00000000-0000-0000-0000-0000000000a1";
    let user = Uuid::parse_str(id).unwrap();

    Mock::given(method("GET"))
        .and(path("/api/admin/accounts"))
        .and(query_param("query", "ada"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!([])))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/admin/accounts"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!([])))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path(format!("/api/admin/accounts/{id}")))
        .respond_with(ResponseTemplate::new(200).set_body_json(account_detail(id, "editor", None)))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("PUT"))
        .and(path(format!("/api/admin/accounts/{id}/role")))
        .and(body_json(json!({ "role": "admin", "reason": "Moderator" })))
        .respond_with(ResponseTemplate::new(200).set_body_json(account_detail(id, "admin", None)))
        .expect(1)
        .mount(&server)
        .await;
    // Taking a grant away sends the tier as null, not without it.
    Mock::given(method("PUT"))
        .and(path(format!("/api/admin/accounts/{id}/granted-tier")))
        .and(body_json(json!({ "tier": null, "reason": "Trial over" })))
        .respond_with(ResponseTemplate::new(200).set_body_json(account_detail(id, "editor", None)))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("PUT"))
        .and(path(format!("/api/admin/accounts/{id}/suspension")))
        .and(body_json(json!({ "suspended": true, "reason": "Spam" })))
        .respond_with(ResponseTemplate::new(409).set_body_json(json!({
            "title": "Conflict", "detail": "Admins can't be suspended. Change their role first."
        })))
        .expect(1)
        .mount(&server)
        .await;

    let client = monitor(&server);
    assert!(client.find_accounts(Some("ada")).await.unwrap().is_empty());
    assert!(client.find_accounts(None).await.unwrap().is_empty());

    let detail = client.admin_account(user).await.unwrap();
    assert_eq!(detail.account.identities[0].provider_user_id, "42");
    assert_eq!(detail.changes[0].changed_by_name.as_deref(), Some("Grace"));

    let updated = client
        .set_account_role(
            user,
            &SetAccountRoleRequest {
                role: "admin".into(),
                reason: Some("Moderator".into()),
            },
        )
        .await
        .unwrap();
    assert_eq!(updated.account.role, "admin");

    let cleared = client
        .set_granted_tier(
            user,
            &SetGrantedTierRequest {
                tier: None,
                reason: Some("Trial over".into()),
            },
        )
        .await
        .unwrap();
    assert_eq!(cleared.tier, "free");

    match client
        .set_account_suspension(
            user,
            &SetAccountSuspensionRequest {
                suspended: true,
                reason: Some("Spam".into()),
            },
        )
        .await
    {
        Err(ApiError::Conflict(problem)) => assert_eq!(
            problem.message(),
            Some("Admins can't be suspended. Change their role first.")
        ),
        other => panic!("expected a conflict, got {other:?}"),
    }

    let requests = server.received_requests().await.unwrap();
    assert_eq!(requests[0].url.query(), Some("query=ada"));
    assert_eq!(requests[1].url.query(), None);
}

#[tokio::test]
async fn admin_reports_query_and_resolutions() {
    let server = MockServer::start().await;
    let id = "00000000-0000-0000-0000-0000000000b1";
    let report = Uuid::parse_str(id).unwrap();
    let answer = |status: &str| {
        json!({
            "id": id, "reason": "terrorism", "details": "", "reporter_email": null, "status": status,
            "created_at": "2026-11-12T09:00:00Z", "resolved_at": "2026-11-12T10:00:00Z", "resolved_by_name": "Grace",
            "resolution_note": "Confirmed", "clip_id": null, "clip_title": "Clip", "owner_id": null, "owner_name": "bob",
            "share_url": null, "share_hidden": false, "sharing_blocked": false, "open_reports_on_clip": 0,
            "owner_suspended": true,
            "evidence": { "status": "pending", "error": null, "cdn_purge": null, "delete_after": "2027-11-12T10:00:00Z" }
        })
    };

    Mock::given(method("GET"))
        .and(path("/api/admin/reports"))
        .and(query_param("resolved", "true"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!([])))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("GET"))
        .and(path("/api/admin/reports"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!([])))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("POST"))
        .and(path(format!("/api/admin/reports/{id}/remove")))
        .and(body_json(json!({ "note": "Confirmed" })))
        .respond_with(ResponseTemplate::new(200).set_body_json(answer("removed")))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("POST"))
        .and(path(format!("/api/admin/reports/{id}/dismiss")))
        .and(body_json(json!({ "note": null })))
        .respond_with(ResponseTemplate::new(409).set_body_json(json!({
            "title": "Conflict", "detail": "That report has already been dealt with."
        })))
        .expect(1)
        .mount(&server)
        .await;
    Mock::given(method("POST"))
        .and(path(format!("/api/admin/reports/{id}/take-down")))
        .and(body_json(json!({ "note": "Gore" })))
        .respond_with(ResponseTemplate::new(400).set_body_json(json!({
            "title": "Bad Request",
            "detail": "Child-safety and terrorism reports remove the clip. Remove it instead."
        })))
        .expect(1)
        .mount(&server)
        .await;

    let client = monitor(&server);
    assert!(client.content_reports(Some(true)).await.unwrap().is_empty());
    assert!(client.content_reports(None).await.unwrap().is_empty());

    let removed = client.remove_report_clip(report, "Confirmed").await.unwrap();
    assert_eq!(removed.status, "removed");
    assert!(removed.owner_suspended);

    assert!(matches!(
        client.dismiss_report(report, None).await,
        Err(ApiError::Conflict(_))
    ));
    match client.take_down_report(report, "Gore").await {
        Err(ApiError::Status { status, problem }) => {
            assert_eq!(status, StatusCode::BAD_REQUEST);
            assert!(problem.message().unwrap().starts_with("Child-safety"));
        }
        other => panic!("expected a 400, got {other:?}"),
    }

    let requests = server.received_requests().await.unwrap();
    assert_eq!(requests[0].url.query(), Some("resolved=true"));
    assert_eq!(requests[1].url.query(), None);
}
