package app.reelshelf.core.upload

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class UploadQueueTest {
    @get:Rule
    val folder = TemporaryFolder()

    private fun item(id: String, state: UploadState = UploadState.Queued, createdAt: Long = 0, nextAttemptAt: Long? = null) =
        UploadItem(
            id = id,
            batchId = "batch",
            path = "/staged/$id.mp4",
            fileName = "$id.mp4",
            title = id,
            sizeBytes = 100,
            durationSeconds = 30.0,
            recordedAt = 0,
            gameCategoryId = "game",
            gameName = "Game",
            state = state,
            createdAt = createdAt,
            nextAttemptAt = nextAttemptAt,
        )

    @Test
    fun `an upload under way goes before older queued clips`() {
        val items = listOf(item("a", createdAt = 1), item("b", UploadState.Uploading, createdAt = 5), item("c", createdAt = 0))
        assertEquals("b", UploadQueue.nextReady(items, now = 10)?.id)
    }

    @Test
    fun `the oldest ready clip goes next and waiting ones wait`() {
        val items = listOf(item("a", createdAt = 1, nextAttemptAt = 50), item("b", createdAt = 2), item("c", UploadState.Done))
        assertEquals("b", UploadQueue.nextReady(items, now = 10)?.id)
        assertEquals("a", UploadQueue.nextReady(items, now = 60)?.id)
        assertEquals(50L, UploadQueue.nextWakeAt(items))
        assertNull(UploadQueue.nextReady(listOf(item("c", UploadState.Failed)), now = 10))
    }

    @Test
    fun `a batch is finished when every clip in it is`() {
        val items = listOf(item("a", UploadState.Done), item("b", UploadState.Duplicate))
        assertTrue(UploadQueue.isBatchFinished(items, "batch"))
        assertFalse(UploadQueue.isBatchFinished(items + item("c"), "batch"))
        assertFalse(UploadQueue.isBatchFinished(items, "other"))
        assertFalse(UploadQueue.hasWork(items))
    }

    @Test
    fun `the store keeps the queue across restarts`() = runTest {
        val file = folder.root.resolve("queue/uploads.json")
        val store = UploadQueueStore(file)
        store.add(listOf(item("a"), item("b")))
        store.update("a") { it.copy(state = UploadState.Uploading, parts = mapOf(1 to "etag")) }
        store.put(item("b", UploadState.Done))

        val reopened = UploadQueueStore(file)
        assertEquals(listOf("a", "b"), reopened.items.value.map { it.id })
        assertEquals(mapOf(1 to "etag"), reopened.items.value.first().parts)

        val removed = reopened.removeFinished()
        assertEquals(listOf("b"), removed.map { it.id })
        assertEquals(listOf("a"), UploadQueueStore(file).items.value.map { it.id })
        assertFalse(folder.root.resolve("queue/uploads.json.tmp").exists())
    }

    @Test
    fun `an unreadable queue starts empty`() {
        val file = folder.newFile("uploads.json").apply { writeText("{not json") }
        assertEquals(emptyList<UploadItem>(), UploadQueueStore(file).items.value)
    }

    @Test
    fun `progress and the batch summary count the parts and outcomes`() {
        val uploading = item("a", UploadState.Uploading).copy(partSize = 40, partCount = 3, parts = mapOf(1 to "x", 3 to "y"))
        assertEquals(60L, uploading.sentBytes)
        assertEquals(0.6f, uploading.progress, 0.0001f)
        assertEquals(listOf(2), PartPlan.pending(uploading))

        val summary = BatchSummary.of(
            listOf(item("a", UploadState.Done), item("b", UploadState.Done), item("c", UploadState.Duplicate), item("d", UploadState.TooLong), item("e", UploadState.LibraryFull)),
        )
        assertEquals(BatchSummary(2, 1, 1, 1, 0, 0), summary)
        assertEquals(5, summary.total)
    }
}
