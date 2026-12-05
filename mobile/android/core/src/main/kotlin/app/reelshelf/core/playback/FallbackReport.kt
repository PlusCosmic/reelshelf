package app.reelshelf.core.playback

import app.reelshelf.api.models.PlaybackFallbackRequest

/**
 * The coarse, anonymous report of a play that fell back to the H.264 stream (`POST /api/playback/fallback`), with
 * the values the API accepts (`PlaybackFallbackValues`).
 */
object FallbackReport {
    const val PLATFORM = "android"

    /** A phone whose only AV1 decoder is software that can't keep up. */
    const val FAMILY_SOFTWARE = "android_sw"
    const val FAMILY_OTHER = "mobile_other"

    fun fpsBucket(fps: Int?): String = when {
        fps == null || fps <= 0 -> "unknown"
        fps <= 30 -> "<=30"
        else -> ">30"
    }

    fun deviceFamily(reason: FallbackReason, softwareOnly: Boolean): String =
        if (reason != FallbackReason.NoDecoder && softwareOnly) FAMILY_SOFTWARE else FAMILY_OTHER

    fun request(reason: FallbackReason, softwareOnly: Boolean, fps: Int?) = PlaybackFallbackRequest(
        platform = PLATFORM,
        deviceFamily = deviceFamily(reason, softwareOnly),
        fpsBucket = fpsBucket(fps),
        reason = reason.key,
    )
}
