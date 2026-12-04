//! The tray's state: the priority between T1–T8 and the words of each, as screens.html has them; and S4's rows. Ported
//! from the .NET core's `StateTests` and `RecentUploadTests`.

use chrono::{DateTime, TimeDelta, TimeZone, Utc};
use reelshelf_core::ledger::{LedgerEntry, LedgerState};
use reelshelf_core::matching::Book;
use reelshelf_core::recent::RecentUpload;
use reelshelf_core::state::{
    LibraryFullInfo, PauseInfo, PauseLength, StateInputs, TrayBadge, UploaderState, UploaderStateKind,
    short_folder_name,
};
use uuid::Uuid;

fn now() -> DateTime<Utc> {
    Utc.with_ymd_and_hms(2026, 11, 6, 21, 47, 0).unwrap()
}

fn everything() -> StateInputs {
    StateInputs {
        update_required: true,
        library_full: Some(LibraryFullInfo {
            limit_seconds: Some(6_000),
            monthly_limit: false,
            uploads_from: None,
        }),
        unreachable_retry_at: Some(now() + TimeDelta::minutes(2)),
        needs_book: Some(("Marvel Rivals".to_string(), 2)),
        paused: Some(PauseInfo {
            length: PauseLength::OneHour,
            until: Some(now() + TimeDelta::hours(1)),
        }),
        game_holds_uploads: true,
        waiting: 1,
        current: Some(("Apex Legends 2026.11.06 - 21.52".to_string(), 64)),
        folder_name: "Videos\\NVIDIA".to_string(),
        shelved_today: 3,
    }
}

fn state(inputs: &StateInputs) -> UploaderState {
    UploaderState::from_inputs(inputs, now(), &Utc)
}

fn assert_state(inputs: &StateInputs, title: &str, detail: &str, action: &str, badge: TrayBadge) {
    let state = state(inputs);
    assert_eq!(state.title, title);
    assert_eq!(state.detail, detail);
    assert_eq!(state.action_label, action);
    assert_eq!(state.badge, badge);
}

#[test]
fn tray_priority_words_badges_and_tooltips_match_t8_through_t1() {
    type StateCase = (
        &'static str,
        &'static str,
        &'static str,
        &'static str,
        TrayBadge,
        fn(&mut StateInputs),
    );
    let mut inputs = everything();
    let expected: [StateCase; 8] = [
        (
            "T8",
            "Update Reelshelf",
            "This version doesn't work with Reelshelf any more",
            "Open the Store",
            TrayBadge::Red,
            |i| i.update_required = false,
        ),
        (
            "T6",
            "Your library is full",
            "Your plan keeps 100 min · 1 clip waiting",
            "See plans",
            TrayBadge::Amber,
            |i| i.library_full = None,
        ),
        (
            "T7",
            "Couldn't reach Reelshelf",
            "Trying again in 2 minutes · 1 clip waiting",
            "Try now",
            TrayBadge::Red,
            |i| i.unreachable_retry_at = None,
        ),
        (
            "T5",
            "Marvel Rivals needs a book",
            "2 clips are waiting",
            "Choose a book…",
            TrayBadge::Amber,
            |i| i.needs_book = None,
        ),
        (
            "T4",
            "Paused until 22:47",
            "New clips will upload when you resume",
            "Resume",
            TrayBadge::Amber,
            |i| {
                i.paused = None;
                i.waiting = 2;
            },
        ),
        (
            "T3",
            "Waiting for you to finish playing…",
            "2 clips will upload when you leave the game",
            "Upload now",
            TrayBadge::Green,
            |i| i.game_holds_uploads = false,
        ),
        (
            "T2",
            "Uploading 2 clips…",
            "Apex Legends 2026.11.06 - 21.52 · 64%",
            "Show recent uploads",
            TrayBadge::Green,
            |i| i.current = None,
        ),
        (
            "T1",
            "Watching for clips",
            "Videos\\NVIDIA · 3 clips on the shelf today",
            "Show recent uploads",
            TrayBadge::None,
            |_| {},
        ),
    ];

    for (id, title, detail, action, badge, clear) in expected {
        let s = state(&inputs);
        assert_eq!(s.id(), id);
        assert_state(&inputs, title, detail, action, badge);
        assert_eq!(s.tooltip(), s.title, "tooltip for {id}");
        if id == "T2" {
            assert_eq!(s.percent, Some(64));
        }
        clear(&mut inputs);
    }
}

