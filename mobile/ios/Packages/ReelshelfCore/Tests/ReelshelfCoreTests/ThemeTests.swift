import Foundation
import Testing
@testable import ReelshelfCore

/// The repository root, from this file's path.
let repoRoot = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent() // ReelshelfCoreTests
    .deletingLastPathComponent() // Tests
    .deletingLastPathComponent() // ReelshelfCore
    .deletingLastPathComponent() // Packages
    .deletingLastPathComponent() // ios
    .deletingLastPathComponent() // mobile
    .deletingLastPathComponent()

@Suite struct ThemeTests {
    /// The desktop app's tokens are checked against the site's CSS (desktop/app/tests/theme.rs); Stacks here must
    /// match them too.
    @Test func stacksMatchesTheDesktopTheme() throws {
        let data = try Data(contentsOf: repoRoot.appendingPathComponent("desktop/app/theme/reelshelf.json"))
        let theme = try #require(try JSONSerialization.jsonObject(with: data) as? [String: Any])
        for (mode, dark) in [("light", false), ("dark", true)] {
            let expected = try #require(theme[mode] as? [String: String])
            let tokens = ReelshelfPalette.tokens(for: .stacks, dark: dark)
            let pairs: [(String, String)] = [
                ("bg", tokens.bg), ("bg-soft", tokens.bgSoft), ("surface", tokens.surface), ("fg", tokens.fg),
                ("fg-soft", tokens.fgSoft), ("line", tokens.line), ("track-bg", tokens.trackBg),
                ("accent", tokens.accent), ("accent-ink", tokens.accentInk), ("fill", tokens.fill),
                ("fill-ink", tokens.fillInk), ("danger", tokens.danger), ("warning", tokens.warning),
                ("shadow", tokens.shadow), ("case-back", tokens.caseBack), ("case-upright", tokens.caseUpright),
                ("plank-top", tokens.plankTop), ("plank-front", tokens.plankFront),
                ("empty-cloth", tokens.emptyCloth),
            ]
            for (name, value) in pairs {
                #expect(expected[name] == value, "\(mode) \(name)")
            }
        }
    }

    /// The bookcase tokens of every scheme come from frontend/src/styles/reelshelf.css.
    @Test(arguments: ReelshelfColorScheme.allCases)
    func bookcaseMatchesTheSiteCSS(_ scheme: ReelshelfColorScheme) throws {
        let css = try String(contentsOf: repoRoot.appendingPathComponent("frontend/src/styles/reelshelf.css"), encoding: .utf8)
        for dark in [false, true] {
            let selector = dark
                ? "[data-color-scheme=\"\(scheme.rawValue)\"][data-theme=\"dark\"] {"
                : "[data-color-scheme=\"\(scheme.rawValue)\"]:not([data-theme=\"dark\"]) {"
            let start = try #require(css.range(of: selector))
            let block = css[start.upperBound...].prefix { $0 != "}" }
            func value(_ name: String) -> String? {
                block.split(separator: "\n").first { $0.contains("--\(name):") }
                    .map { $0.split(separator: ":")[1].trimmingCharacters(in: CharacterSet(charactersIn: " ;")) }
            }

            let tokens = ReelshelfPalette.tokens(for: scheme, dark: dark)
            #expect(value("case-back") == tokens.caseBack)
            #expect(value("case-upright") == tokens.caseUpright)
            #expect(value("plank-top") == tokens.plankTop)
            #expect(value("plank-front") == tokens.plankFront)
            #expect(value("empty-cloth") == tokens.emptyCloth)
        }
    }

    @Test(arguments: ReelshelfColorScheme.allCases)
    func everyTokenIsHex(_ scheme: ReelshelfColorScheme) {
        for dark in [false, true] {
            let tokens = ReelshelfPalette.tokens(for: scheme, dark: dark)
            for child in Mirror(reflecting: tokens).children {
                #expect(RGBA(hex: child.value as? String ?? "") != nil, "\(scheme) \(child.label ?? "")")
            }
        }
    }

    @Test func schemeNamesFollowTheAPI() {
        #expect(ReelshelfColorScheme.allCases.map(\.rawValue) == ["stacks", "oxblood", "ink", "walnut", "graphite"])
        #expect(ReelshelfColorScheme(apiValue: " Walnut ") == .walnut)
        #expect(ReelshelfColorScheme(apiValue: "neon") == .stacks)
        #expect(ReelshelfColorScheme(apiValue: nil) == .stacks)
    }

    @Test func readsHex() {
        #expect(RGBA(hex: "#ffffff") == RGBA(red: 1, green: 1, blue: 1))
        #expect(RGBA(hex: "#000") == RGBA(red: 0, green: 0, blue: 0))
        #expect(RGBA(hex: "#0000002e")?.alpha == Double(0x2e) / 255)
        #expect(RGBA(hex: "red") == nil)
    }
}

