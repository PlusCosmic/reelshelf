package app.reelshelf.android.ui.player

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.reelshelf.android.AppContainer
import app.reelshelf.android.data.SaveToPhotos
import app.reelshelf.android.playback.ClipPlayer
import app.reelshelf.api.models.BinClipsRequest
import app.reelshelf.api.models.Clip
import app.reelshelf.api.models.PlaybackFallbackRequest
import app.reelshelf.api.models.RestoreClipsRequest
import app.reelshelf.api.models.UpdateTitleRequest
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.library.split
import app.reelshelf.core.settings.shareUrl
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.io.IOException
import java.util.UUID

data class PlayerState(
    val clip: Clip? = null,
    val failed: Boolean = false,
    val muted: Boolean = false,
    /** Progress of Save to Photos: null when not saving, NaN while its size is unknown. */
    val saving: Float? = null,
    val makingLink: Boolean = false,
)

sealed interface PlayerEvent {
    data object RenameFailed : PlayerEvent
    data class ShareLink(val url: String) : PlayerEvent
    data object ShareFailed : PlayerEvent
    data object Saved : PlayerEvent
    data object SaveFailed : PlayerEvent
    data object Binned : PlayerEvent
    data object BinFailed : PlayerEvent
}

class PlayerViewModel(private val container: AppContainer, clipId: String) : ViewModel() {
    private val id = UUID.fromString(clipId)
    private val stateFlow = MutableStateFlow(PlayerState(muted = container.prefs.muted))
    val state: StateFlow<PlayerState> = stateFlow.asStateFlow()
    private val eventFlow = MutableSharedFlow<PlayerEvent>(extraBufferCapacity = 4)
    val events: SharedFlow<PlayerEvent> = eventFlow.asSharedFlow()

    var player: ClipPlayer? = null
        private set

    init {
        load()
    }

    fun load() {
        stateFlow.update { it.copy(failed = false) }
        viewModelScope.launch {
            when (val result = apiCall { container.api.clips.getVideoById(id) }) {
                is ApiResult.Success -> {
                    val clip = result.value
                    player?.release()
                    player = ClipPlayer(container.application, clip.video.sources.split(), ::reportFallback).also {
                        it.volume = if (stateFlow.value.muted) 0f else container.prefs.volume
                    }
                    stateFlow.update { it.copy(clip = clip) }
                    apiCall { container.api.clips.markVideoAsViewed(id) }
                }
                is ApiResult.Failure -> stateFlow.update { it.copy(failed = true) }
            }
        }
    }

    fun toggleMute() {
        val muted = !stateFlow.value.muted
        container.prefs.muted = muted
        player?.volume = if (muted) 0f else container.prefs.volume
        stateFlow.update { it.copy(muted = muted) }
    }

    fun rename(title: String) {
        val trimmed = title.trim()
        if (trimmed.isEmpty()) return
        viewModelScope.launch {
            when (val result = apiCall { container.api.clips.updateClipTitle(id, UpdateTitleRequest(trimmed)) }) {
                is ApiResult.Success -> stateFlow.update { it.copy(clip = result.value) }
                is ApiResult.Failure -> eventFlow.emit(PlayerEvent.RenameFailed)
            }
        }
    }

    fun shareLink() {
        stateFlow.update { it.copy(makingLink = true) }
        viewModelScope.launch {
            val event = when (val result = apiCall { container.api.clips.shareVideo(id) }) {
                is ApiResult.Success -> PlayerEvent.ShareLink(shareUrl(container.origin, result.value.sharePath))
                is ApiResult.Failure -> PlayerEvent.ShareFailed
            }
            stateFlow.update { it.copy(makingLink = false) }
            eventFlow.emit(event)
        }
    }

    fun saveToPhotos() {
        val clip = stateFlow.value.clip ?: return
        if (stateFlow.value.saving != null) return
        stateFlow.update { it.copy(saving = Float.NaN) }
        // In the app's scope, so leaving the player doesn't stop a download half way.
        container.scope.launch {
            val saver = SaveToPhotos(container.application, container.httpClient, container.origin)
            val h264 = player?.canPlayAv1 != true
            val event = try {
                saver.save(clip.videoId.toString(), clip.video.title, h264) { progress ->
                    stateFlow.update { it.copy(saving = progress ?: Float.NaN) }
                }
                PlayerEvent.Saved
            } catch (error: IOException) {
                PlayerEvent.SaveFailed
            }
            stateFlow.update { it.copy(saving = null) }
            eventFlow.emit(event)
        }
    }

    fun moveToBin() {
        viewModelScope.launch {
            val request = BinClipsRequest(clipIds = listOf(id), filter = null)
            when (apiCall { container.api.bin.binClips(request) }) {
                is ApiResult.Success -> {
                    player?.player?.pause()
                    eventFlow.emit(PlayerEvent.Binned)
                }
                is ApiResult.Failure -> eventFlow.emit(PlayerEvent.BinFailed)
            }
        }
    }

    /** Undo for Move to bin, which outlives this screen. */
    suspend fun restore(): Boolean =
        apiCall { container.api.bin.restoreClips(RestoreClipsRequest(listOf(id))) } is ApiResult.Success

    private fun reportFallback(request: PlaybackFallbackRequest) {
        container.scope.launch { apiCall { container.api.playback.reportPlaybackFallback(request) } }
    }

    override fun onCleared() {
        player?.release()
        player = null
    }
}
