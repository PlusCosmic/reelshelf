package app.reelshelf.core.settings

import org.junit.Assert.assertEquals
import org.junit.Test

class SettingsTest {
    @Test
    fun `colour schemes match the API's names and default`() {
        assertEquals(listOf("stacks", "oxblood", "ink", "walnut", "graphite"), ColorSchemeName.entries.map { it.key })
        assertEquals(ColorSchemeName.Walnut, ColorSchemeName.fromKey(" Walnut "))
        assertEquals(ColorSchemeName.Stacks, ColorSchemeName.fromKey(null))
        assertEquals(ColorSchemeName.Stacks, ColorSchemeName.fromKey("neon"))
        assertEquals(ThemeMode.System, ThemeMode.fromKey("sepia"))
    }

    @Test
    fun `books sort by most recently used, then shelf order`() {
        val books = listOf("a", "b", "c", "d")
        val used = mapOf("c" to 200L, "a" to 100L)
        assertEquals(listOf("c", "a", "b", "d"), BookRecency.sort(books, { it }, used))
        assertEquals("c", BookRecency.pick(books, { it }, preferred = null, lastUsed = used))
        assertEquals("d", BookRecency.pick(books, { it }, preferred = "d", lastUsed = used))
        assertEquals("c", BookRecency.pick(books, { it }, preferred = "gone", lastUsed = used))
        assertEquals(null, BookRecency.pick(emptyList<String>(), { it }, preferred = null, lastUsed = used))
    }

    @Test
    fun `share links are made absolute`() {
        assertEquals("https://reelshelf.app/share/abc", shareUrl("https://reelshelf.app/", "/share/abc"))
        assertEquals("https://reelshelf.app/share/abc", shareUrl("https://reelshelf.app", "share/abc"))
        assertEquals("https://x.example/s", shareUrl("https://reelshelf.app", "https://x.example/s"))
    }
}
