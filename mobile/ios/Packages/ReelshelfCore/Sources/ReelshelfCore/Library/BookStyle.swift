import Foundation

/// How a game's book is bound on the shelf, ported from `frontend/src/shared/utils/bookStyle.ts` so the phone
/// shows the same cloth the site does.
public struct BookBinding: Equatable, Sendable {
    /// Cloth colour: the cover-derived one from the API, else a default cloth for the book.
    public var cloth: String
    /// Title ink that reads on the cloth.
    public var ink: String
    /// True for pale cloth, which takes dark ink.
    public var light: Bool
}

/// Mobile shelf dimensions for a standing book spine.
public struct ShelfSpineSize: Equatable, Sendable {
    public var width: Double
    public var height: Double

    public init(width: Double, height: Double) {
        self.width = width
        self.height = height
    }
}

public enum BookStyle {
    static let defaultCloths = [
        "#6b4f3a", "#3f5a4a", "#4a4f6b", "#6b3f45", "#5c5a3a", "#3f5660", "#5e4a66", "#7a6a4f",
    ]

    static let darkInk = "#13261c"
    static let lightInk = "#f4f7f4"

    /// `hash * 31 + charCodeAt(0)` over each code point, kept to 32 bits, as the site computes it.
    public static func hashBookID(_ text: String) -> UInt32 {
        var hash: UInt32 = 0
        for scalar in text.unicodeScalars {
            // JavaScript's `for…of` walks code points and `charCodeAt(0)` reads the first UTF-16 unit of each.
            let unit = UInt32(String(scalar).utf16.first ?? 0)
            hash = hash &* 31 &+ unit
        }
        return hash
    }

    /// The same book always gets the same default cloth.
    public static func defaultCloth(id: String) -> String {
        defaultCloths[Int(hashBookID(id) % UInt32(defaultCloths.count))]
    }

    /// The binding for a book with this id and the API's `cloth_color`, if any.
    public static func binding(id: String, clothColor: String?) -> BookBinding {
        let cloth: String
        if let clothColor, isHexColor(clothColor) {
            cloth = clothColor
        } else {
            cloth = defaultCloth(id: id)
        }

        let luminance = relativeLuminance(cloth)
        let light = contrast(luminance, relativeLuminance(darkInk)) > contrast(luminance, relativeLuminance(lightInk))
        return BookBinding(cloth: cloth, ink: light ? darkInk : lightInk, light: light)
    }

    /// A series prefix on its own line of the spine: "Call of Duty: Warzone" reads as "Call of Duty" over "Warzone".
    public static func spineTitle(_ name: String) -> (series: String?, title: String) {
        guard let split = name.range(of: ": "), split.lowerBound > name.startIndex, name.count > 18 else {
            return (nil, name)
        }

        return (String(name[..<split.lowerBound]), String(name[split.upperBound...]))
    }

    /// Standing spine size on a phone shelf: busier games are thicker, heights vary deterministically like a real shelf.
    public static func spineSize(id: String, clipCount: Int) -> ShelfSpineSize {
        let clamped = Double(min(max(clipCount, 0), 300))
        let fullness = sqrt(clamped / 300.0)
        let width = (46.0 + 18.0 * fullness).rounded()
        let height = 114.0 + Double(hashBookID(id) % 28)
        return ShelfSpineSize(width: width, height: height)
    }

    /// `m:ss`, or `h:mm:ss` from an hour.
    public static func formatDuration(_ seconds: Double) -> String {
        let safe = max(0, Int(seconds.rounded(.down)))
        let hours = safe / 3600
        let minutes = (safe % 3600) / 60
        let secs = safe % 60
        if hours > 0 {
            return String(format: "%d:%02d:%02d", hours, minutes, secs)
        }

        return String(format: "%d:%02d", minutes, secs)
    }

    /// Short total duration for the shelf header ("48 min", "18 hr 40 min", "< 1 min").
    public static func formatShelfDuration(_ seconds: Int64) -> String {
        if seconds <= 0 { return "0 min" }
        if seconds < 60 { return "< 1 min" }
        let totalMinutes = seconds / 60
        let hours = totalMinutes / 60
        let minutes = totalMinutes % 60
        if hours == 0 { return "\(totalMinutes) min" }
        if minutes == 0 { return "\(hours) hr" }
        return "\(hours) hr \(minutes) min"
    }

    static func isHexColor(_ value: String) -> Bool {
        value.count == 7 && value.hasPrefix("#") && value.dropFirst().allSatisfy(\.isHexDigit)
    }

    static func relativeLuminance(_ hex: String) -> Double {
        guard let rgba = RGBA(hex: hex) else { return 0 }
        func channel(_ value: Double) -> Double {
            value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4)
        }

        return 0.2126 * channel(rgba.red) + 0.7152 * channel(rgba.green) + 0.0722 * channel(rgba.blue)
    }

    static func contrast(_ a: Double, _ b: Double) -> Double {
        (max(a, b) + 0.05) / (min(a, b) + 0.05)
    }
}
