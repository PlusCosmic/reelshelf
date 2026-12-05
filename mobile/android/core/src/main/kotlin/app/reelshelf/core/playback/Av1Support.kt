package app.reelshelf.core.playback

/**
 * What the phone said about one AV1 (`video/av01`) decoder for a particular clip: whether it is hardware, whether
 * its `VideoCapabilities` take the clip's size and frame rate, and (Android 10+) whether its performance points
 * cover them.
 */
data class Av1DecoderReport(
    val name: String,
    val hardware: Boolean,
    val sizeAndRateSupported: Boolean,
    /** Null when the decoder publishes no performance points (before Android 10, or none listed). */
    val performanceCovered: Boolean?,
)

/** Why a clip plays from the H.264 stream instead of its AV1 MP4: the API's `PlaybackFallbackValues.Reasons`. */
enum class FallbackReason(val key: String) {
    NoDecoder("no_decoder"),
    DecoderTooSlow("decoder_too_slow"),
    FellBehind("fell_behind"),
}

sealed interface Av1Decision {
    data class PlayAv1(val decoder: Av1DecoderReport) : Av1Decision
    data class Fallback(val reason: FallbackReason, val softwareOnly: Boolean) : Av1Decision
}

object Av1Support {
    /**
     * Plays AV1 when a decoder takes the clip's size and frame rate and doesn't say it is too slow for them,
     * preferring hardware.
     */
    fun decide(decoders: List<Av1DecoderReport>): Av1Decision {
        if (decoders.isEmpty()) {
            return Av1Decision.Fallback(FallbackReason.NoDecoder, softwareOnly = false)
        }
        val capable = decoders
            .filter { it.sizeAndRateSupported && it.performanceCovered != false }
            .sortedByDescending { it.hardware }
        val chosen = capable.firstOrNull()
            ?: return Av1Decision.Fallback(FallbackReason.DecoderTooSlow, softwareOnly = decoders.none { it.hardware })
        return Av1Decision.PlayAv1(chosen)
    }
}
