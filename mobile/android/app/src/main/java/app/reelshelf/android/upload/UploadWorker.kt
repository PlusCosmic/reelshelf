package app.reelshelf.android.upload

import android.content.Context
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingWorkPolicy
import androidx.work.ForegroundInfo
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.OutOfQuotaPolicy
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import app.reelshelf.android.R
import app.reelshelf.android.ReelshelfApplication
import app.reelshelf.core.upload.ApiUploadBackend
import app.reelshelf.core.upload.BatchSummary
import app.reelshelf.core.upload.OkHttpPartTransport
import app.reelshelf.core.upload.UploadEngine
import app.reelshelf.core.upload.UploadItem
import app.reelshelf.core.upload.UploadOutcome
import app.reelshelf.core.upload.UploadQueue
import app.reelshelf.core.upload.md5Hex
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.withLock
import java.io.File
import java.util.concurrent.TimeUnit

/**
 * Works through the upload queue as a data-sync foreground service, one clip at a time, until nothing is ready.
 * Progress is saved part by part, so when the system stops it (no network, or Android 15's data-sync time limit)
 * the next run carries on from the last part storage holds.
 */
class UploadWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    private val container = (context.applicationContext as ReelshelfApplication).container

    /** The clip going up and its bytes sent, which the notification shows a few times a second. */
    @Volatile
    private var latest: Pair<UploadItem, Long>? = null

    override suspend fun getForegroundInfo(): ForegroundInfo =
        UploadNotifications.progress(applicationContext, applicationContext.getString(R.string.notification_preparing), null, null)

    override suspend fun doWork(): Result {
        if (container.tokens.token() == null) return Result.success()
        promote(applicationContext.getString(R.string.notification_preparing), null, null)

        val store = container.uploads
        val engine = UploadEngine(
            backend = ApiUploadBackend(container.api),
            transport = OkHttpPartTransport(container.storageClient),
            md5 = ::md5Hex,
            save = { store.put(it) },
            onProgress = { item, sent -> latest = item to sent },
        )

        coroutineScope {
            val notifier = launch {
                var shown: Pair<UploadItem, Long>? = null
                while (isActive) {
                    latest?.takeIf { it != shown }?.let { current ->
                        shown = current
                        showProgress(current.first, current.second)
                    }
                    delay(PROGRESS_INTERVAL_MS)
                }
            }
            // A retry run and a fresh run can overlap; only one works the queue at a time.
            container.uploadLock.withLock { work(engine) }
            notifier.cancel()
        }

        UploadQueue.nextWakeAt(store.items.value)?.let { wakeAt ->
            scheduleRetry(applicationContext, delayMs = (wakeAt - System.currentTimeMillis()).coerceAtLeast(0))
        }
        return Result.success()
    }

    private suspend fun work(engine: UploadEngine) {
        val store = container.uploads
        while (!isStopped) {
            val items = store.items.value
            val next = UploadQueue.nextReady(items, System.currentTimeMillis()) ?: break
            latest = next to next.sentBytes
            val (finished, outcome) = engine.upload(next)
            if (finished.state.isFinished) container.staging.delete(File(finished.path))
            notifyIfBatchDone(finished.batchId)
            when (outcome) {
                UploadOutcome.SignedOut -> return
                UploadOutcome.UpdateRequired -> if (!finished.state.isFinished) {
                    container.session.onUpgradeRequired()
                    return
                }
                else -> Unit
            }
        }
    }

    private fun notifyIfBatchDone(batchId: String) {
        val items = container.uploads.items.value
        if (UploadQueue.isBatchFinished(items, batchId)) {
            UploadNotifications.summary(applicationContext, batchId, BatchSummary.of(items.filter { it.batchId == batchId }))
        }
    }

    private suspend fun showProgress(item: UploadItem, sentBytes: Long) {
        val batch = container.uploads.items.value.filter { it.batchId == item.batchId }
        val position = batch.indexOfFirst { it.id == item.id } + 1
        val title = applicationContext.getString(R.string.notification_uploading, position.coerceAtLeast(1), batch.size.coerceAtLeast(1))
        val fraction = if (item.sizeBytes > 0) (sentBytes.toFloat() / item.sizeBytes).coerceIn(0f, 1f) else null
        promote(title, item.title, fraction)
    }

    /** Runs as a foreground service when the system allows it; otherwise as ordinary work, which still resumes. */
    private suspend fun promote(title: String, detail: String?, fraction: Float?) {
        try {
            setForeground(UploadNotifications.progress(applicationContext, title, detail, fraction))
        } catch (error: IllegalStateException) {
            // Starting a foreground service isn't allowed right now (e.g. the data-sync limit was reached).
        }
    }

    companion object {
        private const val WORK_NAME = "reelshelf-uploads"
        private const val RETRY_WORK_NAME = "reelshelf-uploads-retry"
        private const val PROGRESS_INTERVAL_MS = 750L

        /** Starts the queue now; a run already going picks up new clips, and one appended after it covers a race. */
        fun start(context: Context) {
            val request = OneTimeWorkRequestBuilder<UploadWorker>()
                .setConstraints(connected)
                .setExpedited(OutOfQuotaPolicy.RUN_AS_NON_EXPEDITED_WORK_REQUEST)
                .build()
            WorkManager.getInstance(context).enqueueUniqueWork(WORK_NAME, ExistingWorkPolicy.APPEND_OR_REPLACE, request)
        }

        fun cancel(context: Context) {
            WorkManager.getInstance(context).run {
                cancelUniqueWork(WORK_NAME)
                cancelUniqueWork(RETRY_WORK_NAME)
            }
        }

        /** Wakes the queue when its next waiting clip may be tried again. */
        private fun scheduleRetry(context: Context, delayMs: Long) {
            val request = OneTimeWorkRequestBuilder<UploadWorker>()
                .setConstraints(connected)
                .setInitialDelay(delayMs, TimeUnit.MILLISECONDS)
                .build()
            WorkManager.getInstance(context).enqueueUniqueWork(RETRY_WORK_NAME, ExistingWorkPolicy.REPLACE, request)
        }

        private val connected = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()
    }
}
