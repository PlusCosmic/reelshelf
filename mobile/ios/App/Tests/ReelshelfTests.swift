import Foundation
import ReelshelfCore
import SwiftUI
import Testing
@testable import Reelshelf

@MainActor
@Suite struct StringsTests {
    /// Every entry resolves from the compiled catalog, so the app never shows a key.
    @Test func entriesComeFromTheCatalog() {
        let samples: [(key: String, value: String)] = [
            ("signIn.title", L10n.signInTitle),
            ("signIn.eyebrow", L10n.signInEyebrow),
            ("tab.bin", L10n.tabBin),
            ("libraryFull.title", L10n.libraryFullTitle),
            ("saveToPhotos.title", L10n.saveToPhotosTitle),
            ("signIn.continueWith", L10n.signInContinueWith("Apple")),
            ("common.clips.other", L10n.clipCount(3)),
            ("shelf.summary", L10n.shelfSummary(games: 4, clips: 64, duration: "48 min")),
            ("shelf.newCount", L10n.newCount(3)),
            ("shelf.bookPulledOut", L10n.shelfBookPulledOut("Peak")),
            ("banner.putBack", L10n.bannerPutBack),
            ("bin.intro", L10n.binIntro(28)),
        ]
        for sample in samples {
            #expect(sample.value != sample.key, "\(sample.value) fell back to its catalog key")
        }
        #expect(L10n.signInTitle == "Open your shelf.")
        #expect(L10n.signInContinueWith("Apple") == "Continue with Apple")
        #expect(L10n.clipCount(1) == "1 clip")
        #expect(L10n.tabBin == "Bin")
    }

    @Test func summarisesABatchInOneLine() {
        var uploaded = UploadJob(batchID: UUID(), title: "a", fileName: "a.mov", stagedFile: "x", fileSize: 1,
                                 durationSeconds: 1, recordedAt: .now, gameCategoryID: UUID())
        uploaded.stage = .finished(.uploaded)
        var duplicate = uploaded
        duplicate.stage = .finished(.duplicate)
        let line = L10n.notifySummary(BatchSummary(jobs: [uploaded, uploaded, duplicate]))
        #expect(line == "2 clips on your shelf · 1 already there")
    }
}

@MainActor
@Suite struct UploadSheetTests {
    func clip(_ seconds: Double) -> StagedClip {
        StagedClip(id: UUID(), stagedPath: "Staged/x.mov", fileName: "Clutch.mov",
                   info: ClipMediaInfo(duration: seconds, recordedAt: .now, fileSize: 10))
    }

    let budget = PlanBudget(usedSeconds: 0, limitSeconds: 600, newSecondsLast30Days: 0, newSecondsLimit: nil,
                            maxClipSeconds: 120, minBillableClipSeconds: 10)

    @Test func longClipsNeedTrimmingBeforeSending() {
        let long = clip(180)
        let model = UploadSheetModel(clips: [clip(30), long], books: [], bookID: UUID().uuidString, budget: budget)
        #expect(model.firstNeedingTrim?.id == long.id)
        #expect(!model.canSend)
        model.trims[long.id] = TrimRange(start: 10, end: 130)
        #expect(model.firstNeedingTrim == nil)
        #expect(model.canSend)
        #expect(model.plans().map(\.trim) == [nil, TrimRange(start: 10, end: 130)])
        #expect(model.plans().last?.limitSeconds == 120)
    }

    @Test func fullLibraryShowsLibraryFull() {
        var full = budget
        full.usedSeconds = 595
        let model = UploadSheetModel(clips: [clip(30)], books: [], bookID: nil, budget: full)
        #expect(model.libraryFull)
    }

    @Test func titlesDefaultToTheFileName() {
        let model = UploadSheetModel(clips: [clip(30)], books: [], bookID: UUID().uuidString, budget: nil)
        #expect(model.plans().first?.title == "Clutch")
    }
}

@Suite struct ThemeTests {
    @Test func paletteFollowsTheScheme() {
        #expect(Palette.of(.walnut, dark: false).tokens.fill == "#5c3f26")
        #expect(Palette.of(.graphite, dark: true).tokens.fillInk == "#141618")
    }
}
