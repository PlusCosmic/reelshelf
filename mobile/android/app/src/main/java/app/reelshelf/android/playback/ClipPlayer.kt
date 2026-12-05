package app.reelshelf.android.playback

import android.content.Context
import android.os.SystemClock
import androidx.annotation.OptIn
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.analytics.AnalyticsListener
import app.reelshelf.api.models.PlaybackFallbackRequest
import app.reelshelf.api.models.PlaybackSource
import app.reelshelf.core.library.ClipSources
import app.reelshelf.core.playback.Av1Decision
import app.reelshelf.core.playback.Av1Support
import app.reelshelf.core.playback.FallbackReason
import app.reelshelf.core.playback.FallbackReport
import app.reelshelf.core.playback.FellBehindDetector

/**
 * One clip's player: the AV1 MP4 when the phone can decode it at the clip's size and frame rate, else the H.264
 * stream. While AV1 plays it watches dropped frames, and if decoding falls behind it switches to the stream at the
 * same moment. Each fallback is reported once per play, coarsely and anonymously.
 */
@OptIn(UnstableApi::class)
class ClipPlayer(
    context: Context,
    private val sources: ClipSources,
    private val report: (PlaybackFallbackRequest) -> Unit,
) {
    val player: ExoPlayer = ExoPlayer.Builder(context).build()

    /** Whether this phone plays the AV1 file, so Save to Photos can keep it rather than ask for H.264. */
    var canPlayAv1: Boolean = false
        private set

    private val detector = FellBehindDetector()
    private var onStream = false
    private var softwareOnly = false
    private var reported = false

    init {
        val av1 = sources.av1
        val hls = sources.hls
        when {
            av1 == null && hls != null -> playStream(0)
            av1 != null -> when (val decision = Av1Support.decide(Av1Probe.decoders(av1.width, av1.height, av1.fps))) {
                is Av1Decision.PlayAv1 -> {
                    canPlayAv1 = true
                    softwareOnly = !decision.decoder.hardware
                    play(av1, MimeTypes.VIDEO_MP4, 0)
                }
                is Av1Decision.Fallback -> if (hls != null) {
                    softwareOnly = decision.softwareOnly
                    playStream(0)
                    reportOnce(decision.reason)
                } else {
                    // Nothing else to play; the decoder may still manage.
                    play(av1, MimeTypes.VIDEO_MP4, 0)
                }
            }
        }

        player.addAnalyticsListener(object : AnalyticsListener {
            override fun onDroppedVideoFrames(eventTime: AnalyticsListener.EventTime, droppedFrames: Int, elapsedMs: Long) {
                if (!onStream && detector.onDroppedFrames(droppedFrames, SystemClock.elapsedRealtime())) {
                    switchToStream(FallbackReason.FellBehind)
                }
            }
        })
        player.addListener(object : Player.Listener {
            override fun onIsPlayingChanged(isPlaying: Boolean) {
                if (isPlaying) detector.onPlaying(SystemClock.elapsedRealtime())
            }

            override fun onPlayerError(error: PlaybackException) {
                if (!onStream && sources.hls != null && error.errorCode in DECODER_ERRORS) {
                    switchToStream(FallbackReason.NoDecoder)
                }
            }
        })
        player.prepare()
        player.playWhenReady = true
    }

    var volume: Float
        get() = player.volume
        set(value) {
            player.volume = value
        }

    fun release() = player.release()

    private fun play(source: PlaybackSource, mimeType: String, positionMs: Long) {
        player.setMediaItem(MediaItem.Builder().setUri(source.url).setMimeType(mimeType).build(), positionMs)
    }

    private fun playStream(positionMs: Long) {
        val hls = sources.hls ?: return
        onStream = true
        play(hls, MimeTypes.APPLICATION_M3U8, positionMs)
    }

    private fun switchToStream(reason: FallbackReason) {
        if (sources.hls == null) return
        val position = player.currentPosition
        playStream(position)
        player.prepare()
        player.playWhenReady = true
        reportOnce(reason)
    }

    private fun reportOnce(reason: FallbackReason) {
        if (reported) return
        reported = true
        report(FallbackReport.request(reason, softwareOnly, sources.av1?.fps))
    }

    private companion object {
        val DECODER_ERRORS = setOf(
            PlaybackException.ERROR_CODE_DECODER_INIT_FAILED,
            PlaybackException.ERROR_CODE_DECODER_QUERY_FAILED,
            PlaybackException.ERROR_CODE_DECODING_FAILED,
            PlaybackException.ERROR_CODE_DECODING_FORMAT_UNSUPPORTED,
            PlaybackException.ERROR_CODE_DECODING_FORMAT_EXCEEDS_CAPABILITIES,
        )
    }
}
