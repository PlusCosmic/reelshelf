package app.reelshelf.core.auth

import java.net.URI
import java.net.URLDecoder
import java.net.URLEncoder

/** What a browser sign-in started from the app is for. */
enum class AuthIntent(val key: String) {
    Login("login"),
    Link("link");

    companion object {
        fun fromKey(key: String?): AuthIntent = entries.firstOrNull { it.key == key } ?: Login
    }
}

/**
 * The app's browser sign-in (issue #397): the app opens `/auth/{provider}/login` with `client=android` and an S256
 * PKCE challenge; the API answers at the verified App Link `/auth/app/callback` with a one-time `code` (or an
 * `error`), which only the verifier can redeem.
 */
object AppSignIn {
    const val CLIENT = "android"

    /** The charset-name overloads: the `Charset` ones only reached Android in API 33. */
    private const val UTF_8 = "UTF-8"
    const val CALLBACK_PATH = "/auth/app/callback"

    fun loginUrl(origin: String, provider: AuthProvider, challenge: String, intent: AuthIntent): String {
        val query = listOf(
            "client" to CLIENT,
            "code_challenge" to challenge,
            "intent" to intent.key,
        ).joinToString("&") { (name, value) -> "$name=${URLEncoder.encode(value, UTF_8)}" }
        return "${origin.trimEnd('/')}/auth/${provider.key}/login?$query"
    }

    /** Whether [uri] is the sign-in callback on [origin]'s host, over https. */
    fun isCallback(uri: URI, origin: String): Boolean {
        val expected = URI(origin)
        return uri.scheme.equals("https", ignoreCase = true) &&
            uri.host.equals(expected.host, ignoreCase = true) &&
            uri.path?.trimEnd('/') == CALLBACK_PATH
    }

    fun parseCallback(uri: URI): AuthCallback {
        val query = parseQuery(uri.rawQuery)
        val code = query["code"]?.takeIf { it.isNotBlank() }
        if (code != null) {
            return AuthCallback.Code(code, AuthIntent.fromKey(query["intent"]))
        }
        return AuthCallback.Failed(CallbackError.fromKey(query["error"]))
    }

    internal fun parseQuery(rawQuery: String?): Map<String, String> {
        if (rawQuery.isNullOrEmpty()) return emptyMap()
        return rawQuery.split('&')
            .filter { it.isNotEmpty() }
            .associate { pair ->
                val name = pair.substringBefore('=')
                val value = if ('=' in pair) pair.substringAfter('=') else ""
                URLDecoder.decode(name, UTF_8) to URLDecoder.decode(value, UTF_8)
            }
    }
}

sealed interface AuthCallback {
    data class Code(val code: String, val intent: AuthIntent) : AuthCallback
    data class Failed(val error: CallbackError) : AuthCallback
}

/** The `error` the API can send the callback, from `AuthEndpoints`. */
enum class CallbackError(val key: String?) {
    Suspended("suspended"),
    AccountDeleted("account_deleted"),
    ProviderFailed("provider_failed"),
    Unknown(null);

    companion object {
        fun fromKey(key: String?): CallbackError = entries.firstOrNull { it.key != null && it.key == key } ?: Unknown
    }
}

/** The `error` of an `AppAuthError` from `/api/app/sessions` and `/api/app/links`. */
enum class AppAuthProblem(val key: String?) {
    InvalidCode("invalid_code"),
    AccountSuspended("account_suspended"),
    AccountDeleted("account_deleted"),
    MobileAppUnavailable("mobile_app_unavailable"),
    ProviderAlreadyLinked("provider_already_linked"),
    LinkedToAnotherAccount("linked_to_another_account"),
    InvalidRequest("invalid_request"),
    Unknown(null);

    companion object {
        fun fromKey(key: String?): AppAuthProblem = entries.firstOrNull { it.key != null && it.key == key } ?: Unknown
    }
}
