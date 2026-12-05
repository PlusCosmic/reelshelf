package app.reelshelf.android.ui.shelf

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.ViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.compose.viewModel
import app.reelshelf.android.AppContainer
import app.reelshelf.android.R
import app.reelshelf.android.ui.common.BookCover
import app.reelshelf.android.ui.common.FabClearance
import app.reelshelf.android.ui.common.LoadFailedState
import app.reelshelf.android.ui.common.LoadingState
import app.reelshelf.android.ui.common.MessageState
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.api.models.GameCategoryResponse
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

data class ShelfState(
    val books: List<GameCategoryResponse>? = null,
    val failed: Boolean = false,
    val refreshing: Boolean = false,
)

class ShelfViewModel(private val container: AppContainer) : ViewModel() {
    private val stateFlow = MutableStateFlow(ShelfState())
    val state: StateFlow<ShelfState> = stateFlow.asStateFlow()

    init {
        load()
    }

    fun load(refreshing: Boolean = false) {
        stateFlow.value = stateFlow.value.copy(refreshing = refreshing, failed = false)
        viewModelScope.launch {
            stateFlow.value = when (val result = apiCall { container.api.games.getUserGameCategories() }) {
                is ApiResult.Success -> ShelfState(books = result.value)
                is ApiResult.Failure -> stateFlow.value.copy(failed = stateFlow.value.books == null, refreshing = false)
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ShelfScreen(onOpenBook: (String) -> Unit) {
    val container = appContainer()
    val viewModel = viewModel { ShelfViewModel(container) }
    val state by viewModel.state.collectAsStateWithLifecycle()

    Scaffold(topBar = { TopAppBar(title = { Text(stringResource(R.string.shelf_title)) }) }) { padding ->
        val books = state.books
        when {
            books == null && state.failed -> LoadFailedState(stringResource(R.string.shelf_load_failed), onRetry = { viewModel.load() }, modifier = Modifier.padding(padding))
            books == null -> LoadingState(Modifier.padding(padding))
            else -> PullToRefreshBox(
                isRefreshing = state.refreshing,
                onRefresh = { viewModel.load(refreshing = true) },
                modifier = Modifier.fillMaxSize().padding(padding),
            ) {
                if (books.isEmpty()) {
                    MessageState(
                        title = stringResource(R.string.shelf_empty_title),
                        body = stringResource(R.string.shelf_empty_body),
                    )
                } else {
                    Shelf(books, onOpenBook)
                }
            }
        }
    }
}

@Composable
private fun Shelf(books: List<GameCategoryResponse>, onOpenBook: (String) -> Unit) {
    LazyVerticalGrid(
        columns = GridCells.Adaptive(104.dp),
        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 8.dp, bottom = FabClearance),
        horizontalArrangement = Arrangement.spacedBy(14.dp),
        verticalArrangement = Arrangement.spacedBy(18.dp),
        modifier = Modifier.fillMaxSize(),
    ) {
        items(books, key = { it.id }) { book ->
            Column(Modifier.clickable { onOpenBook(book.id.toString()) }) {
                BookCover(book, Modifier.fillMaxWidth().aspectRatio(3f / 4f))
                Text(
                    book.name,
                    style = MaterialTheme.typography.bodySmall,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(top = 6.dp),
                )
            }
        }
        item(span = { GridItemSpan(maxLineSpan) }) {
            // IGDB's terms ask for this credit wherever its covers and game data appear.
            Text(
                stringResource(R.string.shelf_igdb_credit),
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
            )
        }
    }
}
