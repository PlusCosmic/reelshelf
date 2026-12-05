package app.reelshelf.core.upload

import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeParseException

/** When a clip was recorded: the MP4's own date, else the file's modified time, else now. */
object RecordedAt {
    /** MP4 and QuickTime store dates from 1904; cameras with no clock write that, or 1970. Neither is real. */
    private val earliest: Instant = Instant.parse("2000-01-01T00:00:00Z")

    private val formats = listOf(
        DateTimeFormatter.ofPattern("yyyyMMdd'T'HHmmss.SSS'Z'"),
        DateTimeFormatter.ofPattern("yyyyMMdd'T'HHmmss'Z'"),
        DateTimeFormatter.ofPattern("yyyyMMdd'T'HHmmss"),
    )

    /**
     * Reads `MediaMetadataRetriever.METADATA_KEY_DATE` (the MP4's `creation_time`, as `20231215T103045.000Z`), which
     * is UTC.
     */
    fun parseMetadataDate(value: String?): Instant? {
        val text = value?.trim()?.takeIf { it.isNotEmpty() } ?: return null
        for (format in formats) {
            val parsed = try {
                LocalDateTime.parse(text, format).toInstant(ZoneOffset.UTC)
            } catch (error: DateTimeParseException) {
                null
            }
            if (parsed != null) return parsed
        }
        return runCatching { Instant.parse(text) }.getOrNull()
    }

    fun resolve(metadataDate: String?, modifiedMillis: Long?, now: Instant): Instant {
        parseMetadataDate(metadataDate)?.takeIf { it.isPlausible(now) }?.let { return it }
        modifiedMillis?.takeIf { it > 0 }?.let(Instant::ofEpochMilli)?.takeIf { it.isPlausible(now) }?.let { return it }
        return now
    }

    /** After 2000 and not in the future (a day's grace for clocks a little ahead). */
    private fun Instant.isPlausible(now: Instant): Boolean =
        isAfter(earliest) && isBefore(now.plusSeconds(24 * 60 * 60))
}
