import Foundation

/// A night of play runs past midnight, so a gaming session's day starts at 5am: a clip at 2am belongs to the
/// evening before. Ported from `frontend/src/shared/utils/gamingSession.ts`; evaluated in the phone's time zone.
public enum GamingSession {
    public static let dayStartsAtHour = 5

    /// The session's calendar day at local midnight, e.g. 2am on the 11th gives the 10th.
    public static func sessionDay(for date: Date, calendar: Calendar = .current) -> Date {
        var day = date
        if calendar.component(.hour, from: date) < dayStartsAtHour {
            day = calendar.date(byAdding: .day, value: -1, to: date) ?? date
        }

        return calendar.startOfDay(for: day)
    }

    /// The session a moment belongs to, as a local `YYYY-MM-DD` date.
    public static func sessionDate(for date: Date, calendar: Calendar = .current) -> String {
        let parts = calendar.dateComponents([.year, .month, .day], from: sessionDay(for: date, calendar: calendar))
        return String(format: "%04d-%02d-%02d", parts.year ?? 0, parts.month ?? 0, parts.day ?? 0)
    }

    /// When the session a moment belongs to begins and ends: 5am on its day to 5am the next.
    public static func bounds(for date: Date, calendar: Calendar = .current) -> (start: Date, end: Date) {
        let day = sessionDay(for: date, calendar: calendar)
        let start = calendar.date(byAdding: .hour, value: dayStartsAtHour, to: day) ?? day
        let nextDay = calendar.date(byAdding: .day, value: 1, to: day) ?? day
        let end = calendar.date(byAdding: .hour, value: dayStartsAtHour, to: nextDay) ?? nextDay
        return (start, end)
    }
}

/// Clips from one gaming night, newest night first.
public struct GamingNight<Item: Sendable>: Sendable, Identifiable {
    /// The session's local `YYYY-MM-DD`.
    public var id: String
    /// Local midnight of the session's day.
    public var day: Date
    public var items: [Item]
}

public extension GamingSession {
    /// Groups items (already newest first) into nights, keeping their order within each night.
    static func group<Item: Sendable>(
        _ items: [Item],
        calendar: Calendar = .current,
        date: (Item) -> Date
    ) -> [GamingNight<Item>] {
        var nights: [GamingNight<Item>] = []
        var index: [String: Int] = [:]
        for item in items {
            let moment = date(item)
            let key = sessionDate(for: moment, calendar: calendar)
            if let position = index[key] {
                nights[position].items.append(item)
            } else {
                index[key] = nights.count
                nights.append(GamingNight(id: key, day: sessionDay(for: moment, calendar: calendar), items: [item]))
            }
        }

        return nights.sorted { $0.day > $1.day }
    }
}
