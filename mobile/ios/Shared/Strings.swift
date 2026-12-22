import Foundation
import ReelshelfCore

// Every word the app and its Share Extension show, in UK English and the site's voice (frontend/src/copy/README.md).
// Each entry is looked up in Localizable.xcstrings, which scripts/generate-strings-catalog.py writes from this file.

enum L10n {
    // MARK: Common

    static var cancel: String { String(localized: "common.cancel", defaultValue: "Cancel") }
    static var close: String { String(localized: "common.close", defaultValue: "Close") }
    static var done: String { String(localized: "common.done", defaultValue: "Done") }
    static var save: String { String(localized: "common.save", defaultValue: "Save") }
    static var saved: String { String(localized: "common.saved", defaultValue: "Saved.") }
    static var tryAgain: String { String(localized: "common.tryAgain", defaultValue: "Try again") }

    static func clipCount(_ count: Int) -> String {
        count == 1
            ? String(localized: "common.clips.one", defaultValue: "1 clip")
            : String(localized: "common.clips.other", defaultValue: "\(count.formatted()) clips")
    }

    static func gameCount(_ count: Int) -> String {
        count == 1
            ? String(localized: "common.games.one", defaultValue: "1 game")
            : String(localized: "common.games.other", defaultValue: "\(count.formatted()) games")
    }

    // MARK: Update required

    static var updateTitle: String { String(localized: "update.title", defaultValue: "Update Reelshelf") }
    static var updateBody: String { String(localized: "update.body", defaultValue: "This version of Reelshelf is too old to keep working. Update it from the App Store to carry on.") }
    static var updateButton: String { String(localized: "update.button", defaultValue: "Open the App Store") }

    // MARK: Sign in

    static var signInEyebrow: String { String(localized: "signIn.eyebrow", defaultValue: "Sign in or create an account") }
    static var signInReturningEyebrow: String { String(localized: "signIn.returningEyebrow", defaultValue: "Welcome back") }
    static var signInTitle: String { String(localized: "signIn.title", defaultValue: "Open your shelf.") }
    static func signInContinueWith(_ provider: String) -> String { String(localized: "signIn.continueWith", defaultValue: "Continue with \(provider)") }
    static var signInLastUsed: String { String(localized: "signIn.lastUsed", defaultValue: "Last used") }
    static var signInOtherProviders: String { String(localized: "signIn.otherProviders", defaultValue: "or use another account") }
    static var signInLegal: String { String(localized: "signIn.legal", defaultValue: "By continuing you agree to the [terms of service](https://reelshelf.app/terms) and [privacy policy](https://reelshelf.app/privacy).") }
    static var signInUnavailable: String { String(localized: "signIn.unavailable", defaultValue: "Reelshelf for iPhone isn't available for your account yet.") }
    static var signInSuspended: String { String(localized: "signIn.suspended", defaultValue: "This account has been suspended for breaking our terms of service.") }
    static var signInDeleted: String { String(localized: "signIn.deleted", defaultValue: "This account is being deleted, so it can't be signed in to.") }
    static var signInAppleFailed: String { String(localized: "signIn.appleFailed", defaultValue: "Apple didn't confirm that sign-in. Try again.") }
    static var signInFailed: String { String(localized: "signIn.failed", defaultValue: "Sign-in didn't finish, so nothing changed. Try again.") }

    static func signInFailure(_ failure: AppAuthFailure) -> String {
        switch failure {
        case .mobileAppUnavailable: signInUnavailable
        case .accountSuspended: signInSuspended
        case .accountDeleted: signInDeleted
        case .invalidAppleToken: signInAppleFailed
        default: signInFailed
        }
    }

    // MARK: Onboarding