#[test]
fn tray_edge_variants_and_short_folder_names() {
    // A game running with nothing waiting leaves the tray watching.
    let idle_game = StateInputs {
        game_holds_uploads: true,
        waiting: 0,
        folder_name: "Videos\\NVIDIA".to_string(),
        ..StateInputs::default()
    };
    assert_eq!(state(&idle_game).kind, UploaderStateKind::Watching);

    let paused = |length, until| StateInputs {
        paused: Some(PauseInfo { length, until }),
        ..StateInputs::default()
    };
    assert_eq!(
        state(&paused(PauseLength::UntilTomorrow, Some(now() + TimeDelta::hours(8)))).title,
        "Paused until tomorrow"
    );
    assert_eq!(state(&paused(PauseLength::UntilResumed, None)).title, "Paused");
    assert_eq!(
        state(&StateInputs {
            needs_book: Some((String::new(), 1)),
            ..StateInputs::default()
        })
        .title,
        "Your recordings folder needs a book"
    );
    let monthly = state(&StateInputs {
        library_full: Some(LibraryFullInfo {
            limit_seconds: Some(120_000),
            monthly_limit: true,
            uploads_from: Some(Utc.with_ymd_and_hms(2026, 11, 20, 9, 0, 0).unwrap()),
        }),
        waiting: 1,
        ..StateInputs::default()
    });
    assert_eq!(monthly.title, "You've added a lot of clips this month");
    assert_eq!(monthly.detail, "New clips upload from 20 Nov 2026 · 1 clip waiting");

    for (path, name) in [
        ("C:\\Users\\you\\Videos\\NVIDIA", "Videos\\NVIDIA"),
        ("D:\\Clips\\", "D:\\Clips"),
        ("/home/you/Videos/OBS", "Videos\\OBS"),
    ] {
        assert_eq!(short_folder_name(Some(path)), name, "{path}");
    }
    assert_eq!(short_folder_name(None), "");
}

// ---- S4's rows ----

fn recent_now() -> DateTime<Utc> {
    Utc.with_ymd_and_hms(2026, 11, 6, 21, 30, 0).unwrap()
}

fn apex() -> Book {
    Book {
        cloth_color: Some("#8a3b2f".to_string()),
        ..Book::new(Uuid::from_u128(1), "Apex Legends", Some("apex-legends"))
    }
}

fn entry(state: LedgerState, attempts: u32) -> LedgerEntry {
    let now = recent_now();
    LedgerEntry {
        root: "/videos".to_string(),
        path: "Apex Legends/Apex Legends 2026.11.06 - 21.20.08.01.mp4".to_string(),
        size: 41_943_040,
        last_write: now - TimeDelta::minutes(10),
        state,
        clip_id: (state == LedgerState::Shelved).then(Uuid::new_v4),
        md5: None,
        category_id: Some(apex().id),
        upload_id: None,
        part_size: None,
        part_count: None,
        parts: Default::default(),
        attempts,
        last_error: None,
        length_seconds: Some(22.0),
        next_attempt_at: (attempts > 0 && attempts < 5).then(|| now + TimeDelta::minutes(1)),
        progress: 0,
        created_at: now - TimeDelta::minutes(10),
        updated_at: now,
        shelved_at: (state == LedgerState::Shelved).then(|| Utc.with_ymd_and_hms(2026, 11, 6, 21, 23, 0).unwrap()),
    }
}

#[test]
fn each_row_state_reads_as_the_screens_say() {
    for (state, percent, attempts, status) in [
        (LedgerState::Waiting, None, 0, "Waiting"),
        (LedgerState::Uploading, Some(64), 0, "Uploading… 64%"),
        (LedgerState::Shelved, None, 0, "On the shelf"),
        (LedgerState::Duplicate, None, 0, "Already on the shelf"),
        (LedgerState::TooLong, None, 0, "Too long for your plan"),
        (LedgerState::Uploading, None, 2, "Didn't upload, trying again soon"),
        (LedgerState::Failed, None, 5, "Didn't upload"),
        (LedgerState::NeedsBook, None, 0, "Waiting for a book"),
        (LedgerState::PlanFull, None, 0, "Waiting for room in your library"),
    ] {
        let row = RecentUpload::from_entry(&entry(state, attempts), &[apex()], recent_now(), percent, &Utc);

        assert_eq!(row.status, status, "{state:?}");
        assert_eq!(row.title, "Apex Legends 2026.11.06 - 21.20.08.01");
        assert_eq!(row.can_try_again, state == LedgerState::Failed);
    }
}

#[test]
fn recent_upload_meta_reflects_shelved_and_missing_book_states() {
    let shelved = RecentUpload::from_entry(&entry(LedgerState::Shelved, 0), &[apex()], recent_now(), None, &Utc);
    assert_eq!(shelved.meta, "Apex Legends · 0:22 · 40 MB · 21:23");
    assert!(shelved.can_open());
    assert_eq!(shelved.book_slug.as_deref(), Some("apex-legends"));
    assert_eq!(shelved.cloth_color.as_deref(), Some("#8a3b2f"));

    let missing_book = RecentUpload::from_entry(&entry(LedgerState::Waiting, 0), &[], recent_now(), None, &Utc);
    assert_eq!(missing_book.meta, "No book · 0:22 · 40 MB");
    assert!(!missing_book.can_open());
}
