package app.reelshelf.android

import android.app.Application
import android.content.Context
import android.content.Intent
import androidx.core.content.edit
import app.reelshelf.core.fixtures.FixtureInterceptor
import kotlinx.coroutines.launch
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient

/**
 * Debug builds only: started with `--ez fixtures true`, the app signs in as the sample account and answers every
 * API call from the sample data in its assets (`mobile/fixtures`, or `mobile/fixtures.local` when that exists),
 * until it is started with `--ez fixtures false`.
 *
 * `adb shell am start -n app.reelshelf.android/.MainActivity --ez fixtures true`
 */
object Fixtures {
    private const val EXTRA = "fixtures"
    private const val PREFS = "reelshelf_fixtures"
    private const val KEY_ENABLED = "enabled"
    private const val TOKEN = "fixture"
    private const val MEDIA_BASE = "file:///android_asset/fixtures/media/"

    @Volatile
    private var enabled = false

    /** Puts the sample data in front of the network for [builder]'s API requests while fixtures are on. */
    fun install(builder: OkHttpClient.Builder, application: Application, origin: String) {
        enabled = application.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(KEY_ENABLED, false)
        builder.addInterceptor(
            FixtureInterceptor(origin.toHttpUrl(), MEDIA_BASE, { enabled }) {
                application.assets.open("fixtures/api.json").bufferedReader().use { it.readText() }
            },
        )
    }

    /** Turns fixtures on or off when the launch says so. */
    fun onLaunch(intent: Intent?, container: AppContainer) {
        if (intent?.hasExtra(EXTRA) != true) return
        val on = intent.getBooleanExtra(EXTRA, false)
        if (on == enabled) return
        enabled = on
        container.application.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit { putBoolean(KEY_ENABLED, on) }
        container.scope.launch {
            if (on) container.session.signedIn(TOKEN) else container.session.signOut(revoke = false)
        }
    }
}