    static var onboardingUsernameEyebrow: String { String(localized: "onboarding.username.eyebrow", defaultValue: "Welcome to Reelshelf") }
    static var onboardingUsernameTitle: String { String(localized: "onboarding.username.title", defaultValue: "Pick a username.") }
    static var onboardingUsernameSubmit: String { String(localized: "onboarding.username.submit", defaultValue: "Use this username") }
    static var onboardingEmailEyebrow: String { String(localized: "onboarding.email.eyebrow", defaultValue: "One more thing") }
    static var onboardingEmailTitle: String { String(localized: "onboarding.email.title", defaultValue: "Where should we reach you?") }
    static var onboardingEmailSubmit: String { String(localized: "onboarding.email.submit", defaultValue: "Use this address") }
    static var usernameLabel: String { String(localized: "username.label", defaultValue: "Username") }
    static var usernameHint: String { String(localized: "username.hint", defaultValue: "2 to 32 letters, numbers, underscores or full stops.") }
    static var usernameSaveFailed: String { String(localized: "username.saveFailed", defaultValue: "Couldn't save that username.") }
    static var emailLabel: String { String(localized: "email.label", defaultValue: "Email") }
    static var emailPlaceholder: String { String(localized: "email.placeholder", defaultValue: "you@example.com") }
    static var emailSaveFailed: String { String(localized: "email.saveFailed", defaultValue: "Couldn't save that address.") }

    // MARK: Tabs

    static var tabShelf: String { String(localized: "tab.shelf", defaultValue: "Shelf") }
    static var tabBin: String { String(localized: "tab.bin", defaultValue: "Bin") }
    static var tabSettings: String { String(localized: "tab.settings", defaultValue: "Settings") }

    // MARK: Shelf and books

    static var shelfTitle: String { String(localized: "shelf.title", defaultValue: "Your shelf") }
    static func shelfSummary(games: Int, clips: Int, duration: String) -> String {
        String(localized: "shelf.summary", defaultValue: "\(gameCount(games)) · \(clipCount(clips)) · \(duration)")
    }
    static var shelfEmptyTitle: String { String(localized: "shelf.empty.title", defaultValue: "Nothing on the shelf yet.") }
    static var shelfEmptyBody: String { String(localized: "shelf.empty.body", defaultValue: "Add a game, then add your clips to it.") }
    static var shelfLoadFailed: String { String(localized: "shelf.loadFailed", defaultValue: "Your library didn't load. Try again.") }
    static var shelfIGDB: String { String(localized: "shelf.igdb", defaultValue: "Game covers and data from IGDB") }
    static var shelfNoClipsYet: String { String(localized: "shelf.noClipsYet", defaultValue: "No clips yet") }
    static func shelfBookPulledOut(_ book: String) -> String { String(localized: "shelf.bookPulledOut", defaultValue: "\(book). Pulled out; tap to put it back on the shelf") }
    static func newCount(_ count: Int) -> String { String(localized: "shelf.newCount", defaultValue: "\(count.formatted()) new") }
    static var shelfBarAllGames: String { String(localized: "shelfBar.allGames", defaultValue: "All games") }
    static var shelfBarLabel: String { String(localized: "shelfBar.label", defaultValue: "Current game") }
    static func shelfBarTrigger(_ name: String) -> String { String(localized: "shelfBar.trigger", defaultValue: "Showing \(name). Change game") }
    static func shelfBarTriggerNew(_ name: String, _ new: String) -> String { String(localized: "shelfBar.triggerNew", defaultValue: "Showing \(name), \(new). Change game") }
    static var shelfBarChooseGame: String { String(localized: "shelfBar.chooseGame", defaultValue: "Choose a game") }
    static var shelfBarSearch: String { String(localized: "shelfBar.search", defaultValue: "Search clips") }
    static func shelfBarSearchGame(_ game: String) -> String { String(localized: "shelfBar.searchGame", defaultValue: "Search \(game) clips") }
    static var shelfBarSearchAll: String { String(localized: "shelfBar.searchAll", defaultValue: "Search every clip") }
    static var shelfBarCloseSearch: String { String(localized: "shelfBar.closeSearch", defaultValue: "Close search") }
    static var shelfBarClearSearch: String { String(localized: "shelfBar.clearSearch", defaultValue: "Clear search") }
    static var shelfBarBackToShelf: String { String(localized: "shelfBar.backToShelf", defaultValue: "Back to shelf") }
    static var shelfNoMatch: String { String(localized: "shelf.noMatch", defaultValue: "No clips match.") }
    static var bannerGame: String { String(localized: "banner.game", defaultValue: "Game") }
    static var bannerCategory: String { String(localized: "banner.category", defaultValue: "Category") }
    static var bannerPutBack: String { String(localized: "banner.putBack", defaultValue: "Put it back on the shelf") }
    static var shelfNoRecentClips: String { String(localized: "shelf.noRecentClips", defaultValue: "No clips on your shelf yet.") }
    static var shelfBookEmpty: String { String(localized: "shelf.bookEmpty", defaultValue: "Empty") }
    static var addClips: String { String(localized: "shelf.addClips", defaultValue: "Add clips") }
    static var addGame: String { String(localized: "addGame.title", defaultValue: "Add a game") }
    static var addGameSearch: String { String(localized: "addGame.search", defaultValue: "Search games") }
    static var addGameNoResults: String { String(localized: "addGame.noResults", defaultValue: "No games match that.") }
    static var addGameSearchFailed: String { String(localized: "addGame.searchFailed", defaultValue: "Search didn't finish. Try again.") }
    static var addGameFailed: String { String(localized: "addGame.failed", defaultValue: "That game wasn't added. Try again.") }
    static var bookEmpty: String { String(localized: "book.empty", defaultValue: "No clips in this book yet.") }
    static var bookLoadFailed: String { String(localized: "book.loadFailed", defaultValue: "These clips didn't load. Try again.") }
    static var bookAllLegends: String { String(localized: "book.allLegends", defaultValue: "All") }
    static func bookAllLegendsCount(_ count: Int) -> String { String(localized: "book.allLegendsCount", defaultValue: "All (\(count.formatted()))") }
    static func bookLegendCount(_ legend: String, _ count: Int) -> String { String(localized: "book.legendCount", defaultValue: "\(legend) (\(count.formatted()))") }
    static var clipUploading: String { String(localized: "clip.uploading", defaultValue: "Uploading…") }
    static var clipGettingReady: String { String(localized: "clip.gettingReady", defaultValue: "Getting it ready…") }
    static func clipGettingReadyProgress(_ percent: Int) -> String { String(localized: "clip.gettingReadyProgress", defaultValue: "Getting it ready · \(percent.formatted())%") }
    static var clipProcessingFailed: String { String(localized: "clip.processingFailed", defaultValue: "This clip couldn't be made ready to play.") }
    static var clipUploadFailed: String { String(localized: "clip.uploadFailed", defaultValue: "This upload didn't finish.") }

