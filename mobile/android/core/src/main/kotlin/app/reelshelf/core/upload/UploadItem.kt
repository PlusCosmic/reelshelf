package app.reelshelf.core.upload

import kotlinx.serialization.Serializable

/** Where a queued clip is in its upload. */
@Serializable
enum class UploadState {
    /** Waiting its turn, or for [UploadItem.nextAttemptAt]. */
    Queued,

    /** Prepared, with parts going up. */
    Uploading,

    /** On the shelf. */
    Done,

    /** The library already has this exact file. */
    Duplicate,

    /** Longer than the plan's longest clip. */
    TooLong,

    /** The plan has no room for it. */
    LibraryFull,

    /** The API asked for something only a newer app can do. */
    UpdateRequired,

    /** Out of tries, or refused for good. */
    Failed;

    val isFinished: Boolean get() = this != Queued && this != Uploading
}

/**
 * One clip in the upload queue: the staged copy of the file, what the upload sheet decided for it, and the
 * multipart upload's progress (its clip, upload id and each sent part's ETag), so an upload carries on where it
 * stopped after the app or phone restarts.
 */
@Serializable
data class UploadItem(
    val id: String,
    val batchId: String,
    /** The staged file, in the app's private storage. */
    val path: String,
    val fileName: String,
    val title: String,
    val sizeBytes: Long,
    val durationSeconds: Double?,
    /** When the clip was recorded, epoch milliseconds. */
    val recordedAt: Long,
    val gameCategoryId: String,
    val gameName: String,
    val state: UploadState = UploadState.Queued,
    val md5: String? = null,
    val clipId: String? = null,
    val uploadId: String? = null,
    val partSize: Long? = null,
    val partCount: Int? = null,
    /** Sent parts' ETags by part number. */
    val parts: Map<Int, String> = emptyMap(),
    val attempts: Int = 0,
    val nextAttemptAt: Long? = null,
    val problem: String? = null,
    val createdAt: Long = 0,
    val updatedAt: Long = 0,
) {
    val sentBytes: Long get() = PartPlan.sentBytes(this)

    val progress: Float
        get() = when {
            state == UploadState.Done -> 1f
            sizeBytes <= 0 -> 0f
            else -> (sentBytes.toFloat() / sizeBytes).coerceIn(0f, 1f)
        }
}

/** What a finished batch came to, for its notification. */
data class BatchSummary(
    val uploaded: Int,
    val duplicates: Int,
    val tooLong: Int,
    val libraryFull: Int,
    val failed: Int,
    val updateRequired: Int,
) {
    val total: Int get() = uploaded + duplicates + tooLong + libraryFull + failed + updateRequired

    companion object {
        fun of(items: List<UploadItem>) = BatchSummary(
            uploaded = items.count { it.state == UploadState.Done },
            duplicates = items.count { it.state == UploadState.Duplicate },
            tooLong = items.count { it.state == UploadState.TooLong },
            libraryFull = items.count { it.state == UploadState.LibraryFull },
            failed = items.count { it.state == UploadState.Failed },
            updateRequired = items.count { it.state == UploadState.UpdateRequired },
        )
    }
}
