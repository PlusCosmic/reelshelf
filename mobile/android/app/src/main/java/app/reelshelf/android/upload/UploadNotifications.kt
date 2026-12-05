package app.reelshelf.android.upload

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.work.ForegroundInfo
import app.reelshelf.android.MainActivity
import app.reelshelf.android.R
import app.reelshelf.core.upload.BatchSummary

/** The upload queue's progress notification and each finished batch's summary. */
object UploadNotifications {
    const val CHANNEL_PROGRESS = "uploads"
    const val CHANNEL_RESULTS = "upload_results"
    private const val PROGRESS_ID = 1001
    private const val RESULT_ID_BASE = 2000

    fun createChannels(context: Context) {
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.createNotificationChannels(
            listOf(
                NotificationChannel(
                    CHANNEL_PROGRESS,
                    context.getString(R.string.notification_channel_uploads),
                    NotificationManager.IMPORTANCE_LOW,
                ).apply { description = context.getString(R.string.notification_channel_uploads_description) },
                NotificationChannel(
                    CHANNEL_RESULTS,
                    context.getString(R.string.notification_channel_results),
                    NotificationManager.IMPORTANCE_DEFAULT,
                ).apply { description = context.getString(R.string.notification_channel_results_description) },
            ),
        )
    }

    fun progress(context: Context, title: String, detail: String?, fraction: Float?): ForegroundInfo {
        val notification = NotificationCompat.Builder(context, CHANNEL_PROGRESS)
            .setSmallIcon(R.drawable.ic_stat_upload)
            .setColor(ContextCompat.getColor(context, R.color.notification_accent))
            .setContentTitle(title)
            .setContentText(detail)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setSilent(true)
            .setContentIntent(openApp(context))
            .setProgress(100, ((fraction ?: 0f) * 100).toInt(), fraction == null)
            .build()
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            ForegroundInfo(PROGRESS_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
        } else {
            ForegroundInfo(PROGRESS_ID, notification)
        }
    }

    fun summary(context: Context, batchId: String, summary: BatchSummary) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            return
        }
        val text = summaryText(context, summary)
        val notification = NotificationCompat.Builder(context, CHANNEL_RESULTS)
            .setSmallIcon(R.drawable.ic_stat_upload)
            .setColor(ContextCompat.getColor(context, R.color.notification_accent))
            .setContentTitle(text.title)
            .setContentText(text.lines.firstOrNull())
            .setStyle(NotificationCompat.BigTextStyle().bigText(text.lines.joinToString("\n")))
            .setAutoCancel(true)
            .setContentIntent(openApp(context))
            .build()
        NotificationManagerCompat.from(context).notify(RESULT_ID_BASE + (batchId.hashCode() and 0x3FF), notification)
    }

    data class SummaryText(val title: String, val lines: List<String>)

    fun summaryText(context: Context, summary: BatchSummary): SummaryText {
        val resources = context.resources
        fun plural(id: Int, count: Int) = resources.getQuantityString(id, count, count.toString())
        val title = if (summary.uploaded > 0) {
            plural(R.plurals.notification_uploaded, summary.uploaded)
        } else {
            context.getString(R.string.notification_nothing_uploaded)
        }
        val lines = buildList {
            if (summary.duplicates > 0) add(plural(R.plurals.notification_duplicates, summary.duplicates))
            if (summary.tooLong > 0) add(plural(R.plurals.notification_too_long, summary.tooLong))
            if (summary.libraryFull > 0) add(plural(R.plurals.notification_library_full, summary.libraryFull))
            if (summary.failed > 0) add(plural(R.plurals.notification_failed, summary.failed))
            if (summary.updateRequired > 0) add(plural(R.plurals.notification_update_required, summary.updateRequired))
        }
        return SummaryText(title, lines)
    }

    private fun openApp(context: Context): PendingIntent = PendingIntent.getActivity(
        context,
        0,
        Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )
}