    // MARK: Player

    static var playerRename: String { String(localized: "player.rename", defaultValue: "Rename") }
    static var playerShare: String { String(localized: "player.share", defaultValue: "Share") }
    static var playerMoveToBin: String { String(localized: "player.moveToBin", defaultValue: "Move to bin") }
    static var playerUnavailable: String { String(localized: "player.unavailable", defaultValue: "This clip can't play yet.") }
    static var renameTitle: String { String(localized: "rename.title", defaultValue: "Rename clip") }
    static var renamePlaceholder: String { String(localized: "rename.placeholder", defaultValue: "Title") }
    static var renameFailed: String { String(localized: "rename.failed", defaultValue: "The title didn't save. Try again.") }
    static var shareFailed: String { String(localized: "share.failed", defaultValue: "The share link didn't work. Try again.") }
    static var saveToPhotosTitle: String { String(localized: "saveToPhotos.title", defaultValue: "Save to Photos") }
    static var saveToPhotosSaving: String { String(localized: "saveToPhotos.saving", defaultValue: "Saving to Photos…") }
    static var saveToPhotosSaved: String { String(localized: "saveToPhotos.saved", defaultValue: "Saved to Photos.") }
    static var saveToPhotosFailed: String { String(localized: "saveToPhotos.failed", defaultValue: "The clip didn't save to Photos. Try again.") }
    static var saveToPhotosDenied: String { String(localized: "saveToPhotos.denied", defaultValue: "Reelshelf can't add to your photos. Allow it in Settings.") }

    // MARK: Bin and undo

