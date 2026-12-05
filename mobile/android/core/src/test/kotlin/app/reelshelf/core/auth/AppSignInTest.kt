package app.reelshelf.core.auth

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.URI

class AppSignInTest {
    private val origin = "https://reelshelf.app"

    @Test
    fun `login url names the android client, challenge and intent`() {
        assertEquals(
            "https://reelshelf.app/auth/twitch/login?client=android&code_challenge=abc-_123&intent=login",
            AppSignIn.loginUrl("$origin/", AuthProvider.Twitch, "abc-_123", AuthIntent.Login),
        )
        assertEquals(
            "https://reelshelf.app/auth/apple/login?client=android&code_challenge=x&intent=link",
            AppSignIn.loginUrl(origin, AuthProvider.Apple, "x", AuthIntent.Link),
        )
    }

    @Test
    fun `recognises only the https callback on the site's host`() {
        assertTrue(AppSignIn.isCallback(URI("https://reelshelf.app/auth/app/callback?code=1"), origin))
        assertTrue(AppSignIn.isCallback(URI("https://REELSHELF.app/auth/app/callback/"), origin))
        assertFalse(AppSignIn.isCallback(URI("http://reelshelf.app/auth/app/callback?code=1"), origin))
        assertFalse(AppSignIn.isCallback(URI("https://evil.example/auth/app/callback?code=1"), origin))
        assertFalse(AppSignIn.isCallback(URI("https://reelshelf.app/share/abc"), origin))
    }

    @Test
    fun `parses a login code`() {
        assertEquals(
            AuthCallback.Code("one time", AuthIntent.Login),
            AppSignIn.parseCallback(URI("https://reelshelf.app/auth/app/callback?code=one%20time")),
        )
    }

    @Test
    fun `parses a link code`() {
        assertEquals(
            AuthCallback.Code("c0de", AuthIntent.Link),
            AppSignIn.parseCallback(URI("https://reelshelf.app/auth/app/callback?code=c0de&intent=link")),
        )
    }

    @Test
    fun `parses the errors the API sends`() {
        fun error(query: String) = AppSignIn.parseCallback(URI("https://reelshelf.app/auth/app/callback?$query"))
        assertEquals(AuthCallback.Failed(CallbackError.Suspended), error("error=suspended"))
        assertEquals(AuthCallback.Failed(CallbackError.AccountDeleted), error("error=account_deleted"))
        assertEquals(AuthCallback.Failed(CallbackError.ProviderFailed), error("error=provider_failed"))
        assertEquals(AuthCallback.Failed(CallbackError.Unknown), error("error=something_new"))
        assertEquals(AuthCallback.Failed(CallbackError.Unknown), error("code="))
    }

    @Test
    fun `providers come in the sign-in screen's order and read their keys`() {
        assertEquals(listOf("discord", "twitch", "google", "apple"), AuthProvider.entries.map { it.key })
        assertEquals(AuthProvider.Google, AuthProvider.fromKey(" Google "))
        assertEquals(null, AuthProvider.fromKey("myspace"))
    }

    @Test
    fun `reads app auth problems`() {
        assertEquals(AppAuthProblem.MobileAppUnavailable, AppAuthProblem.fromKey("mobile_app_unavailable"))
        assertEquals(AppAuthProblem.AccountSuspended, AppAuthProblem.fromKey("account_suspended"))
        assertEquals(AppAuthProblem.Unknown, AppAuthProblem.fromKey(null))
    }
}
