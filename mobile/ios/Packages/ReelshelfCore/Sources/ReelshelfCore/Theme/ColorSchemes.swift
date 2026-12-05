import Foundation

/// The colour schemes an account can pick (Settings → Appearance), named as the API names them
/// (`api/Users/ColorSchemes.cs`). Unknown or missing values read as ``stacks``.
public enum ReelshelfColorScheme: String, CaseIterable, Codable, Sendable, Identifiable {
    case stacks
    case oxblood
    case ink
    case walnut
    case graphite

    public static let `default`: ReelshelfColorScheme = .stacks

    public var id: String { rawValue }

    /// What a stored or sent value means: a known scheme, ignoring case and surrounding space, else the default.
    public init(apiValue: String?) {
        let candidate = apiValue?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
        self = ReelshelfColorScheme(rawValue: candidate) ?? .default
    }
}

/// Light, dark, or whatever the phone is set to. Kept on the phone, like the site's per-browser theme.
public enum ReelshelfAppearance: String, CaseIterable, Codable, Sendable, Identifiable {
    case system
    case light
    case dark

    public var id: String { rawValue }
}

/// One scheme's colours in light or dark, as `#rrggbb` (or `#rrggbbaa`) hex. The shared tokens come from
/// `@pluscosmic/ui`'s `tokens.css`, the bookcase tokens from `frontend/src/styles/reelshelf.css`, and danger and
/// warning (which `tokens.css` writes in oklch) from `desktop/app/theme/reelshelf.json`.
public struct ThemeTokens: Equatable, Sendable {
    public var bg: String
    public var bgSoft: String
    public var surface: String
    public var fg: String
    public var fgSoft: String
    public var line: String
    public var trackBg: String
    public var accent: String
    public var accentInk: String
    public var fill: String
    public var fillInk: String
    public var danger: String
    public var warning: String
    public var shadow: String
    public var scrim: String
    public var tipBg: String
    public var tipInk: String
    public var info: String
    public var caseBack: String
    public var caseUpright: String
    public var plankTop: String
    public var plankFront: String
    public var emptyCloth: String
}

public enum ReelshelfPalette {
    private static let lightDanger = "#b63132"
    private static let lightWarning = "#d98b09"
    private static let darkDanger = "#f47b74"
    private static let darkWarning = "#f2af48"

