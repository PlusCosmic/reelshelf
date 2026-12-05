package app.reelshelf.core.library

import org.junit.Assert.assertEquals
import org.junit.Test

/** Expected values come from the website's `bookStyle.ts`, so a book is bound the same on both. */
class BookStyleTest {
    @Test
    fun `hash matches the website's`() {
        assertEquals(3938120665L, BookStyle.hashBookId("3f2a7c1e-8d4b-4e2a-9c1f-0b5d6e7a8c9d"))
        assertEquals(97L, BookStyle.hashBookId("a"))
        assertEquals(3041729814L, BookStyle.hashBookId("game-1"))
        assertEquals(1716187L, BookStyle.hashBookId("😀x"))
    }

    @Test
    fun `default cloth matches the website's`() {
        assertEquals("#3f5a4a", BookStyle.defaultCloth("3f2a7c1e-8d4b-4e2a-9c1f-0b5d6e7a8c9d"))
        assertEquals("#5e4a66", BookStyle.defaultCloth("game-1"))
        assertEquals("#6b3f45", BookStyle.defaultCloth("😀x"))
    }

    @Test
    fun `cloth colour from the API picks its ink`() {
        assertEquals(BookBinding("#e9efea", BookStyle.DARK_INK, true), BookStyle.binding("x", "#e9efea"))
        assertEquals(BookBinding("#13261c", BookStyle.LIGHT_INK, false), BookStyle.binding("x", "#13261c"))
        assertEquals(BookBinding("#7a3b34", BookStyle.LIGHT_INK, false), BookStyle.binding("x", "#7a3b34"))
        assertEquals(BookBinding("#B68A3E", BookStyle.DARK_INK, true), BookStyle.binding("x", "#B68A3E"))
    }

    @Test
    fun `a missing or malformed cloth falls back to the book's default`() {
        assertEquals(BookBinding("#6b4f3a", BookStyle.LIGHT_INK, false), BookStyle.binding("x", "bad"))
        assertEquals(BookStyle.defaultCloth("game-1"), BookStyle.binding("game-1", null).cloth)
    }

    @Test
    fun `long series names split onto their own line`() {
        assertEquals(SpineTitle("Call of Duty", "Warzone"), BookStyle.spineTitle("Call of Duty: Warzone"))
        assertEquals(SpineTitle(null, "Halo: Reach"), BookStyle.spineTitle("Halo: Reach"))
        assertEquals(SpineTitle(null, "Apex Legends"), BookStyle.spineTitle("Apex Legends"))
    }

    @Test
    fun `durations read like the website's`() {
        assertEquals("0:00", formatDuration(0.0))
        assertEquals("0:59", formatDuration(59.9))
        assertEquals("1:01", formatDuration(61.0))
        assertEquals("1:02:05", formatDuration(3725.0))
        assertEquals("0:00", formatDuration(-4.0))
    }

    @Test
    fun `spine sizes scale with clip count and shelf durations stay compact`() {
        val empty = BookStyle.spineSize("a", 0)
        val full = BookStyle.spineSize("a", 300)
        assertEquals(46, empty.widthDp)
        assertEquals(64, full.widthDp)
        assertEquals(empty.heightDp, full.heightDp)

        assertEquals("0 min", formatShelfDuration(0))
        assertEquals("< 1 min", formatShelfDuration(42))
        assertEquals("48 min", formatShelfDuration(48 * 60))
        assertEquals("1 hr", formatShelfDuration(3600))
        assertEquals("18 hr 40 min", formatShelfDuration(18 * 3600 + 40 * 60))
    }
}
