package app.reelshelf.android.ui.book

import android.text.format.DateUtils
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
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
import app.reelshelf.android.ui.theme.Reelshelf
import app.reelshelf.api.models.Clip
import app.reelshelf.api.models.LegendCount
import app.reelshelf.core.library.ClipPhase
import app.reelshelf.core.library.formatDuration
import app.reelshelf.core.library.phase
import coil3.compose.AsyncImage
import java.time.LocalDate
import java.time.ZoneId
import java.util.UUID

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BookScreen(bookId: String?, onBack: () -> Unit, onOpenClip: (String) -> Unit) {
    val container = appContainer()
    val messenger = LocalMessenger.current
    val viewModel = viewModel(key = bookId ?: "all-clips") { BookViewModel(container, bookId) }
    val state by viewModel.state.collectAsStateWithLifecycle()
    val processingMessage = stringResource(R.string.clip_still_processing)
    val failedMessage = stringResource(R.string.clip_failed_detail)
    val title = if (bookId == null) stringResource(R.string.all_clips_title) else state.book?.name.orEmpty()

    Scaffold(
        topBar = {
            TopAppBar(
                title = {
                    Text(
                        title,
                        style = MaterialTheme.typography.headlineSmall,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                },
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
                        LegendChips(
                            legends = state.legends,
                            totalCount = state.totalClips,
                            selected = state.legend,
                            onPick = viewModel::pickLegend,
                        )
                    }
                    ClipList(
                        clips = state.clips.orEmpty(),
                        bookNames = if (bookId == null) state.bookNames else emptyMap(),
                        emptyMessage = stringResource(if (bookId == null) R.string.shelf_no_recent_clips else R.string.book_empty),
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
private fun LegendChips(
    legends: List<LegendCount>,
    totalCount: Long?,
    selected: String?,
    onPick: (String?) -> Unit,
) {
    LazyRow(
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 4.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        item {
            val allLabel = if (totalCount != null) {
                stringResource(R.string.book_all_legends_count, totalCount.toString())
            } else {
                stringResource(R.string.book_any_legend)
            }
            FilterChip(selected = selected == null, onClick = { onPick(null) }, label = { Text(allLabel) })
        }
        items(legends, key = { it.legend }) { item ->
            FilterChip(
                selected = selected == item.legend,
                onClick = { onPick(item.legend) },
                label = { Text(stringResource(R.string.book_legend_count, item.legend, item.count.toString())) },
            )
        }
    }
}

@Composable
private fun ClipList(
    clips: List<Clip>,
    bookNames: Map<UUID, String>,
    emptyMessage: String,
    onEndReached: () -> Unit,
    onOpen: (Clip) -> Unit,
) {
    if (clips.isEmpty()) {
        MessageState(title = emptyMessage)
        return
    }
    val zone = remember { ZoneId.systemDefault() }
    val today = remember { LocalDate.now(zone) }
    val items = remember(clips) { BookItems.build(clips, zone) }
    val listState = rememberLazyListState()
    val nearEnd by remember {
        derivedStateOf {
            val last = listState.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0
            last >= listState.layoutInfo.totalItemsCount - 6
        }
    }
    LaunchedEffect(listState) {
        snapshotFlow { nearEnd }.collect { if (it) onEndReached() }
    }

    LazyColumn(
        state = listState,
        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 8.dp, bottom = FabClearance),
        verticalArrangement = Arrangement.spacedBy(10.dp),
        modifier = Modifier.fillMaxSize(),
    ) {
        items(items, key = { it.key }) { item ->
            when (item) {
                is BookItem.Night -> Text(
                    "${BookItems.nightLabel(item.day, today)} · ${pluralStringResource(R.plurals.clip_count, item.clipCount, item.clipCount.toString())}",
                    style = MaterialTheme.typography.titleSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(top = 8.dp, bottom = 2.dp),
                )
                is BookItem.ClipCard -> ClipListCard(
                    clip = item.clip,
                    gameName = bookNames[item.clip.gameCategoryId],
                    onClick = { onOpen(item.clip) },
                )
            }
        }
    }
}

/** Rounded clip card used in Shelf Recent clips and Book clip lists. */
@Composable
fun ClipListCard(
    clip: Clip,
    gameName: String? = null,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = Reelshelf.colors
    val phase = clip.video.status.phase()
    Surface(
        color = colors.surface,
        shape = RoundedCornerShape(10.dp),
        border = BorderStroke(1.dp, colors.line),
        modifier = modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).clickable(onClick = onClick),
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            modifier = Modifier.padding(8.dp),
        ) {
            Box(
                Modifier
                    .size(width = 104.dp, height = 60.dp)
                    .clip(RoundedCornerShape(6.dp))
                    .background(colors.bgSoft),
            ) {
                clip.video.thumbnailUrl?.let {
                    AsyncImage(model = it, contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
                }
                if (phase == ClipPhase.Processing) {
                    val progress = clip.video.encodeProgress
                    if (progress > 0) {
                        Text(
                            "$progress%",
                            style = MaterialTheme.typography.labelMedium,
                            fontWeight = FontWeight.Bold,
                            color = colors.accent,
                            modifier = Modifier.align(Alignment.Center),
                        )
                    }
                } else {
                    Surface(
                        color = Color.Black.copy(alpha = 0.72f),
                        contentColor = Color.White,
                        shape = RoundedCornerShape(4.dp),
                        modifier = Modifier.align(Alignment.BottomEnd).padding(4.dp),
                    ) {
                        Text(
                            formatDuration(clip.video.durationSeconds.toDouble()),
                            style = MaterialTheme.typography.labelSmall,
                            modifier = Modifier.padding(horizontal = 5.dp, vertical = 1.dp),
                        )
                    }
                }
            }

            Column(verticalArrangement = Arrangement.spacedBy(4.dp), modifier = Modifier.weight(1f)) {
                Text(
                    clip.video.title,
                    style = MaterialTheme.typography.bodyMedium,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
                when (phase) {
                    ClipPhase.Ready -> {
                        val relative = DateUtils.getRelativeTimeSpanString(
                            clip.createdAt.toInstant().toEpochMilli(),
                            System.currentTimeMillis(),
                            DateUtils.MINUTE_IN_MILLIS,
                            DateUtils.FORMAT_ABBREV_RELATIVE,
                        ).toString()
                        val parts = buildList {
                            if (!gameName.isNullOrBlank()) add(gameName)
                            clip.legend?.takeIf { it.isNotBlank() }?.let { add(it) }
                            add(relative)
                        }
                        Text(
                            parts.joinToString(" · "),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                    ClipPhase.Processing -> {
                        val progress = clip.video.encodeProgress
                        Text(
                            if (progress > 0) {
                                stringResource(R.string.clip_processing_percent, progress)
                            } else {
                                stringResource(R.string.clip_processing)
                            },
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        if (progress > 0) {
                            LinearProgressIndicator(
                                progress = { (progress / 100f).coerceIn(0f, 1f) },
                                color = colors.accent,
                                trackColor = colors.trackBg,
                                modifier = Modifier.fillMaxWidth().height(4.dp).clip(RoundedCornerShape(50)),
                            )
                        }
                    }
                    ClipPhase.Failed -> Text(
                        stringResource(R.string.clip_failed),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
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
