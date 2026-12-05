package app.reelshelf.android.data

import android.content.ContentValues
import android.content.Context
import android.media.MediaScannerConnection
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import java.io.File
import java.io.IOException

/**
 * Downloads a clip through `GET /api/ffmpeg/download/{videoId}` (a redirect to a short-lived file URL) into the
 * phone's video collection, so it shows in Photos and the gallery.
 */
class SaveToPhotos(private val context: Context, private val client: OkHttpClient, private val origin: String) {
    /** [h264] asks for the stream service's H.264 copy, for phones whose gallery can't play AV1. */
    suspend fun save(videoId: String, title: String, h264: Boolean, onProgress: (Float?) -> Unit) =
        withContext(Dispatchers.IO) {
            val url = buildString {
                append(origin.trimEnd('/')).append("/api/ffmpeg/download/").append(videoId)
                if (h264) append("?format=h264")
            }
            client.newCall(Request.Builder().url(url).build()).execute().use { response ->
                if (!response.isSuccessful) throw IOException("Download answered ${response.code}")
                val body = response.body
                val total = body.contentLength().takeIf { it > 0 }
                val name = fileName(title)
                val resolver = context.contentResolver
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    val values = ContentValues().apply {
                        put(MediaStore.Video.Media.DISPLAY_NAME, name)
                        put(MediaStore.Video.Media.MIME_TYPE, "video/mp4")
                        put(MediaStore.Video.Media.RELATIVE_PATH, "${Environment.DIRECTORY_MOVIES}/Reelshelf")
                        put(MediaStore.Video.Media.IS_PENDING, 1)
                    }
                    val collection = MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY)
                    val item = resolver.insert(collection, values) ?: throw IOException("Photos refused the clip")
                    try {
                        resolver.openOutputStream(item)?.use { out -> copy(body.byteStream(), out, total, onProgress) }
                            ?: throw IOException("Photos refused the clip")
                        values.clear()
                        values.put(MediaStore.Video.Media.IS_PENDING, 0)
                        resolver.update(item, values, null, null)
                    } catch (error: IOException) {
                        resolver.delete(item, null, null)
                        throw error
                    }
                } else {
                    saveLegacy(name, body.byteStream(), total, onProgress)
                }
            }
        }

    /**
     * Android 9, before MediaStore took new files itself: a file in Movies/Reelshelf on shared storage, then a scan
     * so the gallery lists it.
     */
    private fun saveLegacy(name: String, input: java.io.InputStream, total: Long?, onProgress: (Float?) -> Unit) {
        val storage = System.getenv("EXTERNAL_STORAGE") ?: throw IOException("No shared storage")
        val directory = File(File(storage, Environment.DIRECTORY_MOVIES), "Reelshelf")
        if (!directory.isDirectory && !directory.mkdirs()) throw IOException("Couldn't make ${directory.path}")
        val file = File(directory, name)
        file.outputStream().use { out -> copy(input, out, total, onProgress) }
        MediaScannerConnection.scanFile(context, arrayOf(file.absolutePath), arrayOf("video/mp4"), null)
    }

    private fun copy(input: java.io.InputStream, output: java.io.OutputStream, total: Long?, onProgress: (Float?) -> Unit) {
        val buffer = ByteArray(256 * 1024)
        var copied = 0L
        while (true) {
            val read = input.read(buffer)
            if (read < 0) break
            output.write(buffer, 0, read)
            copied += read
            onProgress(total?.let { (copied.toFloat() / it).coerceIn(0f, 1f) })
        }
    }

    private fun fileName(title: String): String {
        val safe = title.replace(Regex("[\\\\/:*?\"<>|]"), " ").trim().take(80).ifBlank { "Reelshelf clip" }
        return "$safe.mp4"
    }
}
