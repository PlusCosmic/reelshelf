package app.reelshelf.android

import android.app.Application
import app.reelshelf.android.data.AppPreferences
import app.reelshelf.android.data.SessionManager
import app.reelshelf.android.data.SignInFlow
import app.reelshelf.android.data.Staging
import app.reelshelf.android.data.TokenStore
import app.reelshelf.android.upload.UploadNotifications
import app.reelshelf.android.upload.UploadWorker
import app.reelshelf.core.api.ApiSessionInterceptor
import app.reelshelf.core.api.ReelshelfApi
import app.reelshelf.core.api.SessionEvents
import app.reelshelf.core.api.clientHeaderValue
import app.reelshelf.core.upload.UploadQueue
import app.reelshelf.core.upload.UploadQueueStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import java.io.File
import java.util.concurrent.TimeUnit

/** The app's long-lived services, made once in [ReelshelfApplication]. */
class AppContainer(val application: Application) {
    val origin: String = BuildConfig.SITE_ORIGIN
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    val prefs = AppPreferences(application)
    val tokens = TokenStore(application)

    private val events = object : SessionEvents {
        override fun onUpgradeRequired() = session.onUpgradeRequired()
        override fun onSignedOut() = session.onSignedOut()
    }

    /** For the API (with the session's token and `X-Reelshelf-Client`) and images. */
    val httpClient: OkHttpClient = OkHttpClient.Builder()
        .also { Fixtures.install(it, application, origin) }
        .addInterceptor(
            ApiSessionInterceptor(origin.toHttpUrl(), clientHeaderValue(BuildConfig.VERSION_NAME), tokens::token, events),
        )
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(30, TimeUnit.SECONDS)
        .build()

    /** For storage's presigned part URLs: no token, and room for a slow upload. */
    val storageClient: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(20, TimeUnit.SECONDS)
        .writeTimeout(2, TimeUnit.MINUTES)
        .readTimeout(2, TimeUnit.MINUTES)
        .build()

    val api = ReelshelfApi(origin, httpClient)

    val uploads = UploadQueueStore(File(application.filesDir, "uploads/queue.json"))

    /** Held while a worker runs the queue, so two runs never upload the same clip. */
    val uploadLock = Mutex()
    val staging = Staging(application, File(application.filesDir, "uploads/staged"))

    val session: SessionManager = SessionManager(
        api = { api },
        tokens = tokens,
        prefs = prefs,
        scope = scope,
        onSignedOut = { forgetUploads() },
    )

    val signIn = SignInFlow(application, origin, api, session, prefs, scope)

    /** A share link the app was opened with (`/share/{token}`), shown over everything until closed. */
    val sharedLink = MutableStateFlow<String?>(null)

    fun start() {
        UploadNotifications.createChannels(application)
        scope.launch {
            session.refresh()
            // Uploads left from before the app last closed carry on.
            if (tokens.token() != null && UploadQueue.hasWork(uploads.items.value)) UploadWorker.start(application)
        }
    }

    /** Drops the signed-out account's queue and staged files. */
    private suspend fun forgetUploads() {
        UploadWorker.cancel(application)
        uploads.remove(uploads.items.value.map { it.id }.toSet())
        staging.clear()
    }
}
