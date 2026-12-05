package app.reelshelf.android.ui.shelf

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowRight
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.ViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.compose.viewModel
import app.reelshelf.android.AppContainer
import app.reelshelf.android.R
import app.reelshelf.android.ui.book.ClipListCard
import app.reelshelf.android.ui.common.FabClearance
import app.reelshelf.android.ui.common.LoadFailedState
import app.reelshelf.android.ui.common.LoadingState
import app.reelshelf.android.ui.common.LocalMessenger
import app.reelshelf.android.ui.common.MessageState
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.api.models.AddGameFromIgdbRequest
import app.reelshelf.api.models.Clip
import app.reelshelf.api.models.ClipCategoryTotals
import app.reelshelf.api.models.ClipLibraryTotals
import app.reelshelf.api.models.GameCategoryResponse
import app.reelshelf.api.models.GameSearchResult
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.api.valueOrNull
import app.reelshelf.core.library.ClipPhase
import app.reelshelf.core.library.formatShelfDuration
import app.reelshelf.core.library.phase
import coil3.compose.AsyncImage
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.util.UUID

data class ShelfState(
    val books: List<GameCategoryResponse>? = null,
    val totals: ClipLibraryTotals? = null,
    val categoryTotals: Map<UUID, ClipCategoryTotals> = emptyMap(),
    val recentClips: List<Clip> = emptyList(),
    val failed: Boolean = false,
    val refreshing: Boolean = false,
    val searchQuery: String = "",
    val searchResults: List<GameSearchResult> = emptyList(),
    val searching: Boolean = false,
    val searchFailed: Boolean = false,
    val addingGame: Boolean = false,
    val addGameFailed: Boolean = false,
)

class ShelfViewModel(private val container: AppContainer) : ViewModel() {
    private val stateFlow = MutableStateFlow(ShelfState())
    val state: StateFlow<ShelfState> = stateFlow.asStateFlow()
    private var searchJob: Job? = null

    init {
        load()
    }

    fun load(refreshing: Boolean = false) {
        stateFlow.update { it.copy(refreshing = refreshing, failed = false) }
        viewModelScope.launch {
            val libraryDeferred = async { apiCall { container.api.clips.getClipLibrary() } }
            val recentDeferred = async { apiCall { container.api.clips.getClips(page = 1, pageSize = RECENT_LIMIT) } }
            val library = libraryDeferred.await()
            val recent = recentDeferred.await().valueOrNull()?.clips

            when (library) {
                is ApiResult.Success -> stateFlow.update { current ->
                    current.copy(
                        books = library.value.categories,
                        totals = library.value.totals,
                        categoryTotals = library.value.categoryTotals.associateBy { it.gameCategoryId },
                        recentClips = recent ?: current.recentClips,
                        failed = false,
                        refreshing = false,
                    )
                }
                is ApiResult.Failure -> stateFlow.update { current ->
                    current.copy(
                        failed = current.books == null,
                        refreshing = false,
                    )
                }
            }
        }
    }

    fun searchGames(query: String) {
        stateFlow.update { it.copy(searchQuery = query, searchFailed = false, addGameFailed = false) }
        searchJob?.cancel()
        val trimmed = query.trim()
        if (trimmed.length < 2) {
            stateFlow.update { it.copy(searchResults = emptyList(), searching = false) }
            return
        }
        searchJob = viewModelScope.launch {
            delay(250)
            stateFlow.update { it.copy(searching = true) }
            when (val result = apiCall { container.api.games.searchGames(trimmed) }) {
                is ApiResult.Success -> stateFlow.update { it.copy(searchResults = result.value, searching = false) }
                is ApiResult.Failure -> stateFlow.update { it.copy(searching = false, searchFailed = true) }
            }
        }
    }

    fun addGame(game: GameSearchResult, onAdded: () -> Unit) {
        stateFlow.update { it.copy(addingGame = true, addGameFailed = false) }
        viewModelScope.launch {
            when (apiCall { container.api.games.addGameCategoryFromIgdb(AddGameFromIgdbRequest(game.igdbId)) }) {
                is ApiResult.Success -> {
                    clearSearch()
                    load()
                    onAdded()
                }
                is ApiResult.Failure -> stateFlow.update { it.copy(addingGame = false, addGameFailed = true) }
            }
        }
    }

    fun clearSearch() {
        searchJob?.cancel()
        stateFlow.update {
            it.copy(
                searchQuery = "",
                searchResults = emptyList(),
                searching = false,
                searchFailed = false,
                addingGame = false,
                addGameFailed = false,
            )
        }
    }

