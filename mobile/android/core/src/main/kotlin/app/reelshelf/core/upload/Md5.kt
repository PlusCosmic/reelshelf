package app.reelshelf.core.upload

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.security.MessageDigest

/** The lowercase hex MD5 of a file, which the API uses to spot a clip the library already has. */
suspend fun md5Hex(file: File): String = withContext(Dispatchers.IO) {
    val digest = MessageDigest.getInstance("MD5")
    file.inputStream().buffered().use { input ->
        val buffer = ByteArray(256 * 1024)
        while (true) {
            val read = input.read(buffer)
            if (read < 0) break
            digest.update(buffer, 0, read)
        }
    }
    digest.digest().joinToString("") { "%02x".format(it) }
}
