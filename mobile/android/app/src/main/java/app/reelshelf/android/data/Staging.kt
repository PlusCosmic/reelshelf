package app.reelshelf.android.data

import android.content.Context
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.provider.MediaStore
import android.provider.OpenableColumns
import app.reelshelf.core.upload.RecordedAt
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import java.time.Instant
import java.util.UUID

/** A video copied into the app's own storage, with what the upload needs to know about it. */
data class StagedClip(
    val id: String,
    val file: File,
    val displayName: String,
    val durationSeconds: Double?,
    val recordedAt: Instant,
) {
    val sizeBytes: Long get() = file.length()

    /** The file name without its extension: the clip's title, as the website names uploads. */
    val title: String get() = displayName.substringBeforeLast('.').ifBlank { displayName }
}

/**
 * Copies picked or shared videos into private storage straight away, so the upload never depends on a temporary
 * `content://` grant that ends with the activity.
 */
class Staging(private val context: Context, private val directory: File) {
    suspend fun stage(uri: Uri): StagedClip = withContext(Dispatchers.IO) {
        val id = UUID.randomUUID().toString()
        val info = describe(uri)
        val extension = info.name.substringAfterLast('.', "mp4").lowercase().take(5).ifBlank { "mp4" }
        directory.mkdirs()
        val file = File(directory, "$id.$extension")
        val input = context.contentResolver.openInputStream(uri) ?: throw IOException("Nothing to read at $uri")
        input.use { source -> file.outputStream().use { source.copyTo(it, BUFFER_BYTES) } }
        inspect(id, file, info.name, info.modifiedMillis)
    }

    /** Reads a staged (or trimmed) file's length and recording date. */
    fun inspect(id: String, file: File, displayName: String, modifiedMillis: Long?): StagedClip {
        val retriever = MediaMetadataRetriever()
        val (durationMs, date) = try {
            retriever.setDataSource(file.path)
            retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull() to
                retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DATE)
        } catch (error: RuntimeException) {
            null to null
        } finally {
            retriever.release()
        }
        val recordedAt = RecordedAt.resolve(date, modifiedMillis ?: file.lastModified(), Instant.now())
        return StagedClip(id, file, displayName, durationMs?.let { it / 1000.0 }, recordedAt)
    }

    fun delete(file: File) {
        if (file.parentFile == directory) file.delete()
    }

    fun clear() {
        directory.listFiles()?.forEach { it.delete() }
    }

    fun newFile(extension: String = "mp4"): File {
        directory.mkdirs()
        return File(directory, "${UUID.randomUUID()}.$extension")
    }

    private data class SourceInfo(val name: String, val modifiedMillis: Long?)

    private fun describe(uri: Uri): SourceInfo {
        var name: String? = null
        var modified: Long? = null
        try {
            // Every column: providers refuse a query naming one they don't have, and each has different ones.
            context.contentResolver.query(uri, null, null, null, null)?.use { cursor ->
                if (cursor.moveToFirst()) {
                    name = cursor.stringOrNull(OpenableColumns.DISPLAY_NAME)
                    modified = cursor.longOrNull(MediaStore.MediaColumns.DATE_TAKEN)
                        ?: cursor.longOrNull(MediaStore.MediaColumns.DATE_MODIFIED)?.let { it * 1000 }
                }
            }
        } catch (error: IllegalArgumentException) {
            // A provider that doesn't know a column; the name and dates fall back below.
        }
        val fallback = uri.lastPathSegment?.substringAfterLast('/')?.takeIf { it.contains('.') } ?: "clip.mp4"
        return SourceInfo(name?.takeIf { it.isNotBlank() } ?: fallback, modified?.takeIf { it > 0 })
    }

    private fun android.database.Cursor.stringOrNull(column: String): String? =
        getColumnIndex(column).takeIf { it >= 0 && !isNull(it) }?.let(::getString)

    private fun android.database.Cursor.longOrNull(column: String): Long? =
        getColumnIndex(column).takeIf { it >= 0 && !isNull(it) }?.let(::getLong)

    private companion object {
        const val BUFFER_BYTES = 256 * 1024
    }
}
