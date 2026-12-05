package app.reelshelf.android.data

import android.content.Context
import androidx.core.content.edit
import app.reelshelf.core.auth.AuthIntent
import app.reelshelf.core.auth.AuthProvider
import app.reelshelf.core.settings.ColorSchemeName
import app.reelshelf.core.settings.ThemeMode
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

data class Appearance(val mode: ThemeMode, val scheme: ColorSchemeName)

/** A browser sign-in the app started and is waiting to hear back from. */
@Serializable
data class PendingSignIn(val verifier: String, val provider: String, val intent: String, val startedAt: Long)

/** Small settings this phone keeps: appearance, the last sign-in and book used, the player's volume. */
class AppPreferences(context: Context) {
    private val prefs = context.getSharedPreferences("reelshelf", Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true }

    private val appearanceState = MutableStateFlow(
        Appearance(
            ThemeMode.fromKey(prefs.getString(KEY_THEME_MODE, null)),
            ColorSchemeName.fromKey(prefs.getString(KEY_COLOR_SCHEME, null)),
        ),
    )
    val appearance: StateFlow<Appearance> = appearanceState.asStateFlow()

    fun setThemeMode(mode: ThemeMode) {
        prefs.edit { putString(KEY_THEME_MODE, mode.key) }
        appearanceState.value = appearanceState.value.copy(mode = mode)
    }

    fun setColorScheme(scheme: ColorSchemeName) {
        prefs.edit { putString(KEY_COLOR_SCHEME, scheme.key) }
        appearanceState.value = appearanceState.value.copy(scheme = scheme)
    }

    /** The provider this phone signed in with last, for the returning visitor's sign-in screen. */
    var lastProvider: AuthProvider?
        get() = AuthProvider.fromKey(prefs.getString(KEY_LAST_PROVIDER, null))
        set(value) = prefs.edit { putString(KEY_LAST_PROVIDER, value?.key) }

    var lastBookId: String?
        get() = prefs.getString(KEY_LAST_BOOK, null)
        set(value) = prefs.edit { putString(KEY_LAST_BOOK, value) }

    /** When each book was last picked for an upload, epoch milliseconds by book id. */
    fun bookUsage(): Map<String, Long> =
        prefs.getStringSet(KEY_BOOK_USAGE, emptySet()).orEmpty().mapNotNull { entry ->
            val id = entry.substringBefore('=')
            entry.substringAfter('=').toLongOrNull()?.let { id to it }
        }.toMap()

    fun markBookUsed(id: String, at: Long = System.currentTimeMillis()) {
        val usage = bookUsage() + (id to at)
        val kept = usage.entries.sortedByDescending { it.value }.take(MAX_BOOK_USAGE)
        prefs.edit {
            putStringSet(KEY_BOOK_USAGE, kept.map { "${it.key}=${it.value}" }.toSet())
            putString(KEY_LAST_BOOK, id)
        }
    }

    var muted: Boolean
        get() = prefs.getBoolean(KEY_MUTED, false)
        set(value) = prefs.edit { putBoolean(KEY_MUTED, value) }

    var volume: Float
        get() = prefs.getFloat(KEY_VOLUME, 1f)
        set(value) = prefs.edit { putFloat(KEY_VOLUME, value.coerceIn(0f, 1f)) }

    fun savePendingSignIn(verifier: String, provider: AuthProvider, intent: AuthIntent) {
        val pending = PendingSignIn(verifier, provider.key, intent.key, System.currentTimeMillis())
        prefs.edit { putString(KEY_PENDING_SIGN_IN, json.encodeToString(PendingSignIn.serializer(), pending)) }
    }

    /** The sign-in under way, once: a code can only be redeemed with it a single time. */
    fun takePendingSignIn(): PendingSignIn? {
        val stored = prefs.getString(KEY_PENDING_SIGN_IN, null) ?: return null
        prefs.edit { remove(KEY_PENDING_SIGN_IN) }
        return runCatching { json.decodeFromString(PendingSignIn.serializer(), stored) }.getOrNull()
    }

    /** Forgets what belongs to the account that signed out; appearance and the last provider stay with the phone. */
    fun clearAccount() = prefs.edit {
        remove(KEY_LAST_BOOK)
        remove(KEY_BOOK_USAGE)
        remove(KEY_PENDING_SIGN_IN)
    }

    private companion object {
        const val KEY_THEME_MODE = "theme_mode"
        const val KEY_COLOR_SCHEME = "color_scheme"
        const val KEY_LAST_PROVIDER = "last_provider"
        const val KEY_LAST_BOOK = "last_book"
        const val KEY_BOOK_USAGE = "book_usage"
        const val KEY_MUTED = "player_muted"
        const val KEY_VOLUME = "player_volume"
        const val KEY_PENDING_SIGN_IN = "pending_sign_in"
        const val MAX_BOOK_USAGE = 50
    }
}
