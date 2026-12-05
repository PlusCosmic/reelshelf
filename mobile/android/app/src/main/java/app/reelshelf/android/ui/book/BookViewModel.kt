package app.reelshelf.android.ui.book

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.reelshelf.android.AppContainer
import app.reelshelf.api.models.Clip
import app.reelshelf.api.models.GameCategoryResponse
import app.reelshelf.api.models.LegendCount
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.api.valueOrNull
import app.reelshelf.core.library.ClipPhase
import app.reelshelf.core.library.anyProcessing
import app.reelshelf.core.library.isApexLegends
import app.reelshelf.core.library.phase
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.util.UUID

data class BookState(
    val book: GameCategoryResponse? = null,
    val bookNames: Map<UUID, String> = emptyMap(),
    val clips: List<Clip>? = null,
    val totalClips: Long? = null,
    val page: Int = 0,
    val totalPages: Long = 0,
    val legends: List<LegendCount> = emptyList(),
    val legend: String? = null,
    val failed: Boolean = false,
    val refreshing: Boolean = false,
    val loadingMore: Boolean = false,
)

/** One book's clips (or all library clips when `bookId == null`), newest first, polling processing clips until ready. */
class BookViewModel(private val container: AppContainer, bookId: String?) : ViewModel() {
    private val categoryId: UUID? = bookId?.let(UUID::fromString)
    private val stateFlow = MutableStateFlow(BookState())
    val state: StateFlow<BookState> = stateFlow.asStateFlow()
    private var polling: Job? = null

    init {
        load()
    }

    fun load(refreshing: Boolean = false) {
        stateFlow.update { it.copy(refreshing = refreshing, failed = false) }
        viewModelScope.launch {
            val book = if (categoryId != null) {
                stateFlow.value.book ?: apiCall { container.api.games.getGameCategoryById(categoryId) }.valueOrNull()
            } else {
                null
            }
            val bookNames = if (categoryId == null && stateFlow.value.bookNames.isEmpty()) {
                apiCall { container.api.games.getUserGameCategories() }.valueOrNull()
                    ?.associateBy({ it.id }, { it.name })
                    .orEmpty()
            } else {
                stateFlow.value.bookNames
            }
            val legends = if (book != null && isApexLegends(book.slug)) {
                apiCall { container.api.clips.getClipLegends() }.valueOrNull().orEmpty()
            } else {
                emptyList()
            }
            when (val page = fetch(1)) {
                is ApiResult.Success -> stateFlow.update { current ->
                    current.copy(
                        book = book,
                        bookNames = bookNames,
                        clips = page.value.clips,
                        totalClips = if (current.legend == null) page.value.totalClips else current.totalClips,
                        page = 1,
                        totalPages = page.value.totalPages,
                        legends = legends,
                        refreshing = false,
                    )
                }
                is ApiResult.Failure -> stateFlow.update {
                    it.copy(book = book, bookNames = bookNames, failed = it.clips == null, refreshing = false)
                }
            }
            pollWhileProcessing()
        }
    }

    fun loadMore() {
        val current = stateFlow.value
        if (current.loadingMore || current.clips == null || current.page >= current.totalPages) return
        stateFlow.update { it.copy(loadingMore = true) }
        viewModelScope.launch {
            val next = current.page + 1
            when (val page = fetch(next)) {
                is ApiResult.Success -> stateFlow.update { state ->
                    val known = state.clips.orEmpty().map { it.clipId }.toSet()
                    state.copy(
                        clips = state.clips.orEmpty() + page.value.clips.filter { it.clipId !in known },
                        page = next,
                        totalPages = page.value.totalPages,
                        loadingMore = false,
                    )
                }
                is ApiResult.Failure -> stateFlow.update { it.copy(loadingMore = false) }
            }
        }
    }

    fun pickLegend(legend: String?) {
        if (legend == stateFlow.value.legend) return
        stateFlow.update { it.copy(legend = legend, clips = null, page = 0) }
        load()
    }

    private suspend fun fetch(page: Int) = apiCall {
        container.api.clips.getClips(page = page, pageSize = PAGE_SIZE, categoryId = categoryId, legend = stateFlow.value.legend)
    }

    /** Every few seconds, asks after each clip still on its way to ready until none is. */
    private fun pollWhileProcessing() {
        if (polling?.isActive == true) return
        polling = viewModelScope.launch {
            while (stateFlow.value.clips.orEmpty().anyProcessing()) {
                delay(POLL_MS)
                val processing = stateFlow.value.clips.orEmpty()
                    .filter { it.video.status.phase() == ClipPhase.Processing }
                    .take(MAX_POLLED)
                val fresh = processing.mapNotNull { clip -> apiCall { container.api.clips.getVideoById(clip.clipId) }.valueOrNull() }
                    .associateBy { it.clipId }
                stateFlow.update { state -> state.copy(clips = state.clips?.map { fresh[it.clipId] ?: it }) }
            }
        }
    }

    private companion object {
        const val PAGE_SIZE = 48
        const val POLL_MS = 5_000L
        const val MAX_POLLED = 12
    }
}
