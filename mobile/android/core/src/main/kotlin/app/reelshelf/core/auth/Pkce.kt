package app.reelshelf.core.auth

import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64

/** A PKCE verifier and its S256 challenge (RFC 7636). */
data class PkcePair(val verifier: String, val challenge: String)

object Pkce {
    /** 32 random bytes give a 43-character verifier, the shortest RFC 7636 allows. */
    private const val VERIFIER_BYTES = 32

    private val base64Url = Base64.getUrlEncoder().withoutPadding()

    fun create(random: SecureRandom = SecureRandom()): PkcePair {
        val bytes = ByteArray(VERIFIER_BYTES).also(random::nextBytes)
        val verifier = base64Url.encodeToString(bytes)
        return PkcePair(verifier, challenge(verifier))
    }

    /** BASE64URL(SHA256(ASCII(verifier))), unpadded. */
    fun challenge(verifier: String): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(verifier.toByteArray(Charsets.US_ASCII))
        return base64Url.encodeToString(digest)
    }
}