    static var toastBinned: String { String(localized: "toast.binned", defaultValue: "Clip moved to the bin.") }
    static var toastUndo: String { String(localized: "toast.undo", defaultValue: "Undo") }
    static var toastRestored: String { String(localized: "toast.restored", defaultValue: "Clip put back.") }
    static func toastRestoredCount(_ count: Int) -> String {
        count == 1 ? toastRestored : String(localized: "toast.restoredCount", defaultValue: "\(clipCount(count)) put back.")
    }
    static var toastBinFailed: String { String(localized: "toast.binFailed", defaultValue: "Nothing was moved to the bin. Try again.") }
    static var toastUndoFailed: String { String(localized: "toast.undoFailed", defaultValue: "That clip wasn't put back. Put it back from the bin.") }
    static var binTitle: String { String(localized: "bin.title", defaultValue: "Bin") }
    static func binIntro(_ days: Int) -> String { String(localized: "bin.intro", defaultValue: "Deleted clips wait here for \(days.formatted()) days, then they're permanently deleted. They still count towards your plan until then.") }
    static var binEmpty: String { String(localized: "bin.empty", defaultValue: "The bin is empty.") }
    static var binLoadFailed: String { String(localized: "bin.loadFailed", defaultValue: "The bin didn't load.") }
    static var binSelect: String { String(localized: "bin.select", defaultValue: "Select") }
    static var binRestore: String { String(localized: "bin.restore", defaultValue: "Put back") }
    static var binDeleteNow: String { String(localized: "bin.deleteNow", defaultValue: "Delete now…") }
    static func binRestoreSelected(_ count: Int) -> String { String(localized: "bin.restoreSelected", defaultValue: "Put back \(count.formatted())") }
    static func binDeleteSelected(_ count: Int) -> String { String(localized: "bin.deleteSelected", defaultValue: "Delete \(count.formatted()) now…") }
    static var binEmptyBin: String { String(localized: "bin.emptyBin", defaultValue: "Empty the bin…") }
    static var binConfirmEmptyTitle: String { String(localized: "bin.confirm.emptyTitle", defaultValue: "Empty the bin?") }
    static func binConfirmDeleteTitle(_ count: Int) -> String { String(localized: "bin.confirm.deleteTitle", defaultValue: "Permanently delete \(clipCount(count))?") }
    static var binConfirmBody: String { String(localized: "bin.confirm.body", defaultValue: "This can't be undone.") }
    static var binDeletePermanently: String { String(localized: "bin.deletePermanently", defaultValue: "Delete permanently") }
    static var binRestoreFailed: String { String(localized: "bin.restoreFailed", defaultValue: "Those clips weren't put back. Try again.") }
    static var binDeleteFailed: String { String(localized: "bin.deleteFailed", defaultValue: "Some clips weren't deleted. They're still in the bin; try again.") }
    static func binHeld(_ count: Int) -> String { String(localized: "bin.held", defaultValue: "\(clipCount(count)) can't be deleted right now and will stay in the bin.") }

    // MARK: Adding clips

    static var uploadTitle: String { String(localized: "upload.title", defaultValue: "Add clips") }
    static var uploadBook: String { String(localized: "upload.book", defaultValue: "Book") }
    static var uploadPickBook: String { String(localized: "upload.pickBook", defaultValue: "Pick a book") }
    static func uploadSend(_ count: Int) -> String {
        count == 1
            ? String(localized: "upload.send.one", defaultValue: "Add clip")
            : String(localized: "upload.send.other", defaultValue: "Add \(count.formatted()) clips")
    }
    static func uploadTrimmedTo(_ length: String) -> String { String(localized: "upload.trimmedTo", defaultValue: "Trimmed to \(length)") }
    static var uploadNoRoom: String { String(localized: "upload.noRoom", defaultValue: "No room left in your library for this clip.") }
    static var uploadStageFailed: String { String(localized: "upload.stageFailed", defaultValue: "Those videos couldn't be opened. Try again.") }
    static func uploadQueued(_ count: Int) -> String { String(localized: "upload.queued", defaultValue: "Uploading \(clipCount(count)).") }
    static var libraryFullTitle: String { String(localized: "libraryFull.title", defaultValue: "Library full") }
    static var libraryFullBody: String { String(localized: "libraryFull.body", defaultValue: "Your library has no room for more clips right now.") }
    static var trimTitle: String { String(localized: "trim.title", defaultValue: "Trim") }
    static var trimStart: String { String(localized: "trim.start", defaultValue: "Start") }
    static var trimEnd: String { String(localized: "trim.end", defaultValue: "End") }
    static var trimLength: String { String(localized: "trim.length", defaultValue: "Length") }
    static var trimWholeClip: String { String(localized: "trim.wholeClip", defaultValue: "Use the whole clip") }
    static func trimToFit(_ length: String) -> String { String(localized: "trim.toFit", defaultValue: "Trim to \(length) or less to fit your plan.") }

