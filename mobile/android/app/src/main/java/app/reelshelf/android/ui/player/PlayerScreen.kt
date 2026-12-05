package app.reelshelf.android.ui.player

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.Share
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.media3.common.util.UnstableApi
import androidx.media3.ui.PlayerView
import app.reelshelf.android.R
import app.reelshelf.android.playback.ClipPlayer
import app.reelshelf.android.ui.common.LoadFailedState
import app.reelshelf.android.ui.common.LoadingState
import app.reelshelf.android.ui.common.LocalMessenger
import app.reelshelf.android.ui.common.appContainer
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PlayerScreen(clipId: String, onBack: () -> Unit) {
    val container = appContainer()
    val context = LocalContext.current
    val messenger = LocalMessenger.current
    val viewModel = viewModel(key = clipId) { PlayerViewModel(container, clipId) }
    val state by viewModel.state.collectAsStateWithLifecycle()
    var renaming by rememberSaveable { mutableStateOf(false) }
    var sharing by rememberSaveable { mutableStateOf(false) }

    val strings = PlayerStrings(
        renameFailed = stringResource(R.string.rename_failed),
        shareFailed = stringResource(R.string.share_link_failed),
        saved = stringResource(R.string.saved_to_photos),
        saveFailed = stringResource(R.string.save_to_photos_failed),
        binned = stringResource(R.string.binned_one),
        binFailed = stringResource(R.string.bin_failed),
        undo = stringResource(R.string.action_undo),
        restored = stringResource(R.string.restored),
        undoFailed = stringResource(R.string.undo_failed),
        shareTitle = stringResource(R.string.share_sheet_title),
    )

    LaunchedEffect(viewModel) {
        viewModel.events.collect { event ->
            when (event) {
                PlayerEvent.RenameFailed -> messenger.show(strings.renameFailed)
                PlayerEvent.ShareFailed -> messenger.show(strings.shareFailed)
                PlayerEvent.Saved -> messenger.show(strings.saved)
                PlayerEvent.SaveFailed -> messenger.show(strings.saveFailed)
                PlayerEvent.BinFailed -> messenger.show(strings.binFailed)
                is PlayerEvent.ShareLink -> {
                    val send = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, event.url)
                    context.startActivity(Intent.createChooser(send, strings.shareTitle))
                }
                PlayerEvent.Binned -> {
                    onBack()
                    messenger.show(strings.binned, strings.undo) {
                        container.scope.launch {
                            messenger.show(if (viewModel.restore()) strings.restored else strings.undoFailed)
                        }
                    }
                }
            }
        }
    }

    LifecycleEventEffect(Lifecycle.Event.ON_STOP) { viewModel.player?.player?.pause() }

    // Android 9 needs storage access to save into the shared Movies folder.
    val storagePermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) viewModel.saveToPhotos() else messenger.show(strings.saveFailed)
    }
    val saveToPhotos = {
        sharing = false
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED
        ) {
            storagePermission.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE)
        } else {
            viewModel.saveToPhotos()
        }
    }

    Box(Modifier.fillMaxSize().background(Color.Black)) {
        val clip = state.clip
        val player = viewModel.player
        when {
            state.failed -> LoadFailedState(stringResource(R.string.player_load_failed), onRetry = viewModel::load)
            clip == null || player == null -> LoadingState()
            else -> PlayerSurface(player, Modifier.fillMaxSize().navigationBarsPadding())
        }

        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .background(Color.Black.copy(alpha = 0.45f))
                .statusBarsPadding()
                .padding(horizontal = 4.dp),
        ) {
            val iconColors = IconButtonDefaults.iconButtonColors(contentColor = Color.White)
            IconButton(onClick = onBack, colors = iconColors) {
                Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = stringResource(R.string.action_back))
            }
            Text(
                clip?.video?.title.orEmpty(),
                color = Color.White,
                style = MaterialTheme.typography.titleMedium,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            if (clip != null) {
                IconButton(onClick = viewModel::toggleMute, colors = iconColors) {
                    Icon(
                        painterResource(if (state.muted) R.drawable.ic_volume_off else R.drawable.ic_volume_on),
                        contentDescription = stringResource(if (state.muted) R.string.player_unmute else R.string.player_mute),
                    )
                }
                IconButton(onClick = { renaming = true }, colors = iconColors) {
                    Icon(Icons.Filled.Edit, contentDescription = stringResource(R.string.player_rename))
                }
                IconButton(onClick = { sharing = true }, colors = iconColors) {
                    Icon(Icons.Filled.Share, contentDescription = stringResource(R.string.player_share))
                }
                IconButton(onClick = viewModel::moveToBin, colors = iconColors) {
                    Icon(Icons.Filled.Delete, contentDescription = stringResource(R.string.player_move_to_bin))
                }
            }
        }

        state.saving?.let { progress ->
            Surface(
                color = MaterialTheme.colorScheme.surface,
                shape = MaterialTheme.shapes.medium,
                modifier = Modifier.align(Alignment.BottomCenter).navigationBarsPadding().padding(16.dp).fillMaxWidth(),
            ) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(
                        if (progress.isNaN()) {
                            stringResource(R.string.saving_to_photos)
                        } else {
                            stringResource(R.string.saving_to_photos_percent, (progress * 100).toInt())
                        },
                        style = MaterialTheme.typography.bodyMedium,
                    )
                    if (progress.isNaN()) {
                        LinearProgressIndicator(Modifier.fillMaxWidth())
                    } else {
                        LinearProgressIndicator(progress = { progress }, modifier = Modifier.fillMaxWidth())
                    }
                }
            }
        }
    }

    if (renaming) {
        state.clip?.let { clip ->
            RenameDialog(
                initial = clip.video.title,
                onDismiss = { renaming = false },
                onSave = {
                    renaming = false
                    viewModel.rename(it)
                },
            )
        }
    }

    if (sharing) {
        ModalBottomSheet(onDismissRequest = { sharing = false }) {
            Column(Modifier.padding(bottom = 24.dp)) {
                Text(
                    strings.shareTitle,
                    style = MaterialTheme.typography.titleMedium,
                    modifier = Modifier.padding(horizontal = 24.dp, vertical = 8.dp),
                )
                ListItem(
                    headlineContent = { Text(stringResource(if (state.makingLink) R.string.share_making_link else R.string.share_link)) },
                    supportingContent = { Text(stringResource(R.string.share_link_note)) },
                    leadingContent = { Icon(painterResource(R.drawable.ic_link), contentDescription = null) },
                    modifier = Modifier.clickableRow {
                        sharing = false
                        viewModel.shareLink()
                    },
                )
                ListItem(
                    headlineContent = { Text(stringResource(R.string.save_to_photos)) },
                    leadingContent = { Icon(painterResource(R.drawable.ic_download), contentDescription = null) },
                    modifier = Modifier.clickableRow(saveToPhotos),
                )
            }
        }
    }
}

