package app.reelshelf.core.upload

import app.reelshelf.api.models.CompleteUploadRequest
import app.reelshelf.api.models.CompletedUpload
import app.reelshelf.api.models.CompletedUploadPart
import app.reelshelf.api.models.CreateClipResponse
import app.reelshelf.api.models.PresignUploadPartsRequest
import app.reelshelf.api.models.PresignedUploadParts
import app.reelshelf.api.models.UploadedPart
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.ReelshelfApi
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.api.map
import java.time.Instant
import java.time.OffsetDateTime
import java.time.ZoneOffset
import java.util.UUID

/** [UploadBackend] over the generated client. */
class ApiUploadBackend(private val api: ReelshelfApi) : UploadBackend {
    override suspend fun prepare(item: UploadItem): ApiResult<CreateClipResponse> = apiCall {
        api.clips.createVideo(
            categoryId = UUID.fromString(item.gameCategoryId),
            videoTitle = item.title,
            fileSize = item.sizeBytes,
            createdAt = OffsetDateTime.ofInstant(Instant.ofEpochMilli(item.recordedAt), ZoneOffset.UTC),
            md5Hash = item.md5,
            durationSeconds = item.durationSeconds,
        )
    }

    override suspend fun listParts(clipId: String, uploadId: String): ApiResult<List<UploadedPart>> =
        apiCall { api.uploads.listUploadParts(UUID.fromString(clipId), uploadId) }.map { it.parts }

    override suspend fun presign(
        clipId: String,
        uploadId: String,
        partNumbers: List<Int>,
    ): ApiResult<PresignedUploadParts> = apiCall {
        api.uploads.presignUploadParts(UUID.fromString(clipId), PresignUploadPartsRequest(uploadId, partNumbers))
    }

    override suspend fun complete(clipId: String, uploadId: String, parts: Map<Int, String>): ApiResult<CompletedUpload> =
        apiCall {
            val sorted = parts.toSortedMap().map { (number, etag) -> CompletedUploadPart(number, etag) }
            api.uploads.completeUpload(UUID.fromString(clipId), CompleteUploadRequest(uploadId, sorted))
        }

    override suspend fun deleteClip(clipId: String): ApiResult<Unit> =
        apiCall { api.clips.deleteClip(UUID.fromString(clipId)) }
}