    static var uploadsTitle: String { String(localized: "uploads.title", defaultValue: "Uploads") }
    static func uploadsBanner(_ count: Int) -> String { String(localized: "uploads.banner", defaultValue: "Uploading \(clipCount(count))…") }
    static var uploadRemove: String { String(localized: "uploads.remove", defaultValue: "Remove") }

    static func uploadStatus(_ job: UploadJob) -> String {
        switch job.stage {
        case .needsReencode: String(localized: "uploads.status.needsReencode", defaultValue: "Finishing the trim…")
        case .waiting: String(localized: "uploads.status.waiting", defaultValue: "Waiting…")
        case .uploading: String(localized: "uploads.status.uploading", defaultValue: "Uploading · \(Int(job.progress * 100).formatted())%")
        case let .finished(outcome): uploadOutcome(outcome)
        }
    }

    static func uploadOutcome(_ outcome: UploadOutcome) -> String {
        switch outcome {
        case .uploaded: String(localized: "uploads.outcome.uploaded", defaultValue: "On your shelf")
        case .duplicate: String(localized: "uploads.outcome.duplicate", defaultValue: "Already on your shelf")
        case .tooLong: String(localized: "uploads.outcome.tooLong", defaultValue: "Too long for your plan")
        case .libraryFull: String(localized: "uploads.outcome.libraryFull", defaultValue: "Library full")
        case .needsBook: String(localized: "uploads.outcome.needsBook", defaultValue: "Its book was removed")
        case .failed: String(localized: "uploads.outcome.failed", defaultValue: "Didn't upload")
        }
    }

    // MARK: Notifications

    static var notifyUploadedTitle: String { String(localized: "notify.uploaded.title", defaultValue: "Clips added") }
    static var notifyNotUploadedTitle: String { String(localized: "notify.notUploaded.title", defaultValue: "Clips not added") }

    /// "2 on your shelf · 1 already there · 1 too long", leaving out what didn't happen.
    static func notifySummary(_ summary: BatchSummary) -> String {
        var parts: [String] = []
        let uploaded = summary.count(.uploaded)
        let duplicate = summary.count(.duplicate)
        let tooLong = summary.count(.tooLong)
        let full = summary.count(.libraryFull)
        let failed = summary.count(.failed) + summary.count(.needsBook)
        if uploaded > 0 { parts.append(String(localized: "notify.part.uploaded", defaultValue: "\(clipCount(uploaded)) on your shelf")) }
        if duplicate > 0 { parts.append(String(localized: "notify.part.duplicate", defaultValue: "\(duplicate.formatted()) already there")) }
        if tooLong > 0 { parts.append(String(localized: "notify.part.tooLong", defaultValue: "\(tooLong.formatted()) too long")) }
        if full > 0 { parts.append(String(localized: "notify.part.libraryFull", defaultValue: "\(full.formatted()) didn't fit: library full")) }
        if failed > 0 { parts.append(String(localized: "notify.part.failed", defaultValue: "\(failed.formatted()) didn't upload")) }
        return parts.joined(separator: " · ")
    }

    static var notifyReencodeTitle: String { String(localized: "notify.reencode.title", defaultValue: "Open Reelshelf to finish") }
    static var notifyReencodeBody: String { String(localized: "notify.reencode.body", defaultValue: "A trimmed clip came out a little long. Open Reelshelf and it'll finish the trim and upload it.") }

