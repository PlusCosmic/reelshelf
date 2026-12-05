package app.reelshelf.core.upload

import app.reelshelf.api.models.ClipVideoStatus
import app.reelshelf.api.models.CompletedUpload
import app.reelshelf.api.models.CreateClipResponse
import app.reelshelf.api.models.MultipartUploadInfo
import app.reelshelf.api.models.PresignedUploadPart
import app.reelshelf.api.models.PresignedUploadParts
import app.reelshelf.api.models.UploadTarget
import app.reelshelf.api.models.UploadedPart
import app.reelshelf.core.api.ApiFailure
import app.reelshelf.core.api.ApiResult
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.time.OffsetDateTime
import java.util.UUID

class UploadEngineTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val clipId: UUID = UUID.fromString("0f5a9e0e-1111-4c2a-9c1f-0b5d6e7a8c9d")
    private lateinit var file: File
    private val backend = FakeBackend()
    private val transport = FakeTransport()
    private val clock = FakeClock()
    private val saved = mutableListOf<UploadItem>()

    private val engine by lazy {
        UploadEngine(backend, transport, md5 = { "d41d8cd98f00b204e9800998ecf8427e" }, save = { saved += it }, clock = clock)
    }

    @Before
    fun setUp() {
        file = folder.newFile("clip.mp4").apply { writeBytes(ByteArray(25) { it.toByte() }) }
    }

    private fun item() = UploadItem(
        id = "item-1",
        batchId = "batch",
        path = file.path,
        fileName = "clip.mp4",
        title = "clip",
        sizeBytes = 25,
        durationSeconds = 12.5,
        recordedAt = 0,
        gameCategoryId = UUID.randomUUID().toString(),
        gameName = "Apex Legends",
    )

    @Test
    fun `uploads every part and completes`() = runTest {
        val (done, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.Done, outcome)
        assertEquals(UploadState.Done, done.state)
        assertEquals(mapOf(1 to "etag-1", 2 to "etag-2", 3 to "etag-3"), done.parts)
        assertEquals(listOf(0L..9L, 10L..19L, 20L..24L), transport.ranges)
        assertEquals(listOf(listOf(1, 2, 3)), backend.presigned)
        assertEquals(mapOf(1 to "etag-1", 2 to "etag-2", 3 to "etag-3"), backend.completedWith)
        assertEquals("d41d8cd98f00b204e9800998ecf8427e", backend.preparedMd5)
        assertEquals(UploadState.Uploading, saved.first { it.clipId != null }.state)
    }

    @Test
    fun `a duplicate is skipped without failing`() = runTest {
        backend.prepareAnswer = ApiResult.Failure(ApiFailure.Http(409, "\"Already there\""))
        val (item, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.Duplicate, outcome)
        assertEquals(UploadState.Duplicate, item.state)
        assertEquals(0, transport.ranges.size)
    }

    @Test
    fun `a full plan marks the clip library full`() = runTest {
        backend.prepareAnswer = ApiResult.Failure(
            ApiFailure.Http(403, "{\"title\":\"Plan Limit Reached\",\"detail\":\"Your plan keeps up to 60 minutes.\"}"),
        )
        val (item, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.LibraryFull, outcome)
        assertEquals(UploadState.LibraryFull, item.state)
    }

    @Test
    fun `a clip refused for its length is too long`() = runTest {
        backend.prepareAnswer = ApiResult.Failure(
            ApiFailure.Http(422, "{\"title\":\"Unprocessable Content\",\"detail\":\"Your plan keeps clips up to 5 minutes.\"}"),
        )
        assertEquals(UploadOutcome.TooLong, engine.upload(item()).second)
    }

    @Test
    fun `an unknown protocol gives the reservation back and asks for an update`() = runTest {
        backend.protocol = "tus"
        val (item, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.UpdateRequired, outcome)
        assertEquals(UploadState.UpdateRequired, item.state)
        assertEquals(listOf(clipId.toString()), backend.deleted)
    }

    @Test
    fun `426 and 401 stop without spending a try`() = runTest {
        backend.prepareAnswer = ApiResult.Failure(ApiFailure.Http(426, "{\"error\":\"client_too_old\"}"))
        val (updating, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.UpdateRequired, outcome)
        assertEquals(UploadState.Queued, updating.state)
        assertEquals(0, updating.attempts)

        backend.prepareAnswer = ApiResult.Failure(ApiFailure.Http(401, null))
        assertEquals(UploadOutcome.SignedOut, engine.upload(item()).second)
    }

    @Test
    fun `a lost connection waits and counts a try`() = runTest {
        backend.prepareAnswer = ApiResult.Failure(ApiFailure.Network(java.io.IOException("offline")))
        val (item, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.RetryLater, outcome)
        assertEquals(1, item.attempts)
        assertEquals(clock.now + 15_000, item.nextAttemptAt)
    }

    @Test
    fun `the fifth failed try fails the clip`() = runTest {
        backend.prepareAnswer = ApiResult.Failure(ApiFailure.Http(500, "boom"))
        val (item, outcome) = engine.upload(item().copy(attempts = 4))
        assertEquals(UploadOutcome.Failed, outcome)
        assertEquals(UploadState.Failed, item.state)
    }

    @Test
    fun `a refused part URL is asked for again`() = runTest {
        transport.answers[2] = ArrayDeque(listOf(PartResult.UrlRefused, PartResult.Sent("etag-2")))
        val (_, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.Done, outcome)
        assertEquals(listOf(listOf(1, 2, 3), listOf(2, 3)), backend.presigned)
    }

    @Test
    fun `a failing part is retried with waits before the clip waits`() = runTest {
        transport.answers[1] = ArrayDeque(List(5) { PartResult.Failed })
        val (item, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.RetryLater, outcome)
        assertEquals(listOf(1_000L, 2_000L, 4_000L, 8_000L), clock.sleeps)
        assertEquals(UploadState.Uploading, item.state)
        assertEquals(1, item.attempts)
    }

    @Test
    fun `an upload storage lost is prepared again from scratch`() = runTest {
        transport.answers[1] = ArrayDeque(listOf(PartResult.UploadGone))
        val (item, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.RetryLater, outcome)
        assertNull(item.clipId)
        assertEquals(UploadState.Queued, item.state)
        assertEquals(listOf(clipId.toString()), backend.deleted)
        assertEquals(clock.now, item.nextAttemptAt)
    }

    @Test
    fun `an interrupted upload resumes from the parts storage holds`() = runTest {
        backend.listed = listOf(
            UploadedPart(1, "etag-1", 10),
            UploadedPart(2, "short", 4),
            UploadedPart(9, "stray", 10),
        )
        val resumed = item().copy(
            state = UploadState.Uploading,
            clipId = clipId.toString(),
            uploadId = "up-1",
            partSize = 10,
            partCount = 3,
            md5 = "x",
        )
        val (item, outcome) = engine.upload(resumed)
        assertEquals(UploadOutcome.Done, outcome)
        assertEquals(listOf(10L..19L, 20L..24L), transport.ranges)
        assertEquals(mapOf(1 to "etag-1", 2 to "etag-2", 3 to "etag-3"), item.parts)
        assertNull(backend.preparedMd5)
    }

    @Test
    fun `a busy completion check waits a minute without spending a try`() = runTest {
        backend.completeAnswer = ApiResult.Failure(ApiFailure.Http(503, null))
        val (item, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.RetryLater, outcome)
        assertEquals(0, item.attempts)
        assertEquals(clock.now + 60_000, item.nextAttemptAt)
    }

    @Test
    fun `a staged file that is gone fails the clip`() = runTest {
        file.delete()
        val (item, outcome) = engine.upload(item())
        assertEquals(UploadOutcome.Failed, outcome)
        assertEquals(UploadEngine.PROBLEM_FILE_MISSING, item.problem)
    }

    @Test
    fun `backoff doubles from 15 seconds to 5 minutes`() {
        assertEquals(15_000L, Backoff.clipRetryDelayMs(1))
        assertEquals(30_000L, Backoff.clipRetryDelayMs(2))
        assertEquals(240_000L, Backoff.clipRetryDelayMs(5))
        assertEquals(300_000L, Backoff.clipRetryDelayMs(6))
        assertEquals(300_000L, Backoff.clipRetryDelayMs(40))
    }

    private inner class FakeBackend : UploadBackend {
        var protocol = UploadProblems.MULTIPART_PROTOCOL
        var prepareAnswer: ApiResult<CreateClipResponse>? = null
        var completeAnswer: ApiResult<CompletedUpload>? = null
        var listed: List<UploadedPart> = emptyList()
        var preparedMd5: String? = null
        val presigned = mutableListOf<List<Int>>()
        var completedWith: Map<Int, String>? = null
        val deleted = mutableListOf<String>()

        override suspend fun prepare(item: UploadItem): ApiResult<CreateClipResponse> {
            preparedMd5 = item.md5
            return prepareAnswer ?: ApiResult.Success(
                CreateClipResponse(
                    clipId = clipId,
                    videoId = UUID.randomUUID(),
                    upload = UploadTarget(
                        protocol = protocol,
                        endpoint = "/api/clips/videos/$clipId/upload",
                        headers = emptyMap(),
                        metadata = emptyMap(),
                        expiresAt = OffsetDateTime.now(),
                        multipart = MultipartUploadInfo("up-1", partSize = 10, partCount = 3),
                    ),
                ),
            )
        }

        override suspend fun listParts(clipId: String, uploadId: String) = ApiResult.Success(listed)

        override suspend fun presign(clipId: String, uploadId: String, partNumbers: List<Int>): ApiResult<PresignedUploadParts> {
            presigned += partNumbers
            return ApiResult.Success(
                PresignedUploadParts(
                    parts = partNumbers.map { PresignedUploadPart(it, "https://storage.example/part/$it") },
                    expiresAt = OffsetDateTime.now().plusHours(1),
                ),
            )
        }

        override suspend fun complete(clipId: String, uploadId: String, parts: Map<Int, String>): ApiResult<CompletedUpload> {
            completedWith = parts
            return completeAnswer ?: ApiResult.Success(CompletedUpload(this@UploadEngineTest.clipId, ClipVideoStatus.uploaded))
        }

        override suspend fun deleteClip(clipId: String): ApiResult<Unit> {
            deleted += clipId
            return ApiResult.Success(Unit)
        }
    }

    private class FakeTransport : PartTransport {
        val ranges = mutableListOf<LongRange>()
        val answers = mutableMapOf<Int, ArrayDeque<PartResult>>()

        override suspend fun put(url: String, file: File, range: LongRange, onBytes: (Long) -> Unit): PartResult {
            val number = url.substringAfterLast('/').toInt()
            val answer = answers[number]?.removeFirstOrNull() ?: PartResult.Sent("etag-$number")
            if (answer is PartResult.Sent) {
                ranges += range
                onBytes(range.last - range.first + 1)
            }
            return answer
        }
    }

    private class FakeClock : UploadClock {
        val now = System.currentTimeMillis()
        val sleeps = mutableListOf<Long>()
        override fun now(): Long = now
        override suspend fun sleep(millis: Long) {
            sleeps += millis
        }
    }
}
