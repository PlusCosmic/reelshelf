package app.reelshelf.core.auth

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class PkceTest {
    @Test
    fun `challenge matches RFC 7636 appendix B`() {
        assertEquals(
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            Pkce.challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"),
        )
    }

    @Test
    fun `created verifier is 43 base64url characters with its own challenge`() {
        val pair = Pkce.create()
        assertEquals(43, pair.verifier.length)
        assertTrue(pair.verifier.matches(Regex("^[A-Za-z0-9_-]+$")))
        assertEquals(Pkce.challenge(pair.verifier), pair.challenge)
        assertTrue(pair.challenge.matches(Regex("^[A-Za-z0-9_-]{43}$")))
    }

    @Test
    fun `each sign-in gets a new verifier`() {
        assertNotEquals(Pkce.create().verifier, Pkce.create().verifier)
    }
}
