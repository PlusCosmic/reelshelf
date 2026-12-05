package app.reelshelf.android.ui.upload

import android.net.Uri
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.reelshelf.android.AppContainer
import app.reelshelf.android.data.ClipTrimmer
import app.reelshelf.android.data.StagedClip
import app.reelshelf.android.upload.UploadWorker
import app.reelshelf.api.models.AddGameFromIgdbRequest
import app.reelshelf.api.models.GameCategoryResponse
import app.reelshelf.api.models.GameSearchResult
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.plan.PlanLimits
import app.reelshelf.core.plan.TrimBudget
import app.reelshelf.core.plan.TrimDecision
import app.reelshelf.core.plan.TrimSelection
import app.reelshelf.core.settings.BookRecency
import app.reelshelf.core.upload.UploadItem
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.io.IOException
import java.util.UUID

/** Videos to add: picked with the + button or shared from another app, and the book to start with. */
data class UploadRequest(val uris: List<Uri>, val preferredBookId: String?)

/** A staged clip in the sheet, with its trim and what the plan allows it. */
data class UploadClip(
    val staged: StagedClip,
    val trim: TrimSelection? = null,
    val decision: TrimDecision = TrimDecision.Fits,
    /** The plan's limit this clip was trimmed against, for checking the trim landed inside it. */
    val limitSeconds: Int? = null,
) {
    val id: String get() = staged.id

    /** How long it will be once uploaded. */
    val seconds: Double? get() = trim?.length ?: staged.durationSeconds

    val isTrimmed: Boolean
        get() {
            val selection = trim ?: return false
            val duration = staged.durationSeconds ?: return false
            return selection.start > TRIM_EPSILON || selection.end < duration - TRIM_EPSILON
        }

    private companion object {
        const val TRIM_EPSILON = 0.05
    }
}

sealed interface UploadPhase {
    data object Staging : UploadPhase
    data object StagingFailed : UploadPhase
    data object PlanFailed : UploadPhase
    data object Ready : UploadPhase

    /** The plan has less than the shortest billable clip left. */
    data object LibraryFull : UploadPhase
    data class Trimming(val clipName: String, val progress: Float) : UploadPhase
    data class TrimFailed(val clipName: String) : UploadPhase
    data object Queued : UploadPhase
}

data class GameSearch(
    val open: Boolean = false,
    val query: String = "",
    val results: List<GameSearchResult> = emptyList(),
    val searching: Boolean = false,
    val failed: Boolean = false,
    val adding: Boolean = false,
    val addFailed: Boolean = false,
)

data class UploadState(
    val phase: UploadPhase = UploadPhase.Staging,
    val clips: List<UploadClip> = emptyList(),
    val books: List<GameCategoryResponse> = emptyList(),
    val bookId: String? = null,
    val plan: PlanLimits? = null,
    val search: GameSearch = GameSearch(),
) {
    val uploadable: List<UploadClip> get() = clips.filter { it.decision == TrimDecision.Fits }
    val canSubmit: Boolean
        get() = phase == UploadPhase.Ready && bookId != null && uploadable.isNotEmpty() &&
            clips.none { it.decision is TrimDecision.MustTrim }
}

/**
 * The upload sheet: stages the videos straight away, loads the shelf and the plan, decides which clips must be
 * trimmed to fit, trims them on the phone, and queues them for the background uploader.
 */
class UploadViewModel(private val container: AppContainer, private val request: UploadRequest) : ViewModel() {
    private val stateFlow = MutableStateFlow(UploadState())
    val state: StateFlow<UploadState> = stateFlow.asStateFlow()
    private var searchJob: Job? = null
    private var submitted = false

    init {
        start()
    }

    fun start() {
        stateFlow.update { it.copy(phase = UploadPhase.Staging) }
        viewModelScope.launch {
            val staged = stateFlow.value.clips.map { it.staged }.ifEmpty { stageAll() }
            if (staged.isEmpty()) {
                stateFlow.update { it.copy(phase = UploadPhase.StagingFailed) }
                return@launch
            }
            val books = apiCall { container.api.games.getUserGameCategories() }
            val plan = apiCall { container.api.users.getMyPlan() }
            if (plan !is ApiResult.Success || books !is ApiResult.Success) {
                stateFlow.update { it.copy(clips = staged.map(::UploadClip), phase = UploadPhase.PlanFailed) }
                return@launch
            }
            val usage = container.prefs.bookUsage()
            val ordered = BookRecency.sort(books.value, { it.id.toString() }, usage)
            val picked = BookRecency.pick(ordered, { it.id.toString() }, request.preferredBookId ?: container.prefs.lastBookId, usage)
            stateFlow.update {
                decide(
                    it.copy(
                        clips = staged.map(::UploadClip),
                        books = ordered,
                        bookId = picked?.id?.toString(),
                        plan = PlanLimits.from(plan.value),
                    ),
                )
            }
        }
    }

    private suspend fun stageAll(): List<StagedClip> = request.uris.mapNotNull { uri ->
        try {
            container.staging.stage(uri)
        } catch (error: IOException) {
            null
        } catch (error: SecurityException) {
            null
        }
    }

    fun selectBook(id: String) = stateFlow.update { it.copy(bookId = id) }

    fun remove(id: String) {
        stateFlow.value.clips.firstOrNull { it.id == id }?.let { container.staging.delete(it.staged.file) }
        stateFlow.update { decide(it.copy(clips = it.clips.filterNot { clip -> clip.id == id })) }
    }

    fun setTrim(id: String, selection: TrimSelection) {
        stateFlow.update { state ->
            val clips = state.clips.map { clip ->
                if (clip.id != id) return@map clip
                val limit = (clip.decision as? TrimDecision.MustTrim)?.maxSeconds ?: clip.limitSeconds
                clip.copy(trim = selection, limitSeconds = limit)
            }
            decide(state.copy(clips = clips))
        }
    }

