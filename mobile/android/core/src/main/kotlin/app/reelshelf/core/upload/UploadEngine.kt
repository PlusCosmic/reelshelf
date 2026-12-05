package app.reelshelf.core.upload

import app.reelshelf.api.models.CompletedUpload
import app.reelshelf.api.models.CreateClipResponse
import app.reelshelf.api.models.PresignedUploadParts
import app.reelshelf.api.models.UploadedPart
import app.reelshelf.core.api.ApiFailure
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.isTransient
import app.reelshelf.core.api.status
import kotlinx.coroutines.delay
import java.io.File

/** The API calls an upload makes. */
interface UploadBackend {
    suspend fun prepare(item: UploadItem): ApiResult<CreateClipResponse>
    suspend fun listParts(clipId: String, uploadId: String): ApiResult<List<UploadedPart>>
    suspend fun presign(clipId: String, uploadId: String, partNumbers: List<Int>): ApiResult<PresignedUploadParts>
    suspend fun complete(clipId: String, uploadId: String, parts: Map<Int, String>): ApiResult<CompletedUpload>
    suspend fun deleteClip(clipId: String): ApiResult<Unit>
}

/** What putting one part to its presigned URL came to. */
sealed interface PartResult {
    data class Sent(val etag: String) : PartResult

    /** 403: the URL expired or was refused; a fresh one may work. */
    data object UrlRefused : PartResult

    /** 404 or 400: storage no longer has the upload. */
    data object UploadGone : PartResult

    data object Failed : PartResult
}

fun interface PartTransport {
    /** PUTs [range] of [file] to [url], reporting bytes as they go. */
    suspend fun put(url: String, file: File, range: LongRange, onBytes: (Long) -> Unit): PartResult
}

interface UploadClock {
    fun now(): Long
    suspend fun sleep(millis: Long)

    object System : UploadClock {
        override fun now(): Long = java.lang.System.currentTimeMillis()
        override suspend fun sleep(millis: Long) = delay(millis)
    }
}

/** What one go at uploading a clip came to. */
enum class UploadOutcome {
    Done,
    Duplicate,
    TooLong,
    LibraryFull,

    /** Failed this time; it waits for its retry. */
    RetryLater,
    Failed,

    /** 426, or a protocol only a newer app speaks: uploads stop until the app is updated. */
    UpdateRequired,

    /** 401: uploads stop until the app is signed in again. */
    SignedOut,
}

/**
 * Uploads one queued clip with the API's multipart protocol (`s3-multipart`), as the desktop uploader does: MD5,
 * prepare (`CreateVideo`), parts to presigned URLs in batches with retries, then complete. Every step is saved with
 * [save], so a clip resumes from the parts storage already holds (`GET …/upload/parts`) after a restart.
 */
