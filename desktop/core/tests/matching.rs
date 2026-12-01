//! Which book a clip goes on, and when it was made: the frontend's `assignGame` and `deriveCreatedAt` cases
//! (`frontend/src/hooks/bulkUploadQueue.test.ts`), then the uploader's own rules. Ported from the .NET core's
//! `MatchingTests`.

use chrono::{DateTime, FixedOffset, TimeZone, Timelike, Utc};
use reelshelf_core::dates::{derive_created_at, parse_timestamp_from_source_path};
use reelshelf_core::matching::{
    Book, BookMatch, BookSource, assign_game, compact_for_match, normalize_for_match, resolve,
};
use uuid::Uuid;

struct Shelf {
    apex: Book,
    valorant: Book,
}

impl Shelf {
    fn new() -> Self {
        Shelf {
            apex: Book::new(Uuid::new_v4(), "Apex Legends", Some("apex-legends")),
            valorant: Book::new(Uuid::new_v4(), "Valorant", Some("valorant")),
        }
    }

    fn books(&self) -> Vec<Book> {
        vec![self.apex.clone(), self.valorant.clone()]
    }

    fn id_of(&self, name: Option<&str>) -> Option<Uuid> {
        name.and_then(|name| {
            self.books()
                .into_iter()
                .find(|book| book.name == name)
                .map(|book| book.id)
        })
    }
}

#[test]
fn assign_game_matches_paths_and_prefers_source_path_over_fallback() {
    let shelf = Shelf::new();
    let books = shelf.books();

    for (path, fallback, expected) in [
        (
            "apex-legends_2026-05-10_2147.mp4",
            None,
            BookMatch::new(shelf.apex.id, BookSource::SourcePath),
        ),
        (
            "captures/Apex Legends/clip.mp4",
            Some(shelf.valorant.id),
            BookMatch::new(shelf.apex.id, BookSource::SourcePath),
        ),
        (
            "captures/unknown/clip.mp4",
            Some(shelf.valorant.id),
            BookMatch::new(shelf.valorant.id, BookSource::Fallback),
        ),
        ("captures/unknown/clip.mp4", None, BookMatch::NONE),
        (
            "apex-legends/one.mp4",
            None,
            BookMatch::new(shelf.apex.id, BookSource::SourcePath),
        ),
        (
            "valorant/two.mp4",
            None,
            BookMatch::new(shelf.valorant.id, BookSource::SourcePath),
        ),
        ("apex-one.mp4", None, BookMatch::NONE),
    ] {
        assert_eq!(assign_game(path, &books, fallback), expected, "{path}");
    }
}

#[test]
fn folder_matching_ignores_case_and_punctuation_and_picks_longest_name_regardless_of_book_order() {
    let shelf = Shelf::new();
    let books = shelf.books();
    for (folder, book) in [
        ("Apex Legends", Some("Apex Legends")),
        ("VALORANT", Some("Valorant")),
        ("apex_legends", Some("Apex Legends")),
        ("ApexLegends", Some("Apex Legends")),
        ("Apex Legends (ranked)", Some("Apex Legends")),
        ("Marvel Rivals", None),
    ] {
        assert_eq!(
            resolve(folder, &books, None, None).category_id,
            shelf.id_of(book),
            "{folder}"
        );
    }

    // Longest matching name wins regardless of how books are ordered on the shelf.
    let apex_mobile = Book::new(Uuid::new_v4(), "Apex Legends Mobile", Some("apex-legends-mobile"));
    for order in [
        vec![shelf.apex.clone(), apex_mobile.clone()],
        vec![apex_mobile.clone(), shelf.apex.clone()],
    ] {
        assert_eq!(
            resolve("Apex Legends Mobile", &order, None, None).category_id,
            Some(apex_mobile.id)
        );
    }
}

#[test]
fn resolve_precedence_handles_saved_default_root_and_removed_books() {
    let shelf = Shelf::new();
    let books = shelf.books();
    let gone = Uuid::new_v4();

    // Saved beats name; default catches unmatched; none leaves unmatched.
    assert_eq!(
        resolve("Apex Legends", &books, Some(shelf.valorant.id), None),
        BookMatch::new(shelf.valorant.id, BookSource::Saved)
    );
    assert_eq!(
        resolve("Marvel Rivals", &books, None, Some(shelf.apex.id)),
        BookMatch::new(shelf.apex.id, BookSource::Fallback)
    );
    assert_eq!(resolve("Marvel Rivals", &books, None, None), BookMatch::NONE);

    // Root folder ("") uses the default book (or none), never name matching.
    assert_eq!(
        resolve("", &books, None, Some(shelf.valorant.id)),
        BookMatch::new(shelf.valorant.id, BookSource::Fallback)
    );
    assert_eq!(resolve("", &books, None, None), BookMatch::NONE);

    // A saved or default book no longer on the shelf counts as absent.
    assert_eq!(
        resolve("Apex Legends", &books, Some(gone), None),
        BookMatch::new(shelf.apex.id, BookSource::SourcePath)
    );
    assert_eq!(resolve("Marvel Rivals", &books, None, Some(gone)), BookMatch::NONE);
}

#[test]
fn normalize_and_compact_match_the_frontends_rules() {
    for (input, normalized, compact) in [
        ("  Apex_Legends -- 2026!", " apex legends 2026 ", "apexlegends2026"),
        ("!!!", "  ", ""),
        ("Pokémon Unite", " pok mon unite ", "pokmonunite"),
    ] {
        assert_eq!(normalize_for_match(input), normalized, "{input}");
        assert_eq!(compact_for_match(input), compact, "{input}");
    }
}

#[test]
fn derive_created_at_prefers_metadata_then_parses_local_filename_timestamps() {
    let east = FixedOffset::east_opt(3600).unwrap();
    let metadata = east.with_ymd_and_hms(2026, 5, 11, 6, 0, 0).unwrap();
    let from_metadata = derive_created_at(metadata.with_timezone(&Utc), "20260510_214700.mp4", &east);
    let from_name = derive_created_at(DateTime::UNIX_EPOCH, "session_2026-05-10_2147.mp4", &east);
    assert_eq!(from_metadata.with_timezone(&east).hour(), 6);
    assert_eq!(from_name, east.with_ymd_and_hms(2026, 5, 10, 21, 47, 0).unwrap());

    let west = FixedOffset::west_opt(5 * 3600).unwrap();
    for (name, (year, month, day, hour, minute, second)) in [
        ("apex-legends_2026-05-10_2147.mp4", (2026, 5, 10, 21, 47, 0)),
        ("clip 2026-05-10 21-47.mp4", (2026, 5, 10, 21, 47, 0)),
        ("20260510_214755.mp4", (2026, 5, 10, 21, 47, 55)),
        ("20260510214755.mp4", (2026, 5, 10, 21, 47, 55)),
        ("leap_2024-02-29_1230.mp4", (2024, 2, 29, 12, 30, 0)),
    ] {
        assert_eq!(
            parse_timestamp_from_source_path(name, &west),
            Some(
                west.with_ymd_and_hms(year, month, day, hour, minute, second)
                    .unwrap()
                    .with_timezone(&Utc)
            ),
            "{name}"
        );
    }
}

#[test]
fn invalid_or_missing_filename_timestamps_fall_back_to_the_epoch() {
    for name in [
        "clip.mp4",
        "2026-02-29_1230.mp4",
        "2026-02-31_2147.mp4",
        "2026-05-10_2547.mp4",
    ] {
        assert_eq!(
            derive_created_at(DateTime::UNIX_EPOCH, name, &Utc),
            DateTime::UNIX_EPOCH,
            "{name}"
        );
    }
}
