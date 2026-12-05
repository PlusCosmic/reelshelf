package app.reelshelf.core.library

import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId

class GamingSessionsTest {
    private val london = ZoneId.of("Europe/London")

    private fun at(text: String): Instant = LocalDateTime.parse(text).atZone(london).toInstant()

    @Test
    fun `the small hours belong to the evening before`() {
        assertEquals(LocalDate.of(2026, 3, 10), GamingSessions.sessionDay(at("2026-03-11T02:00"), london))
        assertEquals(LocalDate.of(2026, 3, 10), GamingSessions.sessionDay(at("2026-03-11T04:59:59"), london))
        assertEquals(LocalDate.of(2026, 3, 11), GamingSessions.sessionDay(at("2026-03-11T05:00"), london))
        assertEquals(LocalDate.of(2026, 3, 11), GamingSessions.sessionDay(at("2026-03-11T23:30"), london))
    }

    @Test
    fun `bounds run 5am to 5am`() {
        val bounds = GamingSessions.bounds(at("2026-03-11T01:00"), london)
        assertEquals(LocalDate.of(2026, 3, 10), bounds.day)
        assertEquals(at("2026-03-10T05:00"), bounds.start)
        assertEquals(at("2026-03-11T05:00"), bounds.end)
    }

    @Test
    fun `groups clips by game and night, keeping their order`() {
        data class C(val id: Int, val game: String, val at: Instant)
        val clips = listOf(
            C(1, "apex", at("2026-03-12T01:00")),
            C(2, "apex", at("2026-03-11T22:00")),
            C(3, "halo", at("2026-03-11T21:00")),
            C(4, "apex", at("2026-03-11T06:00")),
            C(5, "apex", at("2026-03-11T04:00")),
        )
        val sessions = GamingSessions.group(clips, london, { it.game }, { it.at })
        assertEquals(
            listOf(
                Triple("apex", LocalDate.of(2026, 3, 11), listOf(1, 2, 4)),
                Triple("halo", LocalDate.of(2026, 3, 11), listOf(3)),
                Triple("apex", LocalDate.of(2026, 3, 10), listOf(5)),
            ),
            sessions.map { Triple(it.gameId, it.day, it.items.map(C::id)) },
        )
    }
}
