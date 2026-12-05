package app.reelshelf.android.ui.book

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import app.reelshelf.android.R
import app.reelshelf.android.ui.common.FabClearance
import app.reelshelf.android.ui.common.LoadFailedState
import app.reelshelf.android.ui.common.LoadingState
import app.reelshelf.android.ui.common.LocalMessenger
import app.reelshelf.android.ui.common.MessageState
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.api.models.Clip
import app.reelshelf.core.library.ClipPhase
import app.reelshelf.core.library.formatDuration
import app.reelshelf.core.library.phase
import coil3.compose.AsyncImage
import java.time.LocalDate
import java.time.ZoneId

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BookScreen(bookId: String, onBack: () -> Unit, onOpenClip: (String) -> Unit) {
    val container = appContainer()
    val messenger = LocalMessenger.current
    val viewModel = viewModel(key = bookId) { BookViewModel(container, bookId) }
    val state by viewModel.state.collectAsStateWithLifecycle()
    val processingMessage = stringResource(R.string.clip_still_processing)
    val failedMessage = stringResource(R.string.clip_failed_detail)

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(state.book?.name.orEmpty(), maxLines = 1, overflow = TextOverflow.Ellipsis) },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = stringResource(R.string.action_back))
                    }
                },
            )
        },
    ) { padding ->
        when {
            state.clips == null && state.failed -> LoadFailedState(
                stringResource(R.string.book_load_failed),
                onRetry = { viewModel.load() },
                modifier = Modifier.padding(padding),
            )
            state.clips == null -> LoadingState(Modifier.padding(padding))
            else -> PullToRefreshBox(
                isRefreshing = state.refreshing,
                onRefresh = { viewModel.load(refreshing = true) },
                modifier = Modifier.fillMaxSize().padding(padding),
            ) {
                Column(Modifier.fillMaxSize()) {
                    if (state.legends.isNotEmpty()) {
                        LegendChips(state.legends.map { it.legend }, state.legend, onPick = viewModel::pickLegend)
                    }
                    ClipGrid(
                        clips = state.clips.orEmpty(),
                        onEndReached = viewModel::loadMore,
                        onOpen = { clip ->
                            when (clip.video.status.phase()) {
                                ClipPhase.Ready -> onOpenClip(clip.clipId.toString())
                                ClipPhase.Processing -> messenger.show(processingMessage)
                                ClipPhase.Failed -> messenger.show(failedMessage)
                            }
                        },
                    )
                }
            }
        }
    }
}

@Composable
private fun LegendChips(legends: List<String>, selected: String?, onPick: (String?) -> Unit) {
    LazyRow(
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 4.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        item {
            FilterChip(selected = selected == null, onClick = { onPick(null) }, label = { Text(stringResource(R.string.book_any_legend)) })
        }
        items(legends) { legend ->
            FilterChip(selected = selected == legend, onClick = { onPick(legend) }, label = { Text(legend) })
        }
    }
}

@Composable
private fun ClipGrid(clips: List<Clip>, onEndReached: () -> Unit, onOpen: (Clip) -> Unit) {
    if (clips.isEmpty()) {
        MessageState(title = stringResource(R.string.book_empty))
        return
    }
    val zone = remember { ZoneId.systemDefault() }
    val today = remember { LocalDate.now(zone) }
    val items = remember(clips) { BookItems.build(clips, zone) }
    val grid = rememberLazyGridState()
    val nearEnd by remember {
        derivedStateOf {
            val last = grid.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0
            last >= grid.layoutInfo.totalItemsCount - 6
        }
    }
    LaunchedEffect(grid) {
        snapshotFlow { nearEnd }.collect { if (it) onEndReached() }
    }

    LazyVerticalGrid(
        state = grid,
        columns = GridCells.Adaptive(160.dp),
        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 8.dp, bottom = FabClearance),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
        modifier = Modifier.fillMaxSize(),
    ) {
        items(items, key = { it.key }, span = { item -> if (item is BookItem.Night) GridItemSpan(maxLineSpan) else GridItemSpan(1) }) { item ->
            when (item) {
                is BookItem.Night -> Text(
                    "${BookItems.nightLabel(item.day, today)} · ${pluralStringResource(R.plurals.clip_count, item.clipCount, item.clipCount.toString())}",
                    style = MaterialTheme.typography.titleSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(top = 12.dp),
                )
                is BookItem.ClipCard -> ClipCard(item.clip, onClick = { onOpen(item.clip) })
            }
        }
    }
}

@Composable
fun ClipThumbnail(clip: Clip, modifier: Modifier = Modifier) {
    Box(
        modifier
            .aspectRatio(16f / 9f)
            .clip(RoundedCornerShape(6.dp))
            .background(MaterialTheme.colorScheme.surfaceVariant),
    ) {
        clip.video.thumbnailUrl?.let {
            AsyncImage(model = it, contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
        }
        val phase = clip.video.status.phase()
        if (phase != ClipPhase.Ready) {
            StatusPill(
                text = when (phase) {
                    ClipPhase.Failed -> stringResource(R.string.clip_failed)
                    else -> if (clip.video.encodeProgress > 0) {
                        stringResource(R.string.clip_processing_percent, clip.video.encodeProgress)
                    } else {
                        stringResource(R.string.clip_processing)
                    }
                },
                danger = phase == ClipPhase.Failed,
                modifier = Modifier.align(Alignment.TopStart).padding(6.dp),
            )
        }
        Surface(
            color = Color.Black.copy(alpha = 0.7f),
            contentColor = Color.White,
            shape = RoundedCornerShape(4.dp),
            modifier = Modifier.align(Alignment.BottomEnd).padding(6.dp),
        ) {
            Text(
                formatDuration(clip.video.durationSeconds.toDouble()),
                style = MaterialTheme.typography.labelSmall,
                modifier = Modifier.padding(horizontal = 5.dp, vertical = 1.dp),
            )
        }
    }
}

@Composable
private fun StatusPill(text: String, danger: Boolean, modifier: Modifier) {
    Surface(
        color = if (danger) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.primary,
        contentColor = if (danger) MaterialTheme.colorScheme.onError else MaterialTheme.colorScheme.onPrimary,
        shape = RoundedCornerShape(50),
        modifier = modifier,
    ) {
        Text(text, style = MaterialTheme.typography.labelSmall, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(horizontal = 8.dp, vertical = 2.dp))
    }
}

@Composable
private fun ClipCard(clip: Clip, onClick: () -> Unit) {
    Column(Modifier.clickable(onClick = onClick)) {
        ClipThumbnail(clip, Modifier.fillMaxWidth())
        Text(
            clip.video.title,
            style = MaterialTheme.typography.bodyMedium,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 6.dp),
        )
    }
}