@Suite struct BookStyleTests {
    /// Expected values come from frontend/src/shared/utils/bookStyle.ts.
    @Test func hashesLikeTheSite() {
        #expect(BookStyle.hashBookID("") == 0)
        #expect(BookStyle.hashBookID("a") == 97)
        #expect(BookStyle.hashBookID("0b5a3c55-58c7-4bd4-8f38-a8b0a2f1d001") == 941_178_256)
        #expect(BookStyle.hashBookID("Apex Legends") == 1_542_098_184)
        #expect(BookStyle.hashBookID("ゲーム😀") == 383_868_775)
        #expect(BookStyle.defaultCloth(id: "a") == "#3f5a4a")
        #expect(BookStyle.defaultCloth(id: "ゲーム😀") == "#7a6a4f")
    }

    @Test func bindsLikeTheSite() {
        #expect(BookStyle.binding(id: "x", clothColor: "#f0e6d2") == BookBinding(cloth: "#f0e6d2", ink: "#13261c", light: true))
        #expect(BookStyle.binding(id: "x", clothColor: "#1f6b45") == BookBinding(cloth: "#1f6b45", ink: "#f4f7f4", light: false))
        #expect(BookStyle.binding(id: "x", clothColor: "#ABCDEF").light)
        #expect(BookStyle.binding(id: "x", clothColor: "nope") == BookBinding(cloth: "#6b4f3a", ink: "#f4f7f4", light: false))
        #expect(BookStyle.binding(id: "x", clothColor: nil).cloth == "#6b4f3a")
    }

    @Test func splitsSeriesOntoItsOwnLine() {
        #expect(BookStyle.spineTitle("Call of Duty: Warzone") == ("Call of Duty", "Warzone"))
        #expect(BookStyle.spineTitle("Halo: Reach") == (nil, "Halo: Reach"))
    }

    @Test func formatsDurations() {
        #expect(BookStyle.formatDuration(59.9) == "0:59")
        #expect(BookStyle.formatDuration(61) == "1:01")
        #expect(BookStyle.formatDuration(3725) == "1:02:05")
        #expect(BookStyle.formatDuration(-4) == "0:00")
    }

    @Test func computesSpineSizesAndShelfDurations() {
        let empty = BookStyle.spineSize(id: "a", clipCount: 0)
        let full = BookStyle.spineSize(id: "a", clipCount: 300)
        #expect(empty.width == 46)
        #expect(full.width == 64)
        #expect(empty.height == full.height)
        #expect((114.0 ... 141.0).contains(empty.height))

        #expect(BookStyle.formatShelfDuration(0) == "0 min")
        #expect(BookStyle.formatShelfDuration(42) == "< 1 min")
        #expect(BookStyle.formatShelfDuration(48 * 60) == "48 min")
        #expect(BookStyle.formatShelfDuration(3600) == "1 hr")
        #expect(BookStyle.formatShelfDuration(18 * 3600 + 40 * 60) == "18 hr 40 min")
    }
}

@Suite struct GamingSessionTests {
    var calendar: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Europe/London")!
        return calendar
    }

    func date(_ text: String) -> Date {
        let formatter = DateFormatter()
        formatter.calendar = calendar
        formatter.timeZone = calendar.timeZone
        formatter.dateFormat = "yyyy-MM-dd HH:mm"
        return formatter.date(from: text)!
    }

    @Test func nightRunsUntilFiveInTheMorning() {
        #expect(GamingSession.sessionDate(for: date("2026-12-11 02:00"), calendar: calendar) == "2026-12-10")
        #expect(GamingSession.sessionDate(for: date("2026-12-11 04:59"), calendar: calendar) == "2026-12-10")
        #expect(GamingSession.sessionDate(for: date("2026-12-11 05:00"), calendar: calendar) == "2026-12-11")
        #expect(GamingSession.sessionDate(for: date("2026-12-10 23:30"), calendar: calendar) == "2026-12-10")
    }

    @Test func boundsAreFiveToFive() {
        let bounds = GamingSession.bounds(for: date("2026-12-11 02:00"), calendar: calendar)
        #expect(bounds.start == date("2026-12-10 05:00"))
        #expect(bounds.end == date("2026-12-11 05:00"))
    }

    @Test func groupsClipsByNightNewestFirst() {
        let clips = ["2026-12-11 02:00", "2026-12-10 22:00", "2026-12-09 21:00", "2026-12-11 20:00"].map(date)
        let nights = GamingSession.group(clips, calendar: calendar) { $0 }
        #expect(nights.map(\.id) == ["2026-12-11", "2026-12-10", "2026-12-09"])
        #expect(nights[1].items.count == 2)
    }
}
