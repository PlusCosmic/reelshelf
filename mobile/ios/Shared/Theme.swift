import ReelshelfCore
import SwiftUI

extension Color {
    /// A colour from `#rrggbb` or `#rrggbbaa`; clear for anything else.
    init(hex: String) {
        let rgba = RGBA(hex: hex) ?? RGBA(red: 0, green: 0, blue: 0, alpha: 0)
        self.init(.sRGB, red: rgba.red, green: rgba.green, blue: rgba.blue, opacity: rgba.alpha)
    }
}

/// The colours of the account's scheme in the current light or dark mode.
struct Palette: Equatable {
    let tokens: ThemeTokens

    var bg: Color { Color(hex: tokens.bg) }
    var bgSoft: Color { Color(hex: tokens.bgSoft) }
    var surface: Color { Color(hex: tokens.surface) }
    var fg: Color { Color(hex: tokens.fg) }
    var fgSoft: Color { Color(hex: tokens.fgSoft) }
    var line: Color { Color(hex: tokens.line) }
    var trackBg: Color { Color(hex: tokens.trackBg) }
    var accent: Color { Color(hex: tokens.accent) }
    var accentInk: Color { Color(hex: tokens.accentInk) }
    var fill: Color { Color(hex: tokens.fill) }
    var fillInk: Color { Color(hex: tokens.fillInk) }
    var danger: Color { Color(hex: tokens.danger) }
    var warning: Color { Color(hex: tokens.warning) }
    var info: Color { Color(hex: tokens.info) }
    var shadow: Color { Color(hex: tokens.shadow) }
    var caseBack: Color { Color(hex: tokens.caseBack) }
    var caseUpright: Color { Color(hex: tokens.caseUpright) }
    var plankTop: Color { Color(hex: tokens.plankTop) }
    var plankFront: Color { Color(hex: tokens.plankFront) }
    var emptyCloth: Color { Color(hex: tokens.emptyCloth) }
    var tipBg: Color { Color(hex: tokens.tipBg) }
    var tipInk: Color { Color(hex: tokens.tipInk) }

    static func of(_ scheme: ReelshelfColorScheme, dark: Bool) -> Palette {
        Palette(tokens: ReelshelfPalette.tokens(for: scheme, dark: dark))
    }
}

private struct PaletteKey: EnvironmentKey {
    static let defaultValue = Palette.of(.stacks, dark: false)
}

extension EnvironmentValues {
    var palette: Palette {
        get { self[PaletteKey.self] }
        set { self[PaletteKey.self] = newValue }
    }
}

/// Applies the account's colour scheme and the phone's appearance choice to a view tree.
struct ReelshelfThemed: ViewModifier {
    let scheme: ReelshelfColorScheme
    let appearance: ReelshelfAppearance
    @Environment(\.colorScheme) private var systemScheme

    func body(content: Content) -> some View {
        let dark: Bool = switch appearance {
        case .system: systemScheme == .dark
        case .light: false
        case .dark: true
        }
        let palette = Palette.of(scheme, dark: dark)
        content
            .environment(\.palette, palette)
            .tint(palette.accent)
            .foregroundStyle(palette.fg)
            .preferredColorScheme(appearance.colorScheme)
    }
}

extension ReelshelfAppearance {
    var colorScheme: ColorScheme? {
        switch self {
        case .system: nil
        case .light: .light
        case .dark: .dark
        }
    }
}

extension View {
    func reelshelfTheme(_ scheme: ReelshelfColorScheme, appearance: ReelshelfAppearance) -> some View {
        modifier(ReelshelfThemed(scheme: scheme, appearance: appearance))
    }
}

/// Type styles: a serif for display titles (the site's Fraunces), the system sans for everything else.
enum Typography {
    static let display = Font.system(.largeTitle, design: .serif).weight(.semibold)
    static let title = Font.system(.title2, design: .serif).weight(.semibold)
    static let eyebrow = Font.caption.weight(.semibold)
}