    // MARK: Share Extension

    static var shareLoading: String { String(localized: "shareExtension.loading", defaultValue: "Getting clips ready…") }
    static var shareSignInFirst: String { String(localized: "shareExtension.signInFirst", defaultValue: "Sign in to the Reelshelf app first, then share clips here.") }
    static var shareNoClips: String { String(localized: "shareExtension.noClips", defaultValue: "There are no videos here to add.") }
    static var shareDone: String { String(localized: "shareExtension.done", defaultValue: "Uploading. We'll let you know when they're on your shelf.") }

    // MARK: Settings

    static var settingsTitle: String { String(localized: "settings.title", defaultValue: "Settings") }
    static var settingsAccount: String { String(localized: "settings.account", defaultValue: "Account") }
    static var settingsEmail: String { String(localized: "settings.email", defaultValue: "Account email") }
    static var settingsAppearance: String { String(localized: "settings.appearance", defaultValue: "Appearance") }
    static var settingsTheme: String { String(localized: "settings.theme", defaultValue: "Theme") }
    static var settingsThemeSystem: String { String(localized: "settings.theme.system", defaultValue: "Match system") }
    static var settingsThemeLight: String { String(localized: "settings.theme.light", defaultValue: "Light") }
    static var settingsThemeDark: String { String(localized: "settings.theme.dark", defaultValue: "Dark") }
    static var settingsColourScheme: String { String(localized: "settings.colourScheme", defaultValue: "Colour scheme") }
    static var schemeSaveFailed: String { String(localized: "settings.colourScheme.saveFailed", defaultValue: "Couldn't save your colour scheme. Try again.") }
    static var settingsPlan: String { String(localized: "settings.plan", defaultValue: "Plan") }
    static var settingsLinkedAccounts: String { String(localized: "settings.linkedAccounts", defaultValue: "Linked accounts") }
    static var settingsDevices: String { String(localized: "settings.devices", defaultValue: "Devices") }
    static var settingsTerms: String { String(localized: "settings.terms", defaultValue: "Terms of service") }
    static var settingsPrivacy: String { String(localized: "settings.privacy", defaultValue: "Privacy policy") }
    static var settingsSignOut: String { String(localized: "settings.signOut", defaultValue: "Sign out") }
    static var settingsSignOutConfirm: String { String(localized: "settings.signOut.confirm", defaultValue: "Sign out of Reelshelf on this iPhone?") }
    static func settingsVersion(_ version: String) -> String { String(localized: "settings.version", defaultValue: "Version \(version)") }

    static func schemeName(_ scheme: ReelshelfColorScheme) -> String {
        switch scheme {
        case .stacks: String(localized: "scheme.stacks", defaultValue: "Stacks")
        case .oxblood: String(localized: "scheme.oxblood", defaultValue: "Oxblood")
        case .ink: String(localized: "scheme.ink", defaultValue: "Ink")
        case .walnut: String(localized: "scheme.walnut", defaultValue: "Walnut")
        case .graphite: String(localized: "scheme.graphite", defaultValue: "Graphite")
        }
    }

    static func schemeDescription(_ scheme: ReelshelfColorScheme) -> String {
        switch scheme {
        case .stacks: String(localized: "scheme.stacks.description", defaultValue: "The green library Reelshelf started with.")
        case .oxblood: String(localized: "scheme.oxblood.description", defaultValue: "Red-brown leather and wine, like an old reading room.")
        case .ink: String(localized: "scheme.ink.description", defaultValue: "Blue-black ink and cool slate.")
        case .walnut: String(localized: "scheme.walnut.description", defaultValue: "Dark wood shelves with brass.")
        case .graphite: String(localized: "scheme.graphite.description", defaultValue: "No tint at all, so your game covers carry the colour.")
        }
    }

