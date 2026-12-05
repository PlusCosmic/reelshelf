package app.reelshelf.android.share

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.core.content.IntentCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.reelshelf.android.MainActivity
import app.reelshelf.android.R
import app.reelshelf.android.ReelshelfApplication
import app.reelshelf.android.data.SessionState
import app.reelshelf.android.ui.common.MessageState
import app.reelshelf.android.ui.theme.ReelshelfTheme
import app.reelshelf.android.ui.upload.UploadRequest
import app.reelshelf.android.ui.upload.UploadScreen

/**
 * Videos shared to Reelshelf from Photos or another app. The upload sheet copies them into private storage as soon
 * as it opens, while this activity still holds the sender's temporary read grant.
 */
class ShareActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)
        val container = (application as ReelshelfApplication).container
        val uris = sharedVideos(intent)
        if (uris.isEmpty()) {
            finish()
            return
        }
        val request = UploadRequest(uris, preferredBookId = null)

        setContent {
            val appearance by container.prefs.appearance.collectAsStateWithLifecycle()
            val session by container.session.state.collectAsStateWithLifecycle()
            ReelshelfTheme(appearance) {
                Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                    if (session == SessionState.SignedOut) {
                        MessageState(
                            title = stringResource(R.string.upload_signed_out),
                            action = stringResource(R.string.upload_open_app),
                            onAction = {
                                startActivity(Intent(this, MainActivity::class.java))
                                finish()
                            },
                        )
                    } else {
                        UploadScreen(
                            request = request,
                            onDismiss = ::finish,
                            onQueued = {
                                Toast.makeText(this, R.string.upload_queued, Toast.LENGTH_SHORT).show()
                                finish()
                            },
                        )
                    }
                }
            }
        }
    }

    private fun sharedVideos(intent: Intent): List<Uri> = when (intent.action) {
        Intent.ACTION_SEND -> listOfNotNull(IntentCompat.getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri::class.java))
        Intent.ACTION_SEND_MULTIPLE ->
            IntentCompat.getParcelableArrayListExtra(intent, Intent.EXTRA_STREAM, Uri::class.java).orEmpty()
        else -> emptyList()
    }.ifEmpty {
        val clips = intent.clipData ?: return@ifEmpty emptyList()
        (0 until clips.itemCount).mapNotNull { clips.getItemAt(it).uri }
    }
}
