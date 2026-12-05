package app.reelshelf.android

import org.junit.Assert.assertTrue
import org.junit.Test
import org.w3c.dom.Element
import java.io.File
import javax.xml.parsers.DocumentBuilderFactory

/** The house style of `frontend/src/copy/README.md`, for every string the app shows. */
class CopyTest {
    private val strings: Map<String, String> = run {
        val file = File(RepoFiles.root, "mobile/android/app/src/main/res/values/strings.xml")
        val document = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(file)
        val values = mutableMapOf<String, String>()
        val nodes = document.getElementsByTagName("string")
        for (index in 0 until nodes.length) {
            val element = nodes.item(index) as Element
            values[element.getAttribute("name")] = unescape(element.textContent)
        }
        val plurals = document.getElementsByTagName("item")
        for (index in 0 until plurals.length) {
            val element = plurals.item(index) as Element
            val parent = element.parentNode as Element
            values["${parent.getAttribute("name")}.${element.getAttribute("quantity")}"] = unescape(element.textContent)
        }
        values
    }

    /** What Android shows for a string resource's escapes. */
    private fun unescape(text: String): String = text
        .replace("\\'", "'")
        .replace("\\\"", "\"")
        .replace(Regex("""\\u([0-9a-fA-F]{4})""")) { it.groupValues[1].toInt(16).toChar().toString() }

    @Test
    fun `no exclamation marks or hype`() {
        val hype = listOf("ultimate", "epic", "insane", "magically", "awesome")
        strings.forEach { (name, text) ->
            assertTrue("$name shouts: $text", '!' !in text)
            hype.forEach { word -> assertTrue("$name says $word", word !in text.lowercase()) }
        }
    }

    @Test
    fun `sign in and out are verbs, never log in`() {
        strings.forEach { (name, text) ->
            assertTrue("$name: $text", !Regex("(?i)\\blog ?(in|out)\\b").containsMatchIn(text))
        }
    }

    @Test
    fun `no engineering jargon`() {
        // IGDB's credit is required by its terms, so it is the one place its name appears.
        val jargon = listOf("etag", "protocol", "modal", "endpoint", "quota", "encode", "igdb")
        strings.filterKeys { it != "shelf_igdb_credit" }.forEach { (name, text) ->
            jargon.forEach { word -> assertTrue("$name says $word: $text", word !in text.lowercase()) }
        }
    }

    @Test
    fun `British spelling`() {
        val american = listOf("color", "organiz", "favorite", "center", "canceled", "uncategoriz")
        strings.forEach { (name, text) ->
            american.forEach { word -> assertTrue("$name: $text", word !in text.lowercase()) }
        }
    }

    @Test
    fun `permanent deletes say permanently and can't be undone`() {
        listOf("bin_confirm_body_one", "bin_confirm_body_many", "delete_intro").forEach { name ->
            val text = strings.getValue(name)
            assertTrue("$name: $text", "permanently" in text && "can't be undone" in text)
        }
    }

    @Test
    fun `no prices or upgrade prompts`() {
        strings.forEach { (name, text) ->
            listOf("upgrade", "checkout", "£", "€", "price").forEach { word ->
                assertTrue("$name: $text", word !in text.lowercase())
            }
            assertTrue("$name: $text", !Regex("""\$\d""").containsMatchIn(text))
        }
    }

    @Test
    fun `the sign-in title has no subtext and the legal line matches the website`() {
        assertTrue(strings.keys.none { it.startsWith("sign_in_subtitle") || it.startsWith("sign_in_copy") })
        assertTrue(strings.getValue("sign_in_legal") == "By continuing you agree to the %1\$s and %2\$s.")
        assertTrue(strings.getValue("sign_in_unavailable") == "Reelshelf for Android isn't available for your account yet.")
    }
}
