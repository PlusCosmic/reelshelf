package app.reelshelf.android.data

import android.content.Context
import android.media.MediaMetadataRetriever
import android.net.Uri
import androidx.annotation.OptIn
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.UnstableApi
import androidx.media3.transformer.Composition
import androidx.media3.transformer.EditedMediaItem
import androidx.media3.transformer.ExportException
import androidx.media3.transformer.ExportResult
import androidx.media3.transformer.ProgressHolder
import androidx.media3.transformer.Transformer
import app.reelshelf.core.plan.TrimBudget
import app.reelshelf.core.plan.TrimSelection
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

/**
 * Trims a staged clip on the phone with Media3 Transformer before it uploads. It first cuts without re-encoding
 * (starting on the keyframe at or before the selection, so it is quick and lossless); only when that lands more than
 * a second past [limitSeconds] does it re-encode the selection to H.264 so it fits exactly.
 */
@OptIn(UnstableApi::class)
class ClipTrimmer(private val context: Context) {
    suspend fun trim(
        source: File,
        selection: TrimSelection,
        limitSeconds: Int?,
        output: File,
        onProgress: (Float) -> Unit,
    ): File {
        val passthrough = runCatching {
            export(source, selection, output, reencode = false) { onProgress(it * PASSTHROUGH_SHARE) }
        }.getOrNull()

        val fits = passthrough != null && (
            limitSeconds == null || !TrimBudget.needsReencode(durationSeconds(output), limitSeconds.toDouble())
            )
        if (fits) {
            onProgress(1f)
            return output
        }

        output.delete()
        export(source, selection, output, reencode = true) { onProgress(PASSTHROUGH_SHARE + it * (1 - PASSTHROUGH_SHARE)) }
        onProgress(1f)
        return output
    }

    private suspend fun export(
        source: File,
        selection: TrimSelection,
        output: File,
        reencode: Boolean,
        onProgress: (Float) -> Unit,
    ) = withContext(Dispatchers.Main) {
        val clipping = MediaItem.ClippingConfiguration.Builder()
            .setStartPositionMs((selection.start * 1000).toLong())
            .setEndPositionMs((selection.end * 1000).toLong())
            // A start "on a keyframe" lets Transformer copy the samples as they are rather than decode them.
            .setStartsAtKeyFrame(!reencode)
            .build()
        val item = MediaItem.Builder().setUri(Uri.fromFile(source)).setClippingConfiguration(clipping).build()
        val builder = Transformer.Builder(context)
        if (reencode) builder.setVideoMimeType(MimeTypes.VIDEO_H264)

        coroutineScope {
            var transformer: Transformer? = null
            val progress = launch {
                val holder = ProgressHolder()
                while (isActive) {
                    if (transformer?.getProgress(holder) == Transformer.PROGRESS_STATE_AVAILABLE) {
                        onProgress(holder.progress / 100f)
                    }
                    delay(PROGRESS_POLL_MS)
                }
            }
            try {
                suspendCancellableCoroutine { continuation ->
                    val listener = object : Transformer.Listener {
                        override fun onCompleted(composition: Composition, exportResult: ExportResult) {
                            continuation.resume(Unit)
                        }

                        override fun onError(
                            composition: Composition,
                            exportResult: ExportResult,
                            exportException: ExportException,
                        ) {
                            continuation.resumeWithException(IOException("Trimming failed", exportException))
                        }
                    }
                    val started = builder.addListener(listener).build()
                    transformer = started
                    continuation.invokeOnCancellation { started.cancel() }
                    started.start(EditedMediaItem.Builder(item).build(), output.path)
                }
            } finally {
                progress.cancel()
            }
        }
    }

    private fun durationSeconds(file: File): Double {
        val retriever = MediaMetadataRetriever()
        return try {
            retriever.setDataSource(file.path)
            (retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull() ?: 0L) / 1000.0
        } catch (error: RuntimeException) {
            Double.MAX_VALUE
        } finally {
            retriever.release()
        }
    }

    private companion object {
        const val PASSTHROUGH_SHARE = 0.3f
        const val PROGRESS_POLL_MS = 200L
    }
}