class UploadEngine(
    private val backend: UploadBackend,
    private val transport: PartTransport,
    private val md5: suspend (File) -> String,
    private val save: suspend (UploadItem) -> Unit,
    private val clock: UploadClock = UploadClock.System,
    private val onProgress: (UploadItem, Long) -> Unit = { _, _ -> },
) {
    private val urls = HashMap<Int, Pair<String, Long>>()

    suspend fun upload(start: UploadItem): Pair<UploadItem, UploadOutcome> {
        var item = start.copy(problem = null)
        val file = File(item.path)
        if (!file.isFile) {
            return finish(item, UploadState.Failed, UploadOutcome.Failed, PROBLEM_FILE_MISSING)
        }

        if (item.state == UploadState.Uploading && item.clipId != null && item.uploadId != null) {
            when (val reconciled = reconcile(item)) {
                is Step.Continue -> item = reconciled.item
                is Step.Stop -> return reconciled.result
            }
        }

        if (item.clipId == null) {
            when (val prepared = prepare(item, file)) {
                is Step.Continue -> item = prepared.item
                is Step.Stop -> return prepared.result
            }
        }

        when (val sent = sendParts(item, file)) {
            is Step.Continue -> item = sent.item
            is Step.Stop -> return sent.result
        }

        return complete(item)
    }

    private suspend fun reconcile(item: UploadItem): Step {
        val clipId = item.clipId ?: return Step.Continue(item)
        val uploadId = item.uploadId ?: return Step.Continue(item)
        return when (val listed = backend.listParts(clipId, uploadId)) {
            is ApiResult.Failure -> when {
                listed.failure.status == 404 -> Step.Continue(giveUpUpload(item))
                else -> Step.Stop(stopOrRetry(item, listed.failure))
            }
            is ApiResult.Success -> {
                val partCount = item.partCount ?: 0
                val held = listed.value
                    .filter { it.partNumber in 1..partCount && it.etag.isNotEmpty() }
                    .filter { it.propertySize == PartPlan.length(item, it.partNumber) }
                    .associate { it.partNumber to it.etag }
                val next = item.copy(parts = held, updatedAt = clock.now())
                save(next)
                Step.Continue(next)
            }
        }
    }

    private suspend fun prepare(start: UploadItem, file: File): Step {
        var item = start
        if (item.md5 == null) {
            item = item.copy(md5 = md5(file))
            save(item)
        }

        val prepared = when (val answer = backend.prepare(item)) {
            is ApiResult.Success -> answer.value
            is ApiResult.Failure -> return Step.Stop(prepareRefused(item, answer.failure))
        }

        val multipart = prepared.upload.multipart
        if (prepared.upload.protocol != UploadProblems.MULTIPART_PROTOCOL || multipart == null) {
            // Only a newer app can upload there; give the reservation back.
            backend.deleteClip(prepared.clipId.toString())
            return Step.Stop(finish(item, UploadState.UpdateRequired, UploadOutcome.UpdateRequired, null))
        }

        val next = item.copy(
            state = UploadState.Uploading,
            clipId = prepared.clipId.toString(),
            uploadId = multipart.uploadId,
            partSize = multipart.partSize,
            partCount = multipart.partCount,
            parts = emptyMap(),
            updatedAt = clock.now(),
        )
        save(next)
        return Step.Continue(next)
    }

    private suspend fun prepareRefused(item: UploadItem, failure: ApiFailure): Pair<UploadItem, UploadOutcome> {
        stopReason(failure)?.let { return item to it }
        val http = failure as? ApiFailure.Http
        return when {
            http?.status == 409 -> finish(item, UploadState.Duplicate, UploadOutcome.Duplicate, null)
            http?.status == 403 && http.problemTitle == UploadProblems.PLAN_LIMIT_TITLE ->
                finish(item, UploadState.LibraryFull, UploadOutcome.LibraryFull, http.detail)
            http?.status == 422 && UploadProblems.isAboutPlanLimit(http.detail) ->
                finish(item, UploadState.LibraryFull, UploadOutcome.LibraryFull, http.detail)
            http?.status == 422 && UploadProblems.isAboutLength(http.detail) ->
                finish(item, UploadState.TooLong, UploadOutcome.TooLong, http.detail)
            http?.status == 404 -> finish(item, UploadState.Failed, UploadOutcome.Failed, PROBLEM_BOOK_GONE)
            failure.isTransient -> retryLater(item, failure.describe())
            else -> finish(item, UploadState.Failed, UploadOutcome.Failed, failure.describe())
        }
    }

    private suspend fun sendParts(start: UploadItem, file: File): Step {
        var item = start
        urls.clear()
        val pending = PartPlan.pending(item)
        onProgress(item, item.sentBytes)

        for ((index, number) in pending.withIndex()) {
            when (val sent = sendPart(item, file, number, pending.subList(index, pending.size))) {
                is PartStep.Sent -> {
                    item = item.copy(parts = item.parts + (number to sent.etag), updatedAt = clock.now())
                    save(item)
                    onProgress(item, item.sentBytes)
                }
                PartStep.UploadGone ->
                    return Step.Stop(retryLater(giveUpUpload(item), null, countAttempt = false, waitMs = 0))
                is PartStep.Stopped -> return Step.Stop(item to sent.outcome)
                PartStep.Failed -> return Step.Stop(retryLater(item, PROBLEM_PART_FAILED))
            }
        }
        return Step.Continue(item)
    }

    private suspend fun sendPart(item: UploadItem, file: File, number: Int, upcoming: List<Int>): PartStep {
        val range = PartPlan.range(item, number)
        val before = item.sentBytes
        for (attempt in 0..Backoff.partRetryDelaysMs.size) {
            when (val url = partUrl(item, number, upcoming)) {
                is UrlStep.Url -> when (
                    val result = transport.put(url.url, file, range) { bytes -> onProgress(item, before + bytes) }
                ) {
                    is PartResult.Sent -> if (result.etag.isNotEmpty()) return PartStep.Sent(result.etag)
                    PartResult.UploadGone -> return PartStep.UploadGone
                    PartResult.UrlRefused -> urls.remove(number)
                    PartResult.Failed -> Unit
                }
                UrlStep.UploadGone -> return PartStep.UploadGone
                is UrlStep.Stopped -> return PartStep.Stopped(url.outcome)
                UrlStep.Failed -> Unit
            }
            val delayMs = Backoff.partRetryDelaysMs.getOrNull(attempt) ?: break
            clock.sleep(delayMs)
        }
        return PartStep.Failed
    }

    /** A fresh presigned URL for [number], asking for the next batch of [upcoming] parts' URLs when needed. */
    private suspend fun partUrl(item: UploadItem, number: Int, upcoming: List<Int>): UrlStep {
        urls[number]?.let { (url, expiresAt) ->
            if (expiresAt - URL_MARGIN_MS > clock.now()) return UrlStep.Url(url)
        }
        val clipId = item.clipId ?: return UrlStep.UploadGone
        val uploadId = item.uploadId ?: return UrlStep.UploadGone
        val batch = upcoming.take(URL_BATCH).ifEmpty { listOf(number) }
        return when (val answer = backend.presign(clipId, uploadId, batch)) {
            is ApiResult.Failure -> {
                val stop = stopReason(answer.failure)
                when {
                    stop != null -> UrlStep.Stopped(stop)
                    answer.failure.status == 404 -> UrlStep.UploadGone
                    else -> UrlStep.Failed
                }
            }
            is ApiResult.Success -> {
                val expiresAt = answer.value.expiresAt.toInstant().toEpochMilli()
                answer.value.parts.forEach { urls[it.partNumber] = it.url to expiresAt }
                urls[number]?.let { UrlStep.Url(it.first) } ?: UrlStep.Failed
            }
        }
    }

    private suspend fun complete(item: UploadItem): Pair<UploadItem, UploadOutcome> {
        val clipId = item.clipId ?: return retryLater(item, null)
        val uploadId = item.uploadId ?: return retryLater(item, null)
        return when (val answer = backend.complete(clipId, uploadId, item.parts)) {
            is ApiResult.Success -> finish(item, UploadState.Done, UploadOutcome.Done, null)
            is ApiResult.Failure -> {
                val failure = answer.failure
                stopReason(failure)?.let { return item to it }
                val http = failure as? ApiFailure.Http
                when {
                    http?.status == 403 && http.problemTitle == UploadProblems.PLAN_LIMIT_TITLE ->
                        finish(item, UploadState.LibraryFull, UploadOutcome.LibraryFull, http.detail)
                    http?.status == 422 && UploadProblems.isAboutPlanLimit(http.detail) ->
                        finish(item, UploadState.LibraryFull, UploadOutcome.LibraryFull, http.detail)
                    http?.status == 422 && UploadProblems.isAboutLength(http.detail) ->
                        finish(item, UploadState.TooLong, UploadOutcome.TooLong, http.detail)
                    http?.status == 409 -> finish(item, UploadState.Duplicate, UploadOutcome.Duplicate, null)
                    http?.status == 503 -> retryLater(item, failure.describe(), countAttempt = false, waitMs = CHECK_RETRY_MS)
                    http?.status == 404 || http?.status == 400 ->
                        retryLater(giveUpUpload(item), failure.describe(), countAttempt = true, waitMs = 0)
                    failure.isTransient -> retryLater(item, failure.describe())
                    else -> finish(item, UploadState.Failed, UploadOutcome.Failed, failure.describe())
                }
            }
        }
    }

    /** Forgets an upload storage no longer has, giving its reservation back, so the clip is prepared again. */
    private suspend fun giveUpUpload(item: UploadItem): UploadItem {
        item.clipId?.let { backend.deleteClip(it) }
        val next = item.copy(
            state = UploadState.Queued,
            clipId = null,
            uploadId = null,
            partSize = null,
            partCount = null,
            parts = emptyMap(),
            updatedAt = clock.now(),
        )
        save(next)
        return next
    }

    private suspend fun retryLater(
        item: UploadItem,
        problem: String?,
        countAttempt: Boolean = true,
        waitMs: Long? = null,
    ): Pair<UploadItem, UploadOutcome> {
        val attempts = if (countAttempt) item.attempts + 1 else item.attempts
        if (attempts >= Backoff.MAX_ATTEMPTS) {
            return finish(item.copy(attempts = attempts), UploadState.Failed, UploadOutcome.Failed, problem)
        }
        val wait = waitMs ?: Backoff.clipRetryDelayMs(attempts)
        val next = item.copy(
            attempts = attempts,
            nextAttemptAt = clock.now() + wait,
            problem = problem,
            updatedAt = clock.now(),
        )
        save(next)
        return next to UploadOutcome.RetryLater
    }

    private suspend fun stopOrRetry(item: UploadItem, failure: ApiFailure): Pair<UploadItem, UploadOutcome> =
        stopReason(failure)?.let { item to it } ?: retryLater(item, failure.describe())

    private suspend fun finish(
        item: UploadItem,
        state: UploadState,
        outcome: UploadOutcome,
        problem: String?,
    ): Pair<UploadItem, UploadOutcome> {
        val next = item.copy(state = state, problem = problem, nextAttemptAt = null, updatedAt = clock.now())
        save(next)
        return next to outcome
    }

    private sealed interface Step {
        data class Continue(val item: UploadItem) : Step
        data class Stop(val result: Pair<UploadItem, UploadOutcome>) : Step
    }

    private sealed interface PartStep {
        data class Sent(val etag: String) : PartStep
        data object UploadGone : PartStep
        data object Failed : PartStep
        data class Stopped(val outcome: UploadOutcome) : PartStep
    }

    private sealed interface UrlStep {
        data class Url(val url: String) : UrlStep
        data object UploadGone : UrlStep
        data object Failed : UrlStep
        data class Stopped(val outcome: UploadOutcome) : UrlStep
    }

    companion object {
        /** Presigned URLs asked for at once. */
        const val URL_BATCH = 10

        /** A URL this close to expiring is asked for again. */
        const val URL_MARGIN_MS = 5 * 60_000L

        /** A completion the API couldn't check just now (503) is asked again after this. */
        const val CHECK_RETRY_MS = 60_000L

        const val PROBLEM_FILE_MISSING = "file_missing"
        const val PROBLEM_BOOK_GONE = "book_gone"
        const val PROBLEM_PART_FAILED = "part_failed"

        /** 401 and 426 stop every upload, not just this one. */
        fun stopReason(failure: ApiFailure): UploadOutcome? = when (failure.status) {
            401 -> UploadOutcome.SignedOut
            426 -> UploadOutcome.UpdateRequired
            else -> null
        }

        private fun ApiFailure.describe(): String = when (this) {
            is ApiFailure.Http -> detail ?: "HTTP $status"
            is ApiFailure.Network -> cause.message ?: cause.javaClass.simpleName
        }
    }
}
