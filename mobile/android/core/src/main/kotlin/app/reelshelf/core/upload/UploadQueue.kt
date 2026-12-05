package app.reelshelf.core.upload

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.File
import java.io.IOException

/** Which queued clip goes next, and when the queue next has something to do. */
object UploadQueue {
    /** An upload under way first (it resumes), then the oldest queued clip whose wait is over. */
    fun nextReady(items: List<UploadItem>, now: Long): UploadItem? =
        items.asSequence()
            .filter { !it.state.isFinished && (it.nextAttemptAt ?: 0) <= now }
            .sortedWith(compareBy<UploadItem> { it.state != UploadState.Uploading }.thenBy { it.createdAt })
            .firstOrNull()

    /** The earliest moment a waiting clip may be tried again, or null when none is waiting. */
    fun nextWakeAt(items: List<UploadItem>): Long? =
        items.filter { !it.state.isFinished }.mapNotNull { it.nextAttemptAt }.minOrNull()

    fun hasWork(items: List<UploadItem>): Boolean = items.any { !it.state.isFinished }

    /** Every clip of [batchId] has finished, one way or another. */
    fun isBatchFinished(items: List<UploadItem>, batchId: String): Boolean =
        items.filter { it.batchId == batchId }.let { batch -> batch.isNotEmpty() && batch.all { it.state.isFinished } }
}

@Serializable
private data class QueueFile(val version: Int = 1, val items: List<UploadItem> = emptyList())

/**
 * The upload queue on disk: one JSON file, rewritten atomically (temporary file, then rename) on every change, so a
 * killed process never leaves half a queue. Changes are serialised; [items] always holds what is on disk.
 */
class UploadQueueStore(private val file: File) {
    private val mutex = Mutex()
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
    private val state = MutableStateFlow(read())

    val items: StateFlow<List<UploadItem>> = state.asStateFlow()

    suspend fun add(newItems: List<UploadItem>) = change { it + newItems }

    suspend fun put(item: UploadItem) = change { items -> items.map { if (it.id == item.id) item else it } }

    suspend fun update(id: String, transform: (UploadItem) -> UploadItem) =
        change { items -> items.map { if (it.id == id) transform(it) else it } }

    suspend fun remove(ids: Set<String>) = change { items -> items.filterNot { it.id in ids } }

    /** Forgets finished clips, returning them so their staged files can be deleted. */
    suspend fun removeFinished(): List<UploadItem> {
        var removed: List<UploadItem> = emptyList()
        change { items ->
            removed = items.filter { it.state.isFinished }
            items.filterNot { it.state.isFinished }
        }
        return removed
    }

    private suspend fun change(transform: (List<UploadItem>) -> List<UploadItem>) {
        mutex.withLock {
            val next = transform(state.value)
            withContext(Dispatchers.IO) { write(next) }
            state.value = next
        }
    }

    private fun read(): List<UploadItem> {
        if (!file.exists()) return emptyList()
        return try {
            json.decodeFromString(QueueFile.serializer(), file.readText()).items
        } catch (error: IOException) {
            emptyList()
        } catch (error: IllegalArgumentException) {
            // An unreadable queue (a format from a future version, or damage) starts empty rather than crashing.
            emptyList()
        }
    }

    private fun write(items: List<UploadItem>) {
        file.parentFile?.mkdirs()
        val temporary = File(file.parentFile, "${file.name}.tmp")
        temporary.writeText(json.encodeToString(QueueFile.serializer(), QueueFile(items = items)))
        if (!temporary.renameTo(file)) {
            file.delete()
            if (!temporary.renameTo(file)) throw IOException("Couldn't replace ${file.name}")
        }
    }
}
