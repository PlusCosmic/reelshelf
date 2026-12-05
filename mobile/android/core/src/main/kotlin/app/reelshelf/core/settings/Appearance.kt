package app.reelshelf.core.settings

/** The colour schemes an account can pick, as `api/Users/ColorSchemes.cs` names them. */
enum class ColorSchemeName(val key: String) {
    Stacks("stacks"),
    Oxblood("oxblood"),
    Ink("ink"),
    Walnut("walnut"),
    Graphite("graphite");

    companion object {
        val Default = Stacks

        /** The scheme named, ignoring case and surrounding space, else the default (as the API reads it). */
        fun fromKey(key: String?): ColorSchemeName =
            entries.firstOrNull { it.key == key?.trim()?.lowercase() } ?: Default
    }
}

/** Light, dark, or following the phone. */
enum class ThemeMode(val key: String) {
    System("system"),
    Light("light"),
    Dark("dark");

    companion object {
        fun fromKey(key: String?): ThemeMode = entries.firstOrNull { it.key == key } ?: System
    }
}

/** Books for the upload sheet's picker: the most recently used first, then the shelf's own order. */
object BookRecency {
    fun <T> sort(books: List<T>, id: (T) -> String, lastUsed: Map<String, Long>): List<T> =
        books.withIndex()
            .sortedWith(compareByDescending<IndexedValue<T>> { lastUsed[id(it.value)] ?: Long.MIN_VALUE }.thenBy { it.index })
            .map { it.value }

    /** The book to start with: the one asked for if it's on the shelf, else the last one used, else the first. */
    fun <T> pick(books: List<T>, id: (T) -> String, preferred: String?, lastUsed: Map<String, Long>): T? =
        books.firstOrNull { id(it) == preferred }
            ?: sort(books, id, lastUsed).firstOrNull()
}

/** The public link of a share path the API answers (`/share/…`). */
fun shareUrl(origin: String, sharePath: String): String =
    if (sharePath.startsWith("http://") || sharePath.startsWith("https://")) {
        sharePath
    } else {
        origin.trimEnd('/') + "/" + sharePath.trimStart('/')
    }