    /** Works out each clip's decision in order, earlier clips using up the plan's room first. */
    private fun decide(state: UploadState): UploadState {
        val plan = state.plan ?: return state
        var queued = 0
        val clips = state.clips.map { clip ->
            val seconds = clip.seconds
            val decision = if (seconds == null) {
                if ((plan.remainingSeconds ?: Int.MAX_VALUE) < plan.minBillableClipSeconds) TrimDecision.LibraryFull else TrimDecision.Fits
            } else {
                TrimBudget.decide(seconds, plan, queued)
            }
            if (decision == TrimDecision.Fits) queued += plan.billableSeconds(seconds ?: 0.0)
            clip.copy(decision = decision)
        }
        val full = (plan.remainingSeconds ?: Int.MAX_VALUE) < plan.minBillableClipSeconds
        val phase = when {
            state.phase !is UploadPhase.Staging && state.phase !is UploadPhase.Ready && state.phase !is UploadPhase.LibraryFull -> state.phase
            full -> UploadPhase.LibraryFull
            else -> UploadPhase.Ready
        }
        return state.copy(clips = clips, phase = phase)
    }

    fun openSearch(open: Boolean) = stateFlow.update { it.copy(search = GameSearch(open = open)) }

    fun search(query: String) {
        stateFlow.update { it.copy(search = it.search.copy(query = query, failed = false)) }
        searchJob?.cancel()
        if (query.isBlank()) {
            stateFlow.update { it.copy(search = it.search.copy(results = emptyList(), searching = false)) }
            return
        }
        searchJob = viewModelScope.launch {
            delay(SEARCH_DEBOUNCE_MS)
            stateFlow.update { it.copy(search = it.search.copy(searching = true)) }
            val result = apiCall { container.api.games.searchGames(query.trim()) }
            stateFlow.update {
                it.copy(
                    search = it.search.copy(
                        searching = false,
                        results = (result as? ApiResult.Success)?.value.orEmpty(),
                        failed = result is ApiResult.Failure,
                    ),
                )
            }
        }
    }

    fun addGame(game: GameSearchResult) {
        stateFlow.update { it.copy(search = it.search.copy(adding = true, addFailed = false)) }
        viewModelScope.launch {
            when (val result = apiCall { container.api.games.addGameCategoryFromIgdb(AddGameFromIgdbRequest(game.igdbId)) }) {
                is ApiResult.Success -> stateFlow.update { state ->
                    val book = result.value
                    val books = listOf(book) + state.books.filterNot { it.id == book.id }
                    state.copy(books = books, bookId = book.id.toString(), search = GameSearch())
                }
                is ApiResult.Failure -> stateFlow.update { it.copy(search = it.search.copy(adding = false, addFailed = true)) }
            }
        }
    }

    /** Trims what needs trimming, then queues every clip that fits and starts the uploader. */
    fun submit(onQueued: () -> Unit) {
        val state = stateFlow.value
        val bookId = state.bookId ?: return
        val book = state.books.firstOrNull { it.id.toString() == bookId } ?: return
        if (!state.canSubmit) return
        viewModelScope.launch {
            val trimmer = ClipTrimmer(container.application)
            val ready = mutableListOf<StagedClip>()
            for (clip in state.uploadable) {
                if (!clip.isTrimmed) {
                    ready += clip.staged
                    continue
                }
                val selection = clip.trim ?: continue
                stateFlow.update { it.copy(phase = UploadPhase.Trimming(clip.staged.displayName, 0f)) }
                try {
                    val output = trimmer.trim(clip.staged.file, selection, clip.limitSeconds, container.staging.newFile()) { progress ->
                        stateFlow.update { it.copy(phase = UploadPhase.Trimming(clip.staged.displayName, progress)) }
                    }
                    container.staging.delete(clip.staged.file)
                    val recordedAt = clip.staged.recordedAt.plusMillis((selection.start * 1000).toLong())
                    ready += container.staging.inspect(clip.id, output, clip.staged.displayName, null).copy(recordedAt = recordedAt)
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: IOException) {
                    stateFlow.update { it.copy(phase = UploadPhase.TrimFailed(clip.staged.displayName)) }
                    return@launch
                }
            }

            val batchId = UUID.randomUUID().toString()
            val now = System.currentTimeMillis()
            val items = ready.mapIndexed { index, staged ->
                UploadItem(
                    id = UUID.randomUUID().toString(),
                    batchId = batchId,
                    path = staged.file.path,
                    fileName = staged.displayName,
                    title = staged.title,
                    sizeBytes = staged.sizeBytes,
                    durationSeconds = staged.durationSeconds,
                    recordedAt = staged.recordedAt.toEpochMilli(),
                    gameCategoryId = book.id.toString(),
                    gameName = book.name,
                    createdAt = now + index,
                    updatedAt = now,
                )
            }
            // Clips that didn't fit stay behind; their copies go.
            state.clips.filter { it.decision != TrimDecision.Fits }.forEach { container.staging.delete(it.staged.file) }
            container.uploads.add(items)
            container.prefs.markBookUsed(bookId)
            UploadWorker.start(container.application)
            submitted = true
            stateFlow.update { it.copy(phase = UploadPhase.Queued) }
            onQueued()
        }
    }

    fun retryAfterTrimFailure() = stateFlow.update { decide(it.copy(phase = UploadPhase.Ready)) }

    override fun onCleared() {
        if (!submitted) stateFlow.value.clips.forEach { container.staging.delete(it.staged.file) }
    }

    private companion object {
        const val SEARCH_DEBOUNCE_MS = 300L
    }
}
