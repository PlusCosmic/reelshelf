package app.reelshelf.android.ui.upload

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import app.reelshelf.android.R
import app.reelshelf.android.ui.common.BookCover
import app.reelshelf.android.ui.common.LoadFailedState
import app.reelshelf.android.ui.common.LoadingState
import app.reelshelf.android.ui.common.MessageState
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.core.library.formatDuration
import app.reelshelf.core.plan.TrimDecision
import app.reelshelf.core.plan.TrimReason
import coil3.compose.AsyncImage

/** Adding clips: which book, trims where the plan needs them, then Upload. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun UploadScreen(request: UploadRequest, onDismiss: () -> Unit, onQueued: () -> Unit) {
    val container = appContainer()
    val context = LocalContext.current
    val viewModel = viewModel(key = request.uris.joinToString()) { UploadViewModel(container, request) }
    val state by viewModel.state.collectAsStateWithLifecycle()
    var trimming by rememberSaveable { mutableStateOf<String?>(null) }
    var autoOpened by rememberSaveable { mutableStateOf(false) }

    // The first clip too long for the plan opens the trimmer by itself.
    LaunchedEffect(state.phase, state.clips) {
        if (!autoOpened && state.phase == UploadPhase.Ready) {
            state.clips.firstOrNull { it.decision is TrimDecision.MustTrim }?.let {
                autoOpened = true
                trimming = it.id
            }
        }
    }

    val notifications = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        viewModel.submit(onQueued)
    }
    val submit = {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            notifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        } else {
            viewModel.submit(onQueued)
        }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(stringResource(R.string.upload_title)) },
                navigationIcon = {
                    IconButton(onClick = onDismiss) {
                        Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.action_close))
                    }
                },
            )
        },
        bottomBar = {
            if (state.phase == UploadPhase.Ready || state.phase is UploadPhase.Trimming) {
                Surface(tonalElevation = 2.dp) {
                    Column(Modifier.fillMaxWidth().navigationBarsPadding().padding(16.dp)) {
                        val phase = state.phase
                        if (phase is UploadPhase.Trimming) {
                            Text(stringResource(R.string.upload_trimming), style = MaterialTheme.typography.bodyMedium)
                            LinearProgressIndicator(progress = { phase.progress }, modifier = Modifier.fillMaxWidth().padding(top = 8.dp))
                        } else {
                            val count = state.uploadable.size
                            Button(onClick = submit, enabled = state.canSubmit, modifier = Modifier.fillMaxWidth().height(48.dp)) {
                                Text(
                                    if (count > 0) {
                                        pluralStringResource(R.plurals.upload_submit_count, count, count.toString())
                                    } else {
                                        stringResource(R.string.upload_submit)
                                    },
                                )
                            }
                        }
                    }
                }
            }
        },
    ) { padding ->
        Box(Modifier.fillMaxSize().padding(padding)) {
            when (val phase = state.phase) {
                UploadPhase.Staging -> Column(Modifier.fillMaxSize()) {
                    LoadingState(Modifier.weight(1f))
                    Text(
                        stringResource(R.string.upload_preparing),
                        style = MaterialTheme.typography.bodyMedium,
                        modifier = Modifier.align(Alignment.CenterHorizontally).padding(24.dp),
                    )
                }
                UploadPhase.StagingFailed -> MessageState(title = stringResource(R.string.upload_prepare_failed))
                UploadPhase.PlanFailed -> LoadFailedState(stringResource(R.string.upload_plan_failed), onRetry = viewModel::start)
                UploadPhase.LibraryFull -> MessageState(
                    title = stringResource(R.string.upload_library_full_title),
                    body = stringResource(R.string.upload_library_full_body),
                )
                is UploadPhase.TrimFailed -> MessageState(
                    title = stringResource(R.string.upload_trim_failed, phase.clipName),
                    action = stringResource(R.string.action_try_again),
                    onAction = viewModel::retryAfterTrimFailure,
                )
                UploadPhase.Queued -> LoadingState()
                UploadPhase.Ready, is UploadPhase.Trimming -> UploadForm(state, viewModel, onTrim = { trimming = it })
            }
        }
    }

    trimming?.let { id ->
        state.clips.firstOrNull { it.id == id }?.let { clip ->
            TrimDialog(
                clip = clip,
                maxSeconds = (clip.decision as? TrimDecision.MustTrim)?.maxSeconds ?: clip.limitSeconds ?: state.plan?.maxClipSeconds,
                onDismiss = { trimming = null },
                onDone = { selection ->
                    viewModel.setTrim(id, selection)
                    trimming = null
                },
            )
        }
    }
}

@Composable
private fun UploadForm(state: UploadState, viewModel: UploadViewModel, onTrim: (String) -> Unit) {
    val busy = state.phase is UploadPhase.Trimming
    LazyColumn(contentPadding = PaddingValues(vertical = 8.dp), modifier = Modifier.fillMaxSize()) {
        item {
            Text(
                stringResource(R.string.upload_book),
                style = MaterialTheme.typography.titleSmall,
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
            )
            BookPicker(state, onSelect = viewModel::selectBook, onSearch = { viewModel.openSearch(true) })
            if (state.bookId == null && !state.search.open) {
                Text(
                    stringResource(R.string.upload_pick_book),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                )
            }
        }
        if (state.search.open) {
            item { GameSearchField(state.search, onQuery = viewModel::search, onClose = { viewModel.openSearch(false) }) }
            items(state.search.results, key = { "game-${it.igdbId}" }) { game ->
                ListItem(
                    headlineContent = { Text(game.name) },
                    leadingContent = {
                        AsyncImage(model = game.coverUrl, contentDescription = null, modifier = Modifier.size(width = 36.dp, height = 48.dp))
                    },
                    modifier = Modifier.clickable(enabled = !state.search.adding) { viewModel.addGame(game) },
                )
            }
        }
        item {
            Text(
                pluralStringResource(R.plurals.clip_count, state.clips.size, state.clips.size.toString()),
                style = MaterialTheme.typography.titleSmall,
                modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 20.dp, bottom = 4.dp),
            )
        }
        items(state.clips, key = { it.id }) { clip ->
            ClipRow(clip, enabled = !busy, onTrim = { onTrim(clip.id) }, onRemove = { viewModel.remove(clip.id) })
        }
    }
}

@Composable
private fun BookPicker(state: UploadState, onSelect: (String) -> Unit, onSearch: () -> Unit) {
    LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        item {
            FilterChip(
                selected = state.search.open,
                onClick = onSearch,
                label = { Text(stringResource(R.string.upload_add_game)) },
                leadingIcon = { Icon(Icons.Filled.Search, contentDescription = null, modifier = Modifier.size(18.dp)) },
            )
        }
        items(state.books, key = { it.id }) { book ->
            FilterChip(
                selected = state.bookId == book.id.toString(),
                onClick = { onSelect(book.id.toString()) },
                label = { Text(book.name, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                leadingIcon = { BookCover(book, Modifier.size(width = 15.dp, height = 20.dp)) },
            )
        }
    }
}

@Composable
private fun GameSearchField(search: GameSearch, onQuery: (String) -> Unit, onClose: () -> Unit) {
    Column(Modifier.padding(horizontal = 16.dp, vertical = 8.dp)) {
        OutlinedTextField(
            value = search.query,
            onValueChange = onQuery,
            label = { Text(stringResource(R.string.upload_search_games)) },
            singleLine = true,
            trailingIcon = {
                IconButton(onClick = onClose) { Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.action_close)) }
            },
            modifier = Modifier.fillMaxWidth(),
        )
        when {
            search.searching || search.adding -> LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = 8.dp))
            search.failed -> Text(stringResource(R.string.upload_search_failed), color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(top = 8.dp))
            search.addFailed -> Text(stringResource(R.string.upload_add_game_failed), color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(top = 8.dp))
            search.query.isNotBlank() && search.results.isEmpty() -> Text(
                stringResource(R.string.upload_no_games),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(top = 8.dp),
            )
        }
    }
}

@Composable
private fun ClipRow(clip: UploadClip, enabled: Boolean, onTrim: () -> Unit, onRemove: () -> Unit) {
    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier.fillMaxWidth().padding(start = 16.dp, end = 4.dp, top = 6.dp, bottom = 6.dp),
    ) {
        Column(Modifier.weight(1f)) {
            Text(clip.staged.displayName, style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
            val seconds = clip.seconds
            val detail = when (val decision = clip.decision) {
                is TrimDecision.MustTrim -> stringResource(
                    if (decision.reason == TrimReason.ClipTooLong) R.string.upload_must_trim_too_long else R.string.upload_must_trim_budget,
                    formatDuration(decision.maxSeconds.toDouble()),
                )
                TrimDecision.LibraryFull -> stringResource(R.string.upload_clip_library_full)
                TrimDecision.Fits -> when {
                    clip.isTrimmed && seconds != null -> stringResource(R.string.upload_trimmed, formatDuration(seconds))
                    seconds != null -> formatDuration(seconds)
                    else -> null
                }
            }
            detail?.let {
                Text(
                    it,
                    style = MaterialTheme.typography.bodySmall,
                    color = if (clip.decision == TrimDecision.Fits) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.error,
                )
            }
        }
        if (clip.staged.durationSeconds != null && clip.decision != TrimDecision.LibraryFull) {
            OutlinedButton(onClick = onTrim, enabled = enabled) {
                Icon(painterResource(R.drawable.ic_trim), contentDescription = null, modifier = Modifier.size(16.dp))
                Text(stringResource(R.string.upload_trim), modifier = Modifier.padding(start = 6.dp))
            }
        }
        IconButton(onClick = onRemove, enabled = enabled) {
            Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.upload_remove_clip, clip.staged.displayName))
        }
        Box(Modifier.width(4.dp))
    }
}
