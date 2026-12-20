package app.reelshelf.android

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import app.reelshelf.android.ui.main.ReelshelfRoot

class MainActivity : ComponentActivity() {
    private val container: AppContainer get() = (application as ReelshelfApplication).container

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)
        if (savedInstanceState == null) handle(intent)
        setContent { ReelshelfRoot(container) }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    /** The sign-in callback, or a share link to play. */
    private fun handle(intent: Intent?) {
        Fixtures.onLaunch(intent, container)
        if (intent?.action != Intent.ACTION_VIEW) return
        val uri = intent.data ?: return
        if (container.signIn.handle(uri)) return
        val segments = uri.pathSegments
        if (segments.size >= 2 && segments[0] == "share") container.sharedLink.value = segments[1]
    }
}
