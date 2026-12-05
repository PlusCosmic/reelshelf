package app.reelshelf.core.upload

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okio.BufferedSink
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile

/**
 * PUTs a part straight to storage's presigned URL. [client] must not add the app's token: these URLs go to
 * storage, not the API.
 */
class OkHttpPartTransport(private val client: OkHttpClient) : PartTransport {
    override suspend fun put(url: String, file: File, range: LongRange, onBytes: (Long) -> Unit): PartResult =
        withContext(Dispatchers.IO) {
            val request = Request.Builder().url(url).put(FileSliceBody(file, range, onBytes)).build()
            try {
                client.newCall(request).execute().use { response ->
                    when {
                        response.isSuccessful -> response.header("ETag")
                            ?.let { PartResult.Sent(it) }
                            ?: PartResult.Failed
                        response.code == 403 -> PartResult.UrlRefused
                        response.code == 404 || response.code == 400 -> PartResult.UploadGone
                        else -> PartResult.Failed
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: IOException) {
                PartResult.Failed
            }
        }
}

/** [range] of [file], streamed in small reads, reporting bytes written so far. */
internal class FileSliceBody(
    private val file: File,
    private val range: LongRange,
    private val onBytes: (Long) -> Unit,
) : RequestBody() {
    override fun contentType(): MediaType? = null

    override fun contentLength(): Long = range.last - range.first + 1

    override fun writeTo(sink: BufferedSink) {
        RandomAccessFile(file, "r").use { input ->
            input.seek(range.first)
            val buffer = ByteArray(BUFFER_BYTES)
            var written = 0L
            val total = contentLength()
            while (written < total) {
                val read = input.read(buffer, 0, minOf(buffer.size.toLong(), total - written).toInt())
                if (read < 0) throw IOException("${file.name} ended early")
                sink.write(buffer, 0, read)
                written += read
                onBytes(written)
            }
        }
    }

    private companion object {
        const val BUFFER_BYTES = 64 * 1024
    }
}
