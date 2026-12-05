package app.reelshelf.android.ui.book

import app.reelshelf.api.models.Clip
import app.reelshelf.api.models.ClipShareSummary
import app.reelshelf.api.models.ClipVideo
import app.reelshelf.api.models.ClipVideoStatus
import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.OffsetDateTime
import java.time.ZoneId
import java.util.Locale
import java.util.UUID

class BookItemsTest {
    private val zone = ZoneId.of("Europe/London")
    private val game = UUID.randomUUID()

    private fun clip(title: String, at: String) = Clip(
        clipId = UUID.randomUUID(),
        ownerId = UUID.randomUUID(),
        videoId = UUID.randomUUID(),
        gameCategoryId = game,
        categorySlug = "apex-legends",
        createdAt = OffsetDateTime.of(LocalDateTime.parse(at), zone.rules.getOffset(LocalDateTime.parse(at))),
        video = ClipVideo(
            id = UUID.randomUUID(),
            title = title,
            durationSeconds = 30,
            status = ClipVideoStatus.ready,
            encodeProgress = 100,
            storageBytes = 1,
            uploadedAt = OffsetDateTime.now(),
            thumbnailUrl = null,
            sources = emptyList(),
        ),
        tags = emptyList(),
        isViewed = false,
        share = ClipShareSummary(shared = false),
        gameMetadata = null,
        legend = null,
    )

    @Test
    fun `clips sit under the night they were played`() {
        val clips = listOf(
            clip("late", "2026-03-12T01:30"),
            clip("evening", "2026-03-11T21:00"),
            clip("morning", "2026-03-11T09:00"),
            clip("night before", "2026-03-11T03:00"),
        )
        val items = BookItems.build(clips, zone)
        val shape = items.map {
            when (it) {
                is BookItem.Night -> "${it.day}:${it.clipCount}"
                is BookItem.ClipCard -> it.clip.video.title
            }
        }
        assertEquals(listOf("2026-03-11:3", "late", "evening", "morning", "2026-03-10:1", "night before"), shape)
    }

    @Test
    fun `night labels add the year only when it isn't this one`() {
        val today = LocalDate.of(2026, 12, 5)
        assertEquals("Tuesday 10 March", BookItems.nightLabel(LocalDate.of(2026, 3, 10), today, Locale.UK))
        assertEquals("Wednesday 10 December 2025", BookItems.nightLabel(LocalDate.of(2025, 12, 10), today, Locale.UK))
    }
}
