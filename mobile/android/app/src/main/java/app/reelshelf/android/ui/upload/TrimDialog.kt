package app.reelshelf.android.ui.upload

import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.RangeSlider
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.ui.PlayerView
import app.reelshelf.android.R
import app.reelshelf.core.library.formatDuration
import app.reelshelf.core.plan.TrimBudget
import app.reelshelf.core.plan.TrimSelection
import kotlinx.coroutines.delay

/** Picks the part of a clip to keep, never longer than [maxSeconds], with a preview that plays the selection. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TrimDialog(clip: UploadClip, maxSeconds: Int?, onDismiss: () -> Unit, onDone: (TrimSelection) -> Unit) {
    val duration = clip.staged.durationSeconds ?: return
    val context = LocalContext.current
    var selection by remember(clip.id) {
        mutableStateOf(clip.trim ?: TrimBudget.initialSelection(duration, maxSeconds))
    }
    var playing by remember { mutableStateOf(false) }
    val player = remember(clip.id) {
        ExoPlayer.Builder(context).build().apply {
            setMediaItem(MediaItem.fromUri(Uri.fromFile(clip.staged.file)))
            repeatMode = Player.REPEAT_MODE_OFF
            prepare()
            seekTo((selection.start * 1000).toLong())
        }
    }
    DisposableEffect(player) { onDispose { player.release() } }

    // Keeps the preview inside the selection.
    LaunchedEffect(playing, selection) {
        if (!playing) {
            player.pause()
            return@LaunchedEffect
        }
        if (player.currentPosition < selection.start * 1000 || player.currentPosition >= selection.end * 1000) {
            player.seekTo((selection.start * 1000).toLong())
        }
        player.play()
        while (playing) {
            if (player.currentPosition >= selection.end * 1000) {
                player.pause()
                playing = false
            }
            delay(50)
        }
    }

    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
            Column(
                Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                Text(stringResource(R.string.trim_title), style = MaterialTheme.typography.titleLarge)
                AndroidView(
                    factory = { PlayerView(it).apply { useController = false; this.player = player } },
                    modifier = Modifier.fillMaxWidth().aspectRatio(16f / 9f).background(Color.Black),
                )
                RangeSlider(
                    value = selection.start.toFloat()..selection.end.toFloat(),
                    onValueChange = { range ->
                        val movedStart = range.start.toDouble() != selection.start
                        selection = TrimBudget.clamp(
                            TrimSelection(range.start.toDouble(), range.endInclusive.toDouble()),
                            durationSeconds = duration,
                            maxSeconds = maxSeconds,
                            movedStart = movedStart,
                        )
                        player.seekTo(((if (movedStart) selection.start else selection.end) * 1000).toLong())
                    },
                    valueRange = 0f..duration.toFloat(),
                )
                Row(horizontalArrangement = Arrangement.SpaceBetween, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.trim_start, formatDuration(selection.start)), style = MaterialTheme.typography.bodyMedium)
                    Text(stringResource(R.string.trim_end, formatDuration(selection.end)), style = MaterialTheme.typography.bodyMedium)
                }
                Text(
                    stringResource(
                        R.string.trim_length,
                        formatDuration(selection.length),
                        formatDuration(maxSeconds?.toDouble()?.coerceAtMost(duration) ?: duration),
                    ),
                    style = MaterialTheme.typography.titleMedium,
                )
                OutlinedButton(onClick = { playing = !playing }) {
                    Text(stringResource(if (playing) R.string.trim_pause else R.string.trim_play))
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp, alignment = androidx.compose.ui.Alignment.End), modifier = Modifier.fillMaxWidth()) {
                    TextButton(onClick = onDismiss) { Text(stringResource(R.string.action_cancel)) }
                    Button(onClick = { onDone(selection) }) { Text(stringResource(R.string.action_done)) }
                }
            }
        }
    }
}
