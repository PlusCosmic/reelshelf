package app.reelshelf.android.ui.theme

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import app.reelshelf.android.RepoFiles
import app.reelshelf.core.settings.ColorSchemeName
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * The app's colours are the website's: `@pluscosmic/ui`'s tokens.css for the shared tokens and
 * `frontend/src/styles/reelshelf.css` for the bookcase, for every scheme in light and dark.
 */
class ThemeTokensTest {
    private val tokens = cssBlocks(RepoFiles.read("frontend/node_modules/@pluscosmic/ui/src/styles/tokens.css"))
    private val reelshelf = cssBlocks(RepoFiles.read("frontend/src/styles/reelshelf.css"))

    private fun hex(color: Color) = "#%06x".format(color.toArgb() and 0xFFFFFF)

    private fun selector(scheme: ColorSchemeName, dark: Boolean) = if (dark) {
        "[data-color-scheme=\"${scheme.key}\"][data-theme=\"dark\"]"
    } else {
        "[data-color-scheme=\"${scheme.key}\"]:not([data-theme=\"dark\"])"
    }

    @Test
    fun `every scheme matches the website's tokens`() {
        for (scheme in ColorSchemeName.entries) {
            for (dark in listOf(false, true)) {
                val colors = ReelshelfPalettes.of(scheme, dark)
                val css = tokens.getValue(selector(scheme, dark))
                val case = reelshelf.getValue(selector(scheme, dark))
                val expected = mapOf(
                    "bg" to colors.bg, "bg-soft" to colors.bgSoft, "surface" to colors.surface, "fg" to colors.fg,
                    "fg-soft" to colors.fgSoft, "line" to colors.line, "track-bg" to colors.trackBg, "accent" to colors.accent,
                    "accent-ink" to colors.accentInk, "fill" to colors.fill, "fill-ink" to colors.fillInk,
                    "shadow" to colors.shadow, "info" to colors.info,
                )
                for ((name, color) in expected) {
                    assertEquals("${scheme.key} ${if (dark) "dark" else "light"} --$name", css.getValue(name).lowercase(), hex(color))
                }
                val bookcase = mapOf(
                    "case-back" to colors.caseBack, "case-upright" to colors.caseUpright, "plank-top" to colors.plankTop,
                    "plank-front" to colors.plankFront, "empty-cloth" to colors.emptyCloth,
                )
                for ((name, color) in bookcase) {
                    assertEquals("${scheme.key} --$name", case.getValue(name).lowercase(), hex(color))
                }
                assertEquals(dark, colors.isDark)
            }
        }
    }

    @Test
    fun `stacks and the shared danger and warning match the desktop theme`() {
        val theme = Json.parseToJsonElement(RepoFiles.read("desktop/app/theme/reelshelf.json")).jsonObject
        for (dark in listOf(false, true)) {
            val values = theme.getValue(if (dark) "dark" else "light").jsonObject
            fun value(name: String) = values.getValue(name).jsonPrimitive.content.lowercase()
            for (scheme in ColorSchemeName.entries) {
                val colors = ReelshelfPalettes.of(scheme, dark)
                assertEquals(value("danger"), hex(colors.danger))
                assertEquals(value("warning"), hex(colors.warning))
            }
            val stacks = ReelshelfPalettes.of(ColorSchemeName.Stacks, dark)
            assertEquals(value("bg"), hex(stacks.bg))
            assertEquals(value("accent"), hex(stacks.accent))
            assertEquals(value("fill"), hex(stacks.fill))
            assertEquals(value("case-back"), hex(stacks.caseBack))
        }
    }

    private fun cssBlocks(css: String): Map<String, Map<String, String>> {
        val blocks = mutableMapOf<String, MutableMap<String, String>>()
        Regex("""([^{}]+)\{([^{}]*)}""").findAll(css).forEach { match ->
            val selector = match.groupValues[1].trim().lines().last().trim()
            val properties = Regex("""--([\w-]+):\s*([^;]+);""").findAll(match.groupValues[2])
                .associate { it.groupValues[1] to it.groupValues[2].trim() }
            blocks.getOrPut(selector) { mutableMapOf() }.putAll(properties)
        }
        return blocks
    }
}
