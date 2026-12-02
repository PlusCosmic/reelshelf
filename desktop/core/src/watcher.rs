//! The recordings folder's watcher (`notify`, `ReadDirectoryChangesW` on Windows), recursive. Its events only mark
//! paths dirty for the next settle check. It can drop events when its buffer overflows, so it asks for a full rescan
//! then, after an error, and when a folder appears (its files raise no events of their own). The 60-second rescan
//! catches anything else missed.

use std::collections::BTreeSet;
use std::path::{Path, PathBuf};
use std::sync::Mutex;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Weak};

use notify::{Event, EventKind, RecommendedWatcher, RecursiveMode, Watcher};

use crate::files;

/// What the watcher has noticed since the engine last looked.
#[derive(Default)]
pub struct WatchSignals {
    dirty: Mutex<BTreeSet<String>>,
    rescan: AtomicBool,
}

impl WatchSignals {
    /// Paths below the root, with `/` between folders, that may have changed.
    pub fn take_dirty(&self) -> Vec<String> {
        std::mem::take(&mut *self.dirty.lock().unwrap_or_else(|poisoned| poisoned.into_inner()))
            .into_iter()
            .collect()
    }

    /// Whether a full rescan was asked for, clearing the request.
    pub fn take_rescan(&self) -> bool {
        self.rescan.swap(false, Ordering::SeqCst)
    }

    pub fn request_rescan(&self) {
        self.rescan.store(true, Ordering::SeqCst);
    }

    fn mark(&self, relative: String) {
        self.dirty
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner())
            .insert(relative);
    }
}

/// A running watcher; dropping it stops watching.
pub struct FolderWatcher {
    _watcher: RecommendedWatcher,
}

impl FolderWatcher {
    /// Watches `root` and everything below it, reporting to `signals`. The engine falls back on its rescans when this
    /// fails.
    pub fn start(root: &Path, signals: &Arc<WatchSignals>) -> notify::Result<FolderWatcher> {
        let root_path = root.to_path_buf();
        let canonical_root = std::fs::canonicalize(root).ok();
        let weak: Weak<WatchSignals> = Arc::downgrade(signals);
        let mut watcher = notify::recommended_watcher(move |result: notify::Result<Event>| {
            if let Some(signals) = weak.upgrade() {
                on_event(&root_path, canonical_root.as_deref(), &signals, result);
            }
        })?;
        watcher.watch(root, RecursiveMode::Recursive)?;
        Ok(FolderWatcher { _watcher: watcher })
    }
}

fn on_event(root: &Path, canonical_root: Option<&Path>, signals: &WatchSignals, result: notify::Result<Event>) {
    let event = match result {
        Ok(event) => event,
        Err(_) => {
            signals.request_rescan();
            return;
        }
    };

    if event.need_rescan() || matches!(event.kind, EventKind::Other) {
        signals.request_rescan();
        return;
    }
    if matches!(event.kind, EventKind::Access(_)) {
        return;
    }

    for path in &event.paths {
        if path.is_dir() {
            signals.request_rescan();
            continue;
        }
        if let Some(relative) = relative_to(root, canonical_root, path)
            && files::is_candidate(&relative)
        {
            signals.mark(relative);
        }
    }
}

fn relative_to(root: &Path, canonical_root: Option<&Path>, path: &Path) -> Option<String> {
    let relative: PathBuf = path
        .strip_prefix(root)
        .ok()
        .or_else(|| canonical_root.and_then(|canonical| path.strip_prefix(canonical).ok()))?
        .to_path_buf();
    relative.to_str().map(files::normalize)
}

#[cfg(test)]
mod tests {
    use super::*;
    use notify::event::{AccessKind, CreateKind, EventAttributes, Flag, ModifyKind};

    #[test]
    fn watcher_on_event_handles_canonical_symlink_roots_filters_candidates_and_requests_rescan() {
        let dir = tempfile::tempdir().unwrap();
        let root = dir.path();
        let canonical = std::fs::canonicalize(root).unwrap();
        let alias = Path::new("/symlinked/recordings");
        let signals = WatchSignals::default();

        // Events carrying the canonical path still resolve against a symlinked/un-canonicalized root.
        let clip_via_canonical = canonical.join("Apex Legends").join("clip.mp4");
        let note_via_root = alias.join("Apex Legends").join("readme.txt");
        let outside = PathBuf::from("/somewhere/else/clip.mp4");
        let create = Event::new(EventKind::Create(CreateKind::File))
            .add_path(clip_via_canonical)
            .add_path(note_via_root)
            .add_path(outside);
        on_event(alias, Some(&canonical), &signals, Ok(create));
        assert_eq!(signals.take_dirty(), vec!["Apex Legends/clip.mp4"]);
        assert!(!signals.take_rescan());

        // Direct match on `root` works even without a canonical root.
        let direct = Event::new(EventKind::Modify(ModifyKind::Any)).add_path(alias.join("Halo").join("win.mkv"));
        on_event(alias, None, &signals, Ok(direct));
        assert_eq!(signals.take_dirty(), vec!["Halo/win.mkv"]);
        assert!(!signals.take_rescan());

        // Access events are ignored completely.
        let access = Event::new(EventKind::Access(AccessKind::Read)).add_path(root.join("Apex/read.mp4"));
        on_event(root, Some(&canonical), &signals, Ok(access));
        assert!(signals.take_dirty().is_empty());
        assert!(!signals.take_rescan());

        // Directories ask for a full rescan rather than marking a file dirty.
        let subdir = root.join("New Game");
        std::fs::create_dir(&subdir).unwrap();
        let dir_event = Event::new(EventKind::Create(CreateKind::Folder)).add_path(subdir);
        on_event(root, Some(&canonical), &signals, Ok(dir_event));
        assert!(signals.take_dirty().is_empty());
        assert!(signals.take_rescan());

        // `EventKind::Other`, `Flag::Rescan`, and `Err` each request a rescan.
        on_event(
            root,
            Some(&canonical),
            &signals,
            Ok(Event::new(EventKind::Other).add_path(root.join("Apex/x.mp4"))),
        );
        assert!(signals.take_rescan());
        assert!(signals.take_dirty().is_empty());

        let mut attrs = EventAttributes::new();
        attrs.set_flag(Flag::Rescan);
        let flagged = Event {
            kind: EventKind::Modify(ModifyKind::Any),
            paths: vec![root.join("Apex/y.mp4")],
            attrs,
        };
        on_event(root, Some(&canonical), &signals, Ok(flagged));
        assert!(signals.take_rescan());
        assert!(signals.take_dirty().is_empty());

        on_event(
            root,
            Some(&canonical),
            &signals,
            Err(notify::Error::generic("buffer overflow")),
        );
        assert!(signals.take_rescan());
        assert!(signals.take_dirty().is_empty());
    }
}
