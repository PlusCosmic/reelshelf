package app.reelshelf.core.library

import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.sqrt

/**
 * How a game's book is bound on the shelf: a port of the website's `frontend/src/shared/utils/bookStyle.ts`, so a
 * book has the same cloth and title ink on every device.
 */
data class BookBinding(
    /** Cloth colour, `#rrggbb`: the cover-derived one from the API, else a default cloth for the book. */
    val cloth: String,
    /** Title ink that reads on the cloth. */
    val ink: String,
    /** True for pale cloth, which takes dark ink. */
    val light: Boolean,
)

object BookStyle {
    val defaultCloths = listOf(
        "#6b4f3a", "#3f5a4a", "#4a4f6b", "#6b3f45", "#5c5a3a", "#3f5660", "#5e4a66", "#7a6a4f",
    )

    const val DARK_INK = "#13261c"
    const val LIGHT_INK = "#f4f7f4"

    private val hexColour = Regex("^#[0-9a-fA-F]{6}$")

    /**
     * The website's `hashBookId`: walks the string by code point (as `for…of` does), adding each one's first UTF-16
     * unit (`charCodeAt(0)`), as an unsigned 32-bit hash.
     */
    fun hashBookId(text: String): Long {
        var hash = 0L
        var index = 0
        while (index < text.length) {
            val codePoint = text.codePointAt(index)
            hash = (hash * 31 + text[index].code) and 0xFFFF_FFFFL
            index += Character.charCount(codePoint)
        }
        return hash
    }

    /** The same book always gets the same default cloth. */
    fun defaultCloth(id: String): String = defaultCloths[(hashBookId(id) % defaultCloths.size).toInt()]

    fun binding(id: String, clothColor: String?): BookBinding {
        val cloth = clothColor?.takeIf { hexColour.matches(it) } ?: defaultCloth(id)
        val luminance = relativeLuminance(cloth)
        val light = contrast(luminance, relativeLuminance(DARK_INK)) > contrast(luminance, relativeLuminance(LIGHT_INK))
        return BookBinding(cloth, if (light) DARK_INK else LIGHT_INK, light)
    }

    /**
     * Splits a series prefix onto its own line of the spine, so "Call of Duty: Warzone" reads as a small
     * "Call of Duty" over a large "Warzone".
     */
    fun spineTitle(name: String): SpineTitle {
        val split = name.indexOf(": ")
        return if (split > 0 && name.length > 18) {
            SpineTitle(name.substring(0, split), name.substring(split + 2))
        } else {
            SpineTitle(null, name)
        }
    }

    /** Standing spine size in dp on a phone shelf: busier games are thicker, heights vary like a real shelf. */
    fun spineSize(id: String, clipCount: Int): ShelfSpineSize {
        val clamped = min(max(clipCount, 0), 300).toDouble()
        val fullness = sqrt(clamped / 300.0)
        val widthDp = (46.0 + 18.0 * fullness).roundToInt()
        val heightDp = 114 + (hashBookId(id) % 28L).toInt()
        return ShelfSpineSize(widthDp = widthDp, heightDp = heightDp)
    }

    internal fun relativeLuminance(hex: String): Double {
        fun channel(offset: Int): Double {
            val value = hex.substring(offset, offset + 2).toInt(16) / 255.0
            return if (value <= 0.04045) value / 12.92 else ((value + 0.055) / 1.055).pow(2.4)
        }
        return 0.2126 * channel(1) + 0.7152 * channel(3) + 0.0722 * channel(5)
    }

    private fun contrast(a: Double, b: Double): Double = (max(a, b) + 0.05) / (min(a, b) + 0.05)
}

data class SpineTitle(val series: String?, val title: String)

data class ShelfSpineSize(val widthDp: Int, val heightDp: Int)

/** `m:ss`, or `h:mm:ss` from an hour, as the website shows clip lengths. */
fun formatDuration(seconds: Double): String {
    val safe = max(0.0, seconds).toLong()
    val hours = safe / 3600
    val minutes = (safe % 3600) / 60
    val secs = safe % 60
    return if (hours > 0) {
        "%d:%02d:%02d".format(hours, minutes, secs)
    } else {
        "%d:%02d".format(minutes, secs)
    }
}

/** Short total duration for the shelf header ("48 min", "18 hr 40 min", "< 1 min"). */
fun formatShelfDuration(seconds: Long): String {
    if (seconds <= 0L) return "0 min"
    if (seconds < 60L) return "< 1 min"
    val totalMinutes = seconds / 60L
    val hours = totalMinutes / 60L
    val minutes = totalMinutes % 60L
    return when {
        hours == 0L -> "$totalMinutes min"
        minutes == 0L -> "$hours hr"
        else -> "$hours hr $minutes min"
    }
}
