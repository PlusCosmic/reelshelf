package app.reelshelf.core.playback

import app.reelshelf.api.models.PlaybackSource
import app.reelshelf.core.library.split
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PlaybackTest {
    private fun decoder(name: String, hardware: Boolean, supported: Boolean = true, covered: Boolean? = null) =
        Av1DecoderReport(name, hardware, supported, covered)

    @Test
    fun `no AV1 decoder falls back`() {
        assertEquals(Av1Decision.Fallback(FallbackReason.NoDecoder, softwareOnly = false), Av1Support.decide(emptyList()))
    }

    @Test
    fun `hardware is preferred when both can play`() {
        val software = decoder("c2.android.av1-dav1d.decoder", hardware = false)
        val hardware = decoder("c2.qti.av1.decoder", hardware = true)
        assertEquals(Av1Decision.PlayAv1(hardware), Av1Support.decide(listOf(software, hardware)))
    }

    @Test
    fun `a software decoder without performance points still plays`() {
        val software = decoder("c2.android.av1.decoder", hardware = false)
        assertEquals(Av1Decision.PlayAv1(software), Av1Support.decide(listOf(software)))
    }

    @Test
    fun `decoders that can't take the size or rate are too slow`() {
        val tooSmall = decoder("c2.android.av1.decoder", hardware = false, supported = false)
        val tooSlow = decoder("c2.android.av1-dav1d.decoder", hardware = false, covered = false)
        assertEquals(
            Av1Decision.Fallback(FallbackReason.DecoderTooSlow, softwareOnly = true),
            Av1Support.decide(listOf(tooSmall, tooSlow)),
        )
        assertEquals(
            Av1Decision.Fallback(FallbackReason.DecoderTooSlow, softwareOnly = false),
            Av1Support.decide(listOf(decoder("hw", hardware = true, supported = false))),
        )
    }

    @Test
    fun `reports use the API's buckets`() {
        val slow = FallbackReport.request(FallbackReason.DecoderTooSlow, softwareOnly = true, fps = 60)
        assertEquals("android", slow.platform)
        assertEquals("android_sw", slow.deviceFamily)
        assertEquals(">30", slow.fpsBucket)
        assertEquals("decoder_too_slow", slow.reason)

        val none = FallbackReport.request(FallbackReason.NoDecoder, softwareOnly = false, fps = 30)
        assertEquals("mobile_other", none.deviceFamily)
        assertEquals("<=30", none.fpsBucket)
        assertEquals("no_decoder", none.reason)

        assertEquals("unknown", FallbackReport.fpsBucket(null))
        assertEquals("fell_behind", FallbackReason.FellBehind.key)
        assertEquals("mobile_other", FallbackReport.deviceFamily(FallbackReason.FellBehind, softwareOnly = false))
    }

    @Test
    fun `dropped frames trip once, after the warm-up`() {
        val detector = FellBehindDetector(windowMs = 4_000, windowThreshold = 24, graceMs = 1_500)
        detector.onPlaying(0)
        assertFalse(detector.onDroppedFrames(100, 1_000))
        assertFalse(detector.onDroppedFrames(10, 2_000))
        assertFalse(detector.onDroppedFrames(10, 7_000))
        assertTrue(detector.onDroppedFrames(14, 8_000))
        assertTrue(detector.tripped)
        assertFalse(detector.onDroppedFrames(100, 9_000))
    }

    @Test
    fun `old drops leave the window`() {
        val detector = FellBehindDetector(windowMs = 4_000, windowThreshold = 24, graceMs = 0)
        detector.onPlaying(0)
        assertFalse(detector.onDroppedFrames(20, 1_000))
        assertFalse(detector.onDroppedFrames(20, 6_000))
        assertFalse(detector.tripped)
    }

    @Test
    fun `sources split into the AV1 MP4 and the stream`() {
        val av1 = PlaybackSource("https://media/av1.mp4", "video/mp4; codecs=\"av01.0.08M.08\"", 1080, 1920, 60)
        val hls = PlaybackSource("https://stream/clip.m3u8", "application/vnd.apple.mpegurl")
        assertEquals(av1, listOf(av1, hls).split().av1)
        assertEquals(hls, listOf(av1, hls).split().hls)
        assertNull(listOf(av1).split().hls)
    }
}
