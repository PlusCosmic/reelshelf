package app.reelshelf.android.playback

import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.os.Build
import androidx.media3.common.MimeTypes
import app.reelshelf.core.playback.Av1DecoderReport

/**
 * Asks the phone's codec list about its AV1 decoders for a clip of [width]×[height] at [fps]: whether each takes
 * that size and rate, and (Android 10+) whether its performance points cover it. Hardware and software (dav1d,
 * libgav1) decoders both count.
 */
object Av1Probe {
    private const val DEFAULT_WIDTH = 1920
    private const val DEFAULT_HEIGHT = 1080
    private const val DEFAULT_FPS = 30

    fun decoders(width: Int?, height: Int?, fps: Int?): List<Av1DecoderReport> {
        val w = width?.takeIf { it > 0 } ?: DEFAULT_WIDTH
        val h = height?.takeIf { it > 0 } ?: DEFAULT_HEIGHT
        val rate = fps?.takeIf { it > 0 } ?: DEFAULT_FPS
        return MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
            .filter { info -> !info.isEncoder && !info.isAliasCompat() && info.supportedTypes.any { it.equals(MimeTypes.VIDEO_AV1, ignoreCase = true) } }
            .mapNotNull { info -> report(info, w, h, rate) }
    }

    private fun report(info: MediaCodecInfo, width: Int, height: Int, fps: Int): Av1DecoderReport? {
        val capabilities = try {
            info.getCapabilitiesForType(MimeTypes.VIDEO_AV1).videoCapabilities
        } catch (error: IllegalArgumentException) {
            null
        } ?: return null
        val sizeAndRate = capabilities.areSizeAndRateSupported(width, height, fps.toDouble())
        val covered = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            capabilities.supportedPerformancePoints?.takeIf { it.isNotEmpty() }?.let { points ->
                val wanted = MediaCodecInfo.VideoCapabilities.PerformancePoint(width, height, fps)
                points.any { it.covers(wanted) }
            }
        } else {
            null
        }
        return Av1DecoderReport(info.name, info.isHardwareCompat(), sizeAndRate, covered)
    }

    private fun MediaCodecInfo.isAliasCompat(): Boolean =
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q && isAlias

    /** Before Android 10 the codec list doesn't say; Google's and AOSP's software codecs are named for it. */
    private fun MediaCodecInfo.isHardwareCompat(): Boolean =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            isHardwareAccelerated
        } else {
            val lower = name.lowercase()
            !(lower.startsWith("omx.google.") || lower.startsWith("c2.android.") || lower.contains("sw") || lower.contains("dav1d") || lower.contains("gav1"))
        }
}
