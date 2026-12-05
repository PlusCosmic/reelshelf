package app.reelshelf.android.ui.bin

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.reelshelf.android.AppContainer
import app.reelshelf.api.models.Clip
import app.reelshelf.api.models.DeleteBinnedClipsRequest
import app.reelshelf.api.models.RestoreClipsRequest
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.util.UUID

data class BinState(
    val clips: List<Clip>? = null,
    val retentionDays: Int = 30,
    val selected: Set<UUID> = emptySet(),
    val failed: Boolean = false,
    val refreshing: Boolean = false,
    val working: Boolean = false,
)

sealed interface BinEvent {
    data class Restored(val count: Int) : BinEvent
    data object RestoreFailed : BinEvent
    data object DeleteFailed : BinEvent
    data class Held(val count: Int) : BinEvent
}

/** The bin: clips wait here before they're permanently deleted, and can be put back. */
class BinViewModel(private val container: AppContainer) : ViewModel() {
    private val stateFlow = MutableStateFlow(BinState())
    val state: StateFlow<BinState> = stateFlow.asStateFlow()
    private val eventFlow = MutableSharedFlow<BinEvent>(extraBufferCapacity = 4)
    val events: SharedFlow<BinEvent> = eventFlow.asSharedFlow()

    init {
        load()
    }

    fun load(refreshing: Boolean = false) {
        stateFlow.update { it.copy(refreshing = refreshing, failed = false) }
        viewModelScope.launch {
            when (val result = apiCall { container.api.bin.getClipBin(page = 1, pageSize = PAGE_SIZE) }) {
                is ApiResult.Success -> stateFlow.update { state ->
                    val ids = result.value.clips.map { it.clipId }.toSet()
                    state.copy(
                        clips = result.value.clips,
                        retentionDays = result.value.retentionDays,
                        selected = state.selected.intersect(ids),
                        refreshing = false,
                    )
                }
                is ApiResult.Failure -> stateFlow.update { it.copy(failed = it.clips == null, refreshing = false) }
            }
        }
    }

    fun toggle(id: UUID) = stateFlow.update {
        it.copy(selected = if (id in it.selected) it.selected - id else it.selected + id)
    }

    fun clearSelection() = stateFlow.update { it.copy(selected = emptySet()) }

    fun restore(ids: Set<UUID>) {
        if (ids.isEmpty()) return
        stateFlow.update { it.copy(working = true) }
        viewModelScope.launch {
            when (val result = apiCall { container.api.bin.restoreClips(RestoreClipsRequest(ids.toList())) }) {
                is ApiResult.Success -> {
                    val restored = result.value.clipIds.toSet()
                    stateFlow.update { state ->
                        state.copy(
                            clips = state.clips?.filterNot { it.clipId in restored },
                            selected = state.selected - restored,
                            working = false,
                        )
                    }
                    eventFlow.emit(BinEvent.Restored(restored.size))
                }
                is ApiResult.Failure -> {
                    stateFlow.update { it.copy(working = false) }
                    eventFlow.emit(BinEvent.RestoreFailed)
                }
            }
        }
    }

    /** Permanently deletes [ids], or with null the whole bin (asked for again while some remain). */
    fun delete(ids: Set<UUID>?) {
        stateFlow.update { it.copy(working = true) }
        viewModelScope.launch {
            var held = 0
            var failed = false
            var rounds = 0
            while (rounds++ < MAX_EMPTY_ROUNDS) {
                val request = DeleteBinnedClipsRequest(ids?.toList())
                when (val result = apiCall { container.api.bin.deleteBinnedClips(request) }) {
                    is ApiResult.Success -> {
                        held = result.value.heldIds.size
                        val deleted = result.value.deletedIds.toSet()
                        stateFlow.update { state ->
                            state.copy(clips = state.clips?.filterNot { it.clipId in deleted }, selected = state.selected - deleted)
                        }
                        if (ids != null || result.value.remaining <= 0 || deleted.isEmpty()) break
                    }
                    is ApiResult.Failure -> {
                        failed = true
                        break
                    }
                }
            }
            stateFlow.update { it.copy(working = false) }
            when {
                failed -> eventFlow.emit(BinEvent.DeleteFailed)
                held > 0 -> eventFlow.emit(BinEvent.Held(held))
            }
            load()
        }
    }

    private companion object {
        const val PAGE_SIZE = 100
        const val MAX_EMPTY_ROUNDS = 50
    }
}