private data class PlayerStrings(
    val renameFailed: String,
    val shareFailed: String,
    val saved: String,
    val saveFailed: String,
    val binned: String,
    val binFailed: String,
    val undo: String,
    val restored: String,
    val undoFailed: String,
    val shareTitle: String,
)

private fun Modifier.clickableRow(onClick: () -> Unit): Modifier = this.then(Modifier.clickable(onClick = onClick))

@androidx.annotation.OptIn(UnstableApi::class)
@Composable
fun PlayerSurface(player: ClipPlayer, modifier: Modifier = Modifier) {
    AndroidView(
        factory = { context ->
            PlayerView(context).apply {
                useController = true
                setShowBuffering(PlayerView.SHOW_BUFFERING_WHEN_PLAYING)
                this.player = player.player
            }
        },
        update = { it.player = player.player },
        onRelease = { it.player = null },
        modifier = modifier,
    )
}

@Composable
private fun RenameDialog(initial: String, onDismiss: () -> Unit, onSave: (String) -> Unit) {
    var title by remember { mutableStateOf(initial) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.rename_title)) },
        text = {
            OutlinedTextField(
                value = title,
                onValueChange = { title = it },
                label = { Text(stringResource(R.string.rename_label)) },
                singleLine = true,
            )
        },
        confirmButton = {
            TextButton(onClick = { onSave(title) }, enabled = title.isNotBlank()) { Text(stringResource(R.string.action_save)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.action_cancel)) } },
    )
}
