package app.reelshelf.android.ui.book

import app.reelshelf.api.models.Clip
import app.reelshelf.core.library.GamingSessions
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

/** A row of a book's clip list: a gaming night's heading, or one of its clips. */
sealed interface BookItem {
    val key: String

    data class Night(val day: LocalDate, val clipCount: Int) : BookItem {
        override val key: String get() = "night-$day"
    }

    data class ClipCard(val clip: Clip) : BookItem {
        override val key: String get() = clip.clipId.toString()
    }
}

object BookItems {
    /** The clips (newest first) under a heading for each gaming night, in the phone's time zone. */
    fun build(clips: List<Clip>, zone: ZoneId): List<BookItem> =
        GamingSessions.group(clips, zone, { it.gameCategoryId.toString() }, { it.createdAt.toInstant() })
            .flatMap { session ->
                listOf(BookItem.Night(session.day, session.items.size)) + session.items.map { BookItem.ClipCard(it) }
            }
            .distinctBy { it.key }

    /** "Tuesday 10 March", with the year when it isn't this one. */
    fun nightLabel(day: LocalDate, today: LocalDate, locale: Locale = Locale.getDefault()): String {
        val pattern = if (day.year == today.year) "EEEE d MMMM" else "EEEE d MMMM yyyy"
        return day.format(DateTimeFormatter.ofPattern(pattern, locale))
    }
}