    static func planName(_ tier: String) -> String { String(localized: "plan.name", defaultValue: "\(tier.capitalized) plan") }
    static func planUsage(_ used: String, _ limit: String?) -> String {
        if let limit {
            return String(localized: "plan.usage", defaultValue: "\(used) of \(limit) minutes used")
        }
        return String(localized: "plan.usage.unlimited", defaultValue: "\(used) minutes used")
    }
    static func planWindowUsage(_ used: String, _ limit: String?) -> String {
        String(localized: "plan.windowUsage", defaultValue: "\(used) of \(limit ?? "") minutes added in the last 30 days")
    }

    static var linkedPrimary: String { String(localized: "linked.primary", defaultValue: "Primary") }
    static var linkedUnlink: String { String(localized: "linked.unlink", defaultValue: "Unlink") }
    static var linkedCantUnlink: String { String(localized: "linked.cantUnlink", defaultValue: "Link another sign-in before removing this one.") }
    static func linkedLink(_ provider: String) -> String { String(localized: "linked.link", defaultValue: "Link \(provider)") }
    static func linkedDone(_ provider: String) -> String { String(localized: "linked.done", defaultValue: "\(provider) is now linked to your account.") }
    static var linkedLoadFailed: String { String(localized: "linked.loadFailed", defaultValue: "Your linked accounts didn't load.") }
    static var linkedUnlinkFailed: String { String(localized: "linked.unlinkFailed", defaultValue: "That didn't unlink. Try again.") }
    static var linkedAlreadyHasProvider: String { String(localized: "linked.providerAlreadyLinked", defaultValue: "Your account already has a sign-in from there. Unlink it first.") }
    static var linkedElsewhere: String { String(localized: "linked.linkedToAnotherAccount", defaultValue: "That sign-in already belongs to another Reelshelf account.") }
    static var linkedFailed: String { String(localized: "linked.failed", defaultValue: "Linking didn't finish, so nothing changed.") }

    static func linkFailure(_ failure: AppAuthFailure) -> String {
        switch failure {
        case .providerAlreadyLinked: linkedAlreadyHasProvider
        case .linkedToAnotherAccount: linkedElsewhere
        case .invalidAppleToken: signInAppleFailed
        default: linkedFailed
        }
    }

    static var devicesThisPhone: String { String(localized: "devices.thisPhone", defaultValue: "This iPhone") }
    static func devicesLastUsed(_ date: String) -> String { String(localized: "devices.lastUsed", defaultValue: "Last used \(date)") }
    static var devicesRemove: String { String(localized: "devices.remove", defaultValue: "Remove") }
    static var devicesLoadFailed: String { String(localized: "devices.loadFailed", defaultValue: "Your devices didn't load.") }
    static var devicesRemoveFailed: String { String(localized: "devices.removeFailed", defaultValue: "That device wasn't removed. Try again.") }

    static var deleteAccountOpen: String { String(localized: "deleteAccount.open", defaultValue: "Delete account…") }
    static var deleteAccountTitle: String { String(localized: "deleteAccount.title", defaultValue: "Delete your account?") }
    static var deleteAccountIntro: String { String(localized: "deleteAccount.intro", defaultValue: "This permanently deletes, and can't be undone:") }
    static var deleteAccountClips: String { String(localized: "deleteAccount.clips", defaultValue: "every clip you've uploaded or imported, with its tags, detections and transcripts") }
    static var deleteAccountShareLinks: String { String(localized: "deleteAccount.shareLinks", defaultValue: "your share links") }
    static var deleteAccountPlan: String { String(localized: "deleteAccount.plan", defaultValue: "your paid plan, which is cancelled straight away") }
    static var deleteAccountSignIns: String { String(localized: "deleteAccount.signIns", defaultValue: "your linked Discord, Twitch, Google and Apple sign-ins") }
    static func deleteAccountConfirm(_ phrase: String) -> String { String(localized: "deleteAccount.confirm", defaultValue: "Type \(phrase) to confirm") }
    static var deleteAccountSubmit: String { String(localized: "deleteAccount.submit", defaultValue: "Permanently delete my account") }
    static var deleteAccountFailed: String { String(localized: "deleteAccount.failed", defaultValue: "Your account couldn't be deleted. Try again.") }
}
