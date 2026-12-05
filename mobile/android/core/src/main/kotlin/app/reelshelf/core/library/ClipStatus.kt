package app.reelshelf.core.library

import app.reelshelf.api.models.Clip
import app.reelshelf.api.models.ClipVideoStatus
import app.reelshelf.api.models.PlaybackSource

/** A clip's place between upload and playing, as the library shows it. */
enum class ClipPhase { Ready, Processing, Failed }

fun ClipVideoStatus.phase(): ClipPhase = when (this) {
    ClipVideoStatus.ready -> ClipPhase.Ready
    ClipVideoStatus.awaiting_upload,
    ClipVideoStatus.uploaded,
    ClipVideoStatus.processing,
    ClipVideoStatus.unknown_default_open_api,
    -> ClipPhase.Processing
    ClipVideoStatus.encode_failed, ClipVideoStatus.upload_failed -> ClipPhase.Failed
}

/** Whether the list should keep asking for news: some clip is still on its way to ready. */
fun List<Clip>.anyProcessing(): Boolean = any { it.video.status.phase() == ClipPhase.Processing }

const val HLS_TYPE = "application/vnd.apple.mpegurl"
const val MP4_TYPE = "video/mp4"

/** The clip's AV1 MP4 (`video/mp4`, possibly with codecs) and its H.264 HLS fallback, either of which can be absent. */
data class ClipSources(val av1: PlaybackSource?, val hls: PlaybackSource?)

fun List<PlaybackSource>.split(): ClipSources = ClipSources(
    av1 = firstOrNull { it.type.substringBefore(';').trim().equals(MP4_TYPE, ignoreCase = true) },
    hls = firstOrNull { it.type.substringBefore(';').trim().equals(HLS_TYPE, ignoreCase = true) },
)

/** The Apex Legends book, which can filter by legend. */
fun isApexLegends(slug: String): Boolean = slug == "apex-legends"
