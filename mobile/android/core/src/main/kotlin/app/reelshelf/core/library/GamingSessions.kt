package app.reelshelf.core.library

import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.ZonedDateTime

/**
 * A night of play runs past midnight, so a gaming session's day starts at 5am: a clip at 2am belongs to the evening
 * before. A port of `frontend/src/shared/utils/gamingSession.ts`, in the phone's time zone.
 */
object GamingSessions {
    const val DAY_STARTS_AT_HOUR = 5

    /** The session's calendar day: 2am on the 11th gives the 10th. */
    fun sessionDay(instant: Instant, zone: ZoneId): LocalDate {
        val local = instant.atZone(zone)
        val date = local.toLocalDate()
        return if (local.hour < DAY_STARTS_AT_HOUR) date.minusDays(1) else date
    }

    /** When the session [instant] belongs to begins and ends: 5am on its day to 5am the next. */
    fun bounds(instant: Instant, zone: ZoneId): SessionBounds {
        val day = sessionDay(instant, zone)
        val start = ZonedDateTime.of(day.atTime(DAY_STARTS_AT_HOUR, 0), zone).toInstant()
        val end = ZonedDateTime.of(day.plusDays(1).atTime(DAY_STARTS_AT_HOUR, 0), zone).toInstant()
        return SessionBounds(day, start, end)
    }

    /**
     * Groups [items] into sessions by game and session day, keeping the order the items came in (newest first from
     * the API), so each group sits where its first clip did.
     */
    fun <T> group(
        items: List<T>,
        zone: ZoneId,
        gameId: (T) -> String,
        recordedAt: (T) -> Instant,
    ): List<GamingSession<T>> {
        val groups = LinkedHashMap<Pair<String, LocalDate>, MutableList<T>>()
        for (item in items) {
            val key = gameId(item) to sessionDay(recordedAt(item), zone)
            groups.getOrPut(key) { mutableListOf() }.add(item)
        }
        return groups.map { (key, clips) -> GamingSession(key.first, key.second, clips) }
    }
}

data class SessionBounds(val day: LocalDate, val start: Instant, val end: Instant)

data class GamingSession<T>(val gameId: String, val day: LocalDate, val items: List<T>)