    /// The scheme's colours for light (`dark == false`) or dark.
    public static func tokens(for scheme: ReelshelfColorScheme, dark: Bool) -> ThemeTokens {
        switch (scheme, dark) {
        case (.stacks, false):
            ThemeTokens(
                bg: "#eef2ee", bgSoft: "#e3eae4", surface: "#f8faf8", fg: "#13261c", fgSoft: "#4a5f53",
                line: "#d3dcd4", trackBg: "#c3cfc5", accent: "#1f6b45", accentInk: "#185a39", fill: "#1f6b45",
                fillInk: "#ffffff", danger: lightDanger, warning: lightWarning, shadow: "#14301f", scrim: "#06100b",
                tipBg: "#13261c", tipInk: "#eef2ee", info: "#3f6a96",
                caseBack: "#dfe7e0", caseUpright: "#bfccc1", plankTop: "#c9d6cb", plankFront: "#9fb2a3",
                emptyCloth: "#e9efea"
            )
        case (.stacks, true):
            ThemeTokens(
                bg: "#13241c", bgSoft: "#182c22", surface: "#1a3326", fg: "#e4ebe6", fgSoft: "#a3b5aa",
                line: "#26392f", trackBg: "#2e493a", accent: "#8fc9a4", accentInk: "#b5ddc3", fill: "#2f7d52",
                fillInk: "#ffffff", danger: darkDanger, warning: darkWarning, shadow: "#000000", scrim: "#06100b",
                tipBg: "#e4ebe6", tipInk: "#13241c", info: "#9fb7d6",
                caseBack: "#0c1813", caseUpright: "#213a2d", plankTop: "#3d5e4b", plankFront: "#27412f",
                emptyCloth: "#10201a"
            )
        case (.oxblood, false):
            ThemeTokens(
                bg: "#f3eeed", bgSoft: "#ebe2e0", surface: "#faf7f6", fg: "#2a1517", fgSoft: "#64494b",
                line: "#e0d3d1", trackBg: "#d2c0be", accent: "#8c2f39", accentInk: "#74242d", fill: "#8c2f39",
                fillInk: "#ffffff", danger: lightDanger, warning: lightWarning, shadow: "#301418", scrim: "#100607",
                tipBg: "#2a1517", tipInk: "#f3eeed", info: "#3f6a96",
                caseBack: "#e8dcda", caseUpright: "#cdb7b4", plankTop: "#d6c3c0", plankFront: "#b0928e",
                emptyCloth: "#efe6e4"
            )
        case (.oxblood, true):
            ThemeTokens(
                bg: "#241517", bgSoft: "#2b191c", surface: "#331e21", fg: "#efe3e2", fgSoft: "#bba3a3",
                line: "#3e2729", trackBg: "#4d3033", accent: "#e59aa0", accentInk: "#f2bfc2", fill: "#9b3a44",
                fillInk: "#ffffff", danger: darkDanger, warning: darkWarning, shadow: "#000000", scrim: "#100607",
                tipBg: "#efe3e2", tipInk: "#241517", info: "#9fb7d6",
                caseBack: "#170c0e", caseUpright: "#432a2d", plankTop: "#6a4246", plankFront: "#45292c",
                emptyCloth: "#1c1012"
            )
        case (.ink, false):
            ThemeTokens(
                bg: "#edf0f5", bgSoft: "#e1e6ee", surface: "#f8f9fb", fg: "#131c2e", fgSoft: "#4b566b",
                line: "#d2d9e4", trackBg: "#c0c9d7", accent: "#2a4f8f", accentInk: "#213f74", fill: "#2a4f8f",
                fillInk: "#ffffff", danger: lightDanger, warning: lightWarning, shadow: "#142038", scrim: "#060a12",
                tipBg: "#131c2e", tipInk: "#edf0f5", info: "#2f7a74",
                caseBack: "#dde3ec", caseUpright: "#bcc6d6", plankTop: "#c8d1de", plankFront: "#9aa8be",
                emptyCloth: "#e8ecf2"
            )
        case (.ink, true):
            ThemeTokens(
                bg: "#121a2a", bgSoft: "#172033", surface: "#1b263c", fg: "#e3e8f0", fgSoft: "#a2adc0",
                line: "#26324a", trackBg: "#2f3d59", accent: "#9cb7e8", accentInk: "#c3d4f3", fill: "#3561a8",
                fillInk: "#ffffff", danger: darkDanger, warning: darkWarning, shadow: "#000000", scrim: "#060a12",
                tipBg: "#e3e8f0", tipInk: "#121a2a", info: "#8fd0c6",
                caseBack: "#0b111d", caseUpright: "#24304a", plankTop: "#3d4d6e", plankFront: "#27334c",
                emptyCloth: "#0f1625"
            )
        case (.walnut, false):
            ThemeTokens(
                bg: "#eeece8", bgSoft: "#e4e0d9", surface: "#f8f7f4", fg: "#241c13", fgSoft: "#5e5346",
                line: "#d8d2c8", trackBg: "#c9c0b2", accent: "#7f5810", accentInk: "#6a4a0d", fill: "#5c3f26",
                fillInk: "#ffffff", danger: lightDanger, warning: lightWarning, shadow: "#2c2012", scrim: "#0d0905",
                tipBg: "#241c13", tipInk: "#eeece8", info: "#3f6a96",
                caseBack: "#e2dcd2", caseUpright: "#a5835f", plankTop: "#b08a62", plankFront: "#7a5a3c",
                emptyCloth: "#ebe7e0"
            )
        case (.walnut, true):
            ThemeTokens(
                bg: "#1c1712", bgSoft: "#221c16", surface: "#2a221a", fg: "#ece5da", fgSoft: "#b4a794",
                line: "#362c22", trackBg: "#45382b", accent: "#d9b064", accentInk: "#ecd29a", fill: "#8a6230",
                fillInk: "#ffffff", danger: darkDanger, warning: darkWarning, shadow: "#000000", scrim: "#0d0905",
                tipBg: "#ece5da", tipInk: "#1c1712", info: "#9fb7d6",
                caseBack: "#120e0a", caseUpright: "#4a3828", plankTop: "#7a5a3c", plankFront: "#4f3a27",
                emptyCloth: "#17120e"
            )
        case (.graphite, false):
            ThemeTokens(
                bg: "#eff0f1", bgSoft: "#e4e6e8", surface: "#f9fafa", fg: "#16191c", fgSoft: "#50575e",
                line: "#d6d9dc", trackBg: "#c4c8cc", accent: "#2e363d", accentInk: "#1f262c", fill: "#262d33",
                fillInk: "#ffffff", danger: lightDanger, warning: lightWarning, shadow: "#181c20", scrim: "#08090a",
                tipBg: "#16191c", tipInk: "#eff0f1", info: "#3f6a96",
                caseBack: "#e1e3e5", caseUpright: "#c3c7cb", plankTop: "#cdd0d3", plankFront: "#9da3a9",
                emptyCloth: "#eaecee"
            )
        case (.graphite, true):
            ThemeTokens(
                bg: "#141618", bgSoft: "#191c1f", surface: "#1f2326", fg: "#e6e8ea", fgSoft: "#a3a9ae",
                line: "#2a2f33", trackBg: "#353b40", accent: "#d3d8dc", accentInk: "#eef1f3", fill: "#e6e8ea",
                fillInk: "#141618", danger: darkDanger, warning: darkWarning, shadow: "#000000", scrim: "#08090a",
                tipBg: "#e6e8ea", tipInk: "#141618", info: "#9fb7d6",
                caseBack: "#0c0d0f", caseUpright: "#2c3135", plankTop: "#4a5157", plankFront: "#30353a",
                emptyCloth: "#111315"
            )
        }
    }
}

/// An sRGB colour read from `#rgb`, `#rrggbb` or `#rrggbbaa`, with components from 0 to 1.
public struct RGBA: Equatable, Sendable {
    public var red: Double
    public var green: Double
    public var blue: Double
    public var alpha: Double

    public init(red: Double, green: Double, blue: Double, alpha: Double = 1) {
        self.red = red
        self.green = green
        self.blue = blue
        self.alpha = alpha
    }

    /// The colour, or nil for anything that isn't hex.
    public init?(hex: String) {
        var text = hex.trimmingCharacters(in: .whitespaces)
        guard text.hasPrefix("#") else { return nil }
        text.removeFirst()
        if text.count == 3 {
            text = text.map { "\($0)\($0)" }.joined()
        }

        guard text.count == 6 || text.count == 8, let value = UInt64(text, radix: 16) else { return nil }
        let hasAlpha = text.count == 8
        let shift: UInt64 = hasAlpha ? 8 : 0
        red = Double((value >> (16 + shift)) & 0xff) / 255
        green = Double((value >> (8 + shift)) & 0xff) / 255
        blue = Double((value >> shift) & 0xff) / 255
        alpha = hasAlpha ? Double(value & 0xff) / 255 : 1
    }
}
