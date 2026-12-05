package app.reelshelf.android.data

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import java.security.GeneralSecurityException
import java.util.Base64
import javax.crypto.KeyGenerator

class TokenSealingTest {
    private val key = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()

    @Test
    fun `a sealed token opens with its key`() {
        val sealed = TokenSealing.seal("rsa_abc123", key)
        assertEquals("rsa_abc123", TokenSealing.open(sealed, key))
        assertEquals(-1, sealed.indexOf("rsa_"))
    }

    @Test
    fun `each seal uses a fresh IV`() {
        assertNotEquals(TokenSealing.seal("rsa_abc123", key), TokenSealing.seal("rsa_abc123", key))
    }

    @Test
    fun `a tampered or foreign token doesn't open`() {
        val bytes = Base64.getDecoder().decode(TokenSealing.seal("rsa_abc123", key))
        bytes[bytes.size - 1] = (bytes[bytes.size - 1].toInt() xor 1).toByte()
        assertThrows(GeneralSecurityException::class.java) { TokenSealing.open(Base64.getEncoder().encodeToString(bytes), key) }

        val other = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
        assertThrows(GeneralSecurityException::class.java) { TokenSealing.open(TokenSealing.seal("rsa_abc123", key), other) }
    }

    @Test
    fun `an unknown format is refused`() {
        val bytes = Base64.getDecoder().decode(TokenSealing.seal("rsa_abc123", key))
        bytes[0] = 9
        assertThrows(IllegalArgumentException::class.java) { TokenSealing.open(Base64.getEncoder().encodeToString(bytes), key) }
    }
}
