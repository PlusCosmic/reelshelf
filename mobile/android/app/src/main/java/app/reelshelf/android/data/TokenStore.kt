package app.reelshelf.android.data

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import androidx.core.content.edit
import java.nio.ByteBuffer
import java.security.GeneralSecurityException
import java.security.KeyStore
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * The app session's `rsa_…` token, sealed with AES-256-GCM under a key that never leaves the Android Keystore. Only
 * the sealed bytes are written to disk; a token that no longer opens (the key was wiped) reads as signed out.
 */
class TokenStore(context: Context) {
    private val prefs = context.getSharedPreferences("reelshelf_session", Context.MODE_PRIVATE)

    @Volatile
    private var cached: String? = null

    @Volatile
    private var loaded = false

    @Synchronized
    fun token(): String? {
        if (!loaded) {
            cached = prefs.getString(KEY_SEALED, null)?.let { sealed ->
                try {
                    TokenSealing.open(sealed, key())
                } catch (error: GeneralSecurityException) {
                    prefs.edit { remove(KEY_SEALED) }
                    null
                } catch (error: IllegalArgumentException) {
                    prefs.edit { remove(KEY_SEALED) }
                    null
                }
            }
            loaded = true
        }
        return cached
    }

    @Synchronized
    fun save(token: String) {
        prefs.edit { putString(KEY_SEALED, TokenSealing.seal(token, key())) }
        cached = token
        loaded = true
    }

    @Synchronized
    fun clear() {
        prefs.edit { remove(KEY_SEALED) }
        cached = null
        loaded = true
    }

    private fun key(): SecretKey {
        val keyStore = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        (keyStore.getKey(KEY_ALIAS, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
        generator.init(
            KeyGenParameterSpec.Builder(KEY_ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build(),
        )
        return generator.generateKey()
    }

    private companion object {
        const val ANDROID_KEYSTORE = "AndroidKeyStore"
        const val KEY_ALIAS = "reelshelf_app_session"
        const val KEY_SEALED = "sealed_token"
    }
}

/**
 * The sealed token's format: base64 of a version byte, the GCM IV's length and the IV, then the ciphertext (with its
 * tag). The IV is the one the cipher chose, as the Keystore insists.
 */
object TokenSealing {
    private const val VERSION: Byte = 1
    private const val TRANSFORMATION = "AES/GCM/NoPadding"
    private const val TAG_BITS = 128

    fun seal(token: String, key: SecretKey): String {
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, key)
        val iv = cipher.iv
        val ciphertext = cipher.doFinal(token.toByteArray(Charsets.UTF_8))
        val packed = ByteBuffer.allocate(2 + iv.size + ciphertext.size)
            .put(VERSION)
            .put(iv.size.toByte())
            .put(iv)
            .put(ciphertext)
            .array()
        return Base64.getEncoder().encodeToString(packed)
    }

    fun open(sealed: String, key: SecretKey): String {
        val buffer = ByteBuffer.wrap(Base64.getDecoder().decode(sealed))
        require(buffer.remaining() > 2 && buffer.get() == VERSION) { "Unknown sealed token format" }
        val ivLength = buffer.get().toInt()
        require(ivLength in 12..16 && buffer.remaining() > ivLength) { "Damaged sealed token" }
        val iv = ByteArray(ivLength).also { buffer.get(it) }
        val ciphertext = ByteArray(buffer.remaining()).also { buffer.get(it) }
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(TAG_BITS, iv))
        return String(cipher.doFinal(ciphertext), Charsets.UTF_8)
    }
}