    private companion object {
        const val RECENT_LIMIT = 10
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ShelfScreen(
    onOpenBook: (String) -> Unit,
    onOpenAllClips: () -> Unit,
    onOpenClip: (String) -> Unit,
) {
    val container = appContainer()
    val messenger = LocalMessenger.current
    val viewModel = viewModel { ShelfViewModel(container) }
    val state by viewModel.state.collectAsStateWithLifecycle()
    var addingGame by rememberSaveable { mutableStateOf(false) }
    val processingMessage = stringResource(R.string.clip_still_processing)
    val failedMessage = stringResource(R.string.clip_failed_detail)

    val books = state.books
    when {
        books == null && state.failed -> LoadFailedState(
            stringResource(R.string.shelf_load_failed),
            onRetry = { viewModel.load() },
            modifier = Modifier.statusBarsPadding(),
        )
        books == null -> LoadingState(Modifier.statusBarsPadding())
        else -> PullToRefreshBox(
            isRefreshing = state.refreshing,
            onRefresh = { viewModel.load(refreshing = true) },
            modifier = Modifier.fillMaxSize().statusBarsPadding(),
        ) {
            if (books.isEmpty()) {
                MessageState(
                    title = stringResource(R.string.shelf_empty_title),
                    body = stringResource(R.string.shelf_empty_body),
                    action = stringResource(R.string.upload_add_game),
                    onAction = { addingGame = true },
                )
            } else {
                ShelfContent(
                    books = books,
                    totals = state.totals,
                    categoryTotals = state.categoryTotals,
                    recentClips = state.recentClips,
                    onOpenBook = onOpenBook,
                    onOpenAllClips = onOpenAllClips,
                    onAddGame = { addingGame = true },
                    onOpenClip = { clip ->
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

    if (addingGame) {
        AddGameDialog(
            state = state,
            onQueryChange = viewModel::searchGames,
            onPick = { game -> viewModel.addGame(game) { addingGame = false } },
            onDismiss = {
                viewModel.clearSearch()
                addingGame = false
            },
        )
    }
}

@Composable
private fun ShelfContent(
    books: List<GameCategoryResponse>,
    totals: ClipLibraryTotals?,
    categoryTotals: Map<UUID, ClipCategoryTotals>,
    recentClips: List<Clip>,
    onOpenBook: (String) -> Unit,
    onOpenAllClips: () -> Unit,
    onAddGame: () -> Unit,
    onOpenClip: (Clip) -> Unit,
) {
    val bookNames = books.associateBy({ it.id }, { it.name })
    LazyColumn(
        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 12.dp, bottom = FabClearance),
        verticalArrangement = Arrangement.spacedBy(10.dp),
        modifier = Modifier.fillMaxSize(),
    ) {
        item(key = "header") {
            Column(verticalArrangement = Arrangement.spacedBy(2.dp), modifier = Modifier.padding(bottom = 4.dp)) {
                Text(
                    stringResource(R.string.shelf_title),
                    style = MaterialTheme.typography.headlineMedium,
                )
                totals?.let { summary ->
                    val gamesText = pluralStringResource(R.plurals.game_count, books.size, books.size.toString())
                    val clipsText = pluralStringResource(
                        R.plurals.clip_count,
                        summary.clipCount.toInt(),
                        summary.clipCount.toString(),
                    )
                    Text(
                        stringResource(
                            R.string.shelf_summary,
                            gamesText,
                            clipsText,
                            formatShelfDuration(summary.durationSeconds),
                        ),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        }

        item(key = "bookcase") {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Bookcase(
                    books = books,
                    totalsByBook = categoryTotals,
                    onOpenBook = onOpenBook,
                    onAddGame = onAddGame,
                )
                // IGDB's terms ask for this credit wherever its covers and game data appear.
                Text(
                    stringResource(R.string.shelf_igdb_credit),
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    textAlign = TextAlign.End,
                    modifier = Modifier.fillMaxWidth(),
                )
            }
        }

        item(key = "recent-header") {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.fillMaxWidth().padding(top = 6.dp),
            ) {
                Text(
                    stringResource(R.string.shelf_recent_clips).uppercase(),
                    style = MaterialTheme.typography.labelMedium,
                    fontWeight = FontWeight.Bold,
                    letterSpacing = 0.8.sp,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                Spacer(Modifier.weight(1f))
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.clickable(onClick = onOpenAllClips).padding(vertical = 4.dp),
                ) {
                    Text(
                        stringResource(R.string.shelf_all_clips).uppercase(),
                        style = MaterialTheme.typography.labelMedium,
                        fontWeight = FontWeight.Bold,
                        letterSpacing = 0.6.sp,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    Icon(
                        Icons.AutoMirrored.Filled.KeyboardArrowRight,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.size(16.dp),
                    )
                }
            }
        }

        if (recentClips.isEmpty()) {
            item(key = "no-recent") {
                Text(
                    stringResource(R.string.shelf_no_recent_clips),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(vertical = 8.dp),
                )
            }
        } else {
            items(recentClips, key = { it.clipId }) { clip ->
                ClipListCard(
                    clip = clip,
                    gameName = bookNames[clip.gameCategoryId],
                    onClick = { onOpenClip(clip) },
                )
            }
        }
    }
}

@Composable
private fun AddGameDialog(
    state: ShelfState,
    onQueryChange: (String) -> Unit,
    onPick: (GameSearchResult) -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.upload_add_game)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = state.searchQuery,
                    onValueChange = onQueryChange,
                    label = { Text(stringResource(R.string.upload_search_games)) },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )
                when {
                    state.searching || state.addingGame -> LinearProgressIndicator(Modifier.fillMaxWidth())
                    state.searchFailed -> Text(stringResource(R.string.upload_search_failed), color = MaterialTheme.colorScheme.error)
                    state.addGameFailed -> Text(stringResource(R.string.upload_add_game_failed), color = MaterialTheme.colorScheme.error)
                    state.searchQuery.trim().length >= 2 && state.searchResults.isEmpty() -> Text(
                        stringResource(R.string.upload_no_games),
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
                if (state.searchResults.isNotEmpty()) {
                    LazyColumn(Modifier.heightIn(max = 260.dp)) {
                        items(state.searchResults, key = { it.igdbId }) { game ->
                            ListItem(
                                headlineContent = { Text(game.name) },
                                leadingContent = {
                                    AsyncImage(
                                        model = game.coverUrl,
                                        contentDescription = null,
                                        modifier = Modifier.size(width = 32.dp, height = 44.dp),
                                    )
                                },
                                modifier = Modifier.clickable(enabled = !state.addingGame) { onPick(game) },
                            )
                        }
                    }
                }
            }
        },
        confirmButton = {},
        dismissButton = {
            TextButton(onClick = onDismiss) { Text(stringResource(R.string.action_close)) }
        },
    )
}
