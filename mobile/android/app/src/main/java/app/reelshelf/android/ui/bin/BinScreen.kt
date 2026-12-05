package app.reelshelf.android.ui.bin

import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import app.reelshelf.android.R
import app.reelshelf.android.ui.book.ClipThumbnail
import app.reelshelf.android.ui.common.LoadFailedState
import app.reelshelf.android.ui.common.LoadingState
import app.reelshelf.android.ui.common.LocalMessenger
import app.reelshelf.android.ui.common.MessageState
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.api.models.Clip
import java.time.Duration
import java.time.OffsetDateTime
import java.util.UUID

/** What the confirmation dialog is about to permanently delete: some clips, or the whole bin. */
private sealed interface PendingDelete {
    data class Clips(val ids: Set<UUID>) : PendingDelete
    data object Everything : PendingDelete
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BinScreen() {
    val container = appContainer()
    val resources = LocalResources.current
    val messenger = LocalMessenger.current
    val viewModel = viewModel { BinViewModel(container) }
    val state by viewModel.state.collectAsStateWithLifecycle()
    var confirm by remember { mutableStateOf<PendingDelete?>(null) }
    var menuOpen by remember { mutableStateOf(false) }

    LaunchedEffect(viewModel) {
        viewModel.events.collect { event ->
            messenger.show(
                when (event) {
                    is BinEvent.Restored -> if (event.count == 1) {
                        resources.getString(R.string.restored)
                    } else {
                        resources.getString(
                            R.string.restored_many,
                            resources.getQuantityString(R.plurals.clip_count, event.count, event.count.toString()),
                        )
                    }
                    BinEvent.RestoreFailed -> resources.getString(R.string.bin_restore_failed)
                    BinEvent.DeleteFailed -> resources.getString(R.string.bin_delete_failed)
                    is BinEvent.Held -> resources.getString(
                        R.string.bin_held,
                        resources.getQuantityString(R.plurals.clip_count, event.count, event.count.toString()),
                    )
                },
            )
        }
    }

    Scaffold(
        topBar = {
            val selecting = state.selected.isNotEmpty()
            TopAppBar(
                title = {
                    Text(if (selecting) stringResource(R.string.bin_selected, state.selected.size.toString()) else stringResource(R.string.bin_title))
                },
                navigationIcon = {
                    if (selecting) {
                        IconButton(onClick = viewModel::clearSelection) {
                            Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.bin_clear_selection))
                        }
                    }
                },
                actions = {
                    if (selecting) {
                        TextButton(onClick = { viewModel.restore(state.selected) }, enabled = !state.working) {
                            Text(stringResource(R.string.bin_restore))
                        }
                        TextButton(onClick = { confirm = PendingDelete.Clips(state.selected) }, enabled = !state.working) {
                            Text(stringResource(R.string.bin_delete_now), color = MaterialTheme.colorScheme.error)
                        }
                    } else if (!state.clips.isNullOrEmpty()) {
                        IconButton(onClick = { menuOpen = true }) {
                            Icon(Icons.Filled.MoreVert, contentDescription = null)
                        }
                        DropdownMenu(expanded = menuOpen, onDismissRequest = { menuOpen = false }) {
                            DropdownMenuItem(
                                text = { Text(stringResource(R.string.bin_empty_bin), color = MaterialTheme.colorScheme.error) },
                                onClick = {
                                    menuOpen = false
                                    confirm = PendingDelete.Everything
                                },
                            )
                        }
                    }
                },
            )
        },
    ) { padding ->
        val clips = state.clips
        when {
            clips == null && state.failed -> LoadFailedState(stringResource(R.string.bin_load_failed), onRetry = { viewModel.load() }, modifier = Modifier.padding(padding))
            clips == null -> LoadingState(Modifier.padding(padding))
            else -> PullToRefreshBox(
                isRefreshing = state.refreshing,
                onRefresh = { viewModel.load(refreshing = true) },
                modifier = Modifier.fillMaxSize().padding(padding),
            ) {
                if (clips.isEmpty()) {
                    MessageState(title = stringResource(R.string.bin_empty))
                } else {
                    LazyColumn(contentPadding = PaddingValues(bottom = 24.dp), modifier = Modifier.fillMaxSize()) {
                        item {
                            Text(
                                stringResource(
                                    R.string.bin_intro,
                                    pluralStringResource(R.plurals.days, state.retentionDays, state.retentionDays),
                                ),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
                            )
                        }
                        items(clips, key = { it.clipId }) { clip ->
                            BinRow(
                                clip = clip,
                                retentionDays = state.retentionDays,
                                selected = clip.clipId in state.selected,
                                selecting = state.selected.isNotEmpty(),
                                onToggle = { viewModel.toggle(clip.clipId) },
                                onRestore = { viewModel.restore(setOf(clip.clipId)) },
                            )
                        }
                    }
                }
            }
        }
    }

    confirm?.let { pending ->
        val count = when (pending) {
            is PendingDelete.Clips -> pending.ids.size
            PendingDelete.Everything -> state.clips?.size ?: 0
        }
        AlertDialog(
            onDismissRequest = { confirm = null },
            title = {
                Text(
                    when (pending) {
                        PendingDelete.Everything -> stringResource(R.string.bin_confirm_empty_title)
                        is PendingDelete.Clips -> stringResource(
                            R.string.bin_confirm_delete_title,
                            pluralStringResource(R.plurals.clip_count, count, count.toString()),
                        )
                    },
                )
            },
            text = { Text(stringResource(if (count == 1) R.string.bin_confirm_body_one else R.string.bin_confirm_body_many)) },
            confirmButton = {
                TextButton(onClick = {
                    viewModel.delete((pending as? PendingDelete.Clips)?.ids)
                    confirm = null
                }) {
                    Text(stringResource(R.string.bin_confirm), color = MaterialTheme.colorScheme.error)
                }
            },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text(stringResource(R.string.action_cancel)) } },
        )
    }
}

@Composable
private fun BinRow(
    clip: Clip,
    retentionDays: Int,
    selected: Boolean,
    selecting: Boolean,
    onToggle: () -> Unit,
    onRestore: () -> Unit,
) {
    Row(
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        modifier = Modifier
            .fillMaxWidth()
            .combinedClickable(onClick = { if (selecting) onToggle() }, onLongClick = onToggle)
            .padding(horizontal = 16.dp, vertical = 8.dp),
    ) {
        val label = stringResource(R.string.bin_select, clip.video.title)
        Checkbox(checked = selected, onCheckedChange = { onToggle() }, modifier = Modifier.semanticsLabel(label))
        ClipThumbnail(clip, Modifier.width(112.dp))
        Column(Modifier.weight(1f)) {
            Text(clip.video.title, style = MaterialTheme.typography.bodyMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text(
                deletesIn(clip.binnedAt, retentionDays),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        IconButton(onClick = onRestore) {
            Icon(painterResource(R.drawable.ic_restore), contentDescription = stringResource(R.string.bin_restore))
        }
    }
}

@Composable
private fun deletesIn(binnedAt: OffsetDateTime?, retentionDays: Int): String {
    val left = binnedAt?.let { retentionDays - Duration.between(it, OffsetDateTime.now()).toDays().toInt() } ?: retentionDays
    return if (left <= 1) stringResource(R.string.bin_deletes_soon) else pluralStringResource(R.plurals.bin_deletes_in, left, left)
}

private fun Modifier.semanticsLabel(label: String): Modifier =
    this.then(Modifier.semantics { contentDescription = label })
