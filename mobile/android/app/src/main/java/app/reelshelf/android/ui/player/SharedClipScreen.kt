package app.reelshelf.android.ui.player

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.activity.compose.BackHandler
import app.reelshelf.android.R
import app.reelshelf.android.playback.ClipPlayer
import app.reelshelf.android.ui.common.LoadFailedState
import app.reelshelf.android.ui.common.LoadingState
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.api.models.SharedClipResponse
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.library.split
import kotlinx.coroutines.launch

/** A share link (`/share/{token}`) the app was opened with, played here rather than in a browser. */
@Composable
fun SharedClipScreen(token: String, onClose: () -> Unit) {
    val container = appContainer()
    var clip by remember(token) { mutableStateOf<SharedClipResponse?>(null) }
    var failed by remember(token) { mutableStateOf(false) }
    var attempt by remember(token) { mutableIntStateOf(0) }

    LaunchedEffect(token, attempt) {
        failed = false
        when (val result = apiCall { container.api.sharedClips.getSharedClip(token) }) {
            is ApiResult.Success -> clip = result.value
            is ApiResult.Failure -> failed = true
        }
    }
    BackHandler(onBack = onClose)

    Box(Modifier.fillMaxSize().background(Color.Black)) {
        val loaded = clip
        when {
            failed -> LoadFailedState(stringResource(R.string.player_load_failed), onRetry = { attempt++ })
            loaded == null -> LoadingState()
            else -> {
                val player = remember(loaded) {
                    ClipPlayer(container.application, loaded.sources.split()) { request ->
                        container.scope.launch { apiCall { container.api.playback.reportPlaybackFallback(request) } }
                    }
                }
                DisposableEffect(player) { onDispose { player.release() } }
                PlayerSurface(player, Modifier.fillMaxSize().navigationBarsPadding())
            }
        }
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier.fillMaxWidth().background(Color.Black.copy(alpha = 0.45f)).statusBarsPadding().padding(horizontal = 4.dp),
        ) {
            IconButton(onClick = onClose, colors = IconButtonDefaults.iconButtonColors(contentColor = Color.White)) {
                Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.action_close))
            }
            Text(
                clip?.title.orEmpty(),
                color = Color.White,
                style = MaterialTheme.typography.titleMedium,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
        }
    }
}
