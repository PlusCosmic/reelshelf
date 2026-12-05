import Testing
@testable import ReelshelfCore

@Suite struct PlaybackTests {
    let av1 = PlaybackSource(url: "https://cdn/x.mp4", _type: #"video/mp4; codecs="av01.0.08M.08,opus""#, height: 1080, width: 1920, fps: 60)
    let hls = PlaybackSource(url: "https://stream/x/master.m3u8", _type: "application/vnd.apple.mpegurl")
    let h264 = PlaybackSource(url: "https://cdn/x-h264.mp4", _type: #"video/mp4; codecs="avc1.640028""#)

    @Test func playsAV1WithHardware() {
        let choice = PlaybackSelection.choose(from: [hls, av1], hardwareAV1: true, deviceFamily: .iphonePre15Pro)
        #expect(choice?.source == av1)
        #expect(choice?.fallback == nil)
    }

    @Test func fallsBackToHLSAndReportsIt() {
        let choice = PlaybackSelection.choose(from: [av1, hls], hardwareAV1: false, deviceFamily: .iphonePre15Pro)
        #expect(choice?.source == hls)
        #expect(choice?.fallback == PlaybackFallbackRequest(
            platform: "ios", deviceFamily: "iphone_pre_15pro", fpsBucket: ">30", reason: "no_decoder"
        ))
    }

    @Test func iPadsReportAsIPads() {
        let choice = PlaybackSelection.choose(from: [av1, hls], hardwareAV1: false, deviceFamily: .ipad)
        #expect(choice?.fallback?.deviceFamily == "ipad")
    }

    @Test func clipsWithoutAV1NeverReportAFallback() {
        let choice = PlaybackSelection.choose(from: [h264], hardwareAV1: false, deviceFamily: .iphonePre15Pro)
        #expect(choice?.source == h264)
        #expect(choice?.fallback == nil)
        #expect(PlaybackSelection.choose(from: [hls], hardwareAV1: false, deviceFamily: .ipad)?.fallback == nil)
        #expect(PlaybackSelection.choose(from: [], hardwareAV1: true, deviceFamily: .ipad) == nil)
    }

    @Test func bucketsFrameRates() {
        #expect(PlaybackSelection.fpsBucket(nil) == "unknown")
        #expect(PlaybackSelection.fpsBucket(0) == "unknown")
        #expect(PlaybackSelection.fpsBucket(30) == "<=30")
        #expect(PlaybackSelection.fpsBucket(60) == ">30")
    }
}

@Suite struct PlanBudgetTests {
    let free = PlanBudget(
        usedSeconds: 3000, limitSeconds: 3600, newSecondsLast30Days: 100, newSecondsLimit: 1800,
        maxClipSeconds: 120, minBillableClipSeconds: 10
    )

    @Test func remainingIsTheTighterLimit() {
        #expect(free.remainingSeconds == 600)
        var window = free
        window.newSecondsLast30Days = 1750
        #expect(window.remainingSeconds == 50)
        #expect(PlanBudget(usedSeconds: 1, limitSeconds: nil, newSecondsLast30Days: 1, newSecondsLimit: nil,
                           maxClipSeconds: nil, minBillableClipSeconds: 10).remainingSeconds == nil)
    }

    @Test func longClipsMustBeTrimmed() {
        #expect(free.decision(forDuration: 90) == .fits)
        #expect(free.decision(forDuration: 121) == .mustTrim(maxSeconds: 120))
        var nearlyFull = free
        nearlyFull.usedSeconds = 3550
        #expect(nearlyFull.decision(forDuration: 90) == .mustTrim(maxSeconds: 50))
    }

    @Test func underTenSecondsLeftIsFull() {
        var full = free
        full.usedSeconds = 3591
        #expect(full.decision(forDuration: 5) == .libraryFull)
        full.usedSeconds = 3590
        #expect(full.decision(forDuration: 5) == .fits)
    }

    @Test func shortClipsCountForTheMinimum() {
        #expect(free.billableSeconds(3.2) == 10)
        #expect(free.billableSeconds(42.1) == 43)
    }

    @Test func batchesSpendInOrder() {
        var budget = free
        budget.usedSeconds = 3400 // 200 left
        let entries = budget.decisions(forDurations: [100, 150, 200])
        #expect(entries.map(\.decision) == [.fits, .mustTrim(maxSeconds: 100), .libraryFull])
    }

    @Test func passthroughMayRunOneSecondOver() {
        #expect(!PlanBudget.needsReencode(exportedDuration: 120.9, limitSeconds: 120))
        #expect(PlanBudget.needsReencode(exportedDuration: 121.5, limitSeconds: 120))
    }
}
