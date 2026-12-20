package app.reelshelf.android

import android.app.Application
import android.content.Intent
import okhttp3.OkHttpClient

/** Sample data is for debug builds (`src/debug`); a release build has none. */
object Fixtures {
    fun install(builder: OkHttpClient.Builder, application: Application, origin: String) = Unit

    fun onLaunch(intent: Intent?, container: AppContainer) = Unit
}
