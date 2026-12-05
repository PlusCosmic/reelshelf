package app.reelshelf.android.ui.upload

import app.reelshelf.android.data.StagedClip
import app.reelshelf.core.plan.TrimSelection
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.time.Instant

class UploadClipTest {
    private fun staged(duration: Double?) =
        StagedClip("id", File("clip.mp4"), "Clutch 1v3.mp4", duration, Instant.EPOCH)

    @Test
    fun `a trim that keeps the whole clip isn't a trim`() {
        assertFalse(UploadClip(staged(60.0)).isTrimmed)
        assertFalse(UploadClip(staged(60.0), trim = TrimSelection(0.0, 60.0)).isTrimmed)
        assertFalse(UploadClip(staged(60.0), trim = TrimSelection(0.02, 59.98)).isTrimmed)
        assertTrue(UploadClip(staged(60.0), trim = TrimSelection(5.0, 60.0)).isTrimmed)
        assertTrue(UploadClip(staged(60.0), trim = TrimSelection(0.0, 30.0)).isTrimmed)
    }

    @Test
    fun `its length is the trim's, else the clip's`() {
        assertEquals(60.0, UploadClip(staged(60.0)).seconds!!, 0.0)
        assertEquals(25.0, UploadClip(staged(60.0), trim = TrimSelection(5.0, 30.0)).seconds!!, 0.0)
        assertNull(UploadClip(staged(null)).seconds)
    }

    @Test
    fun `the title is the file name without its extension`() {
        assertEquals("Clutch 1v3", staged(1.0).title)
        assertEquals("noext", StagedClip("id", File("x"), "noext", 1.0, Instant.EPOCH).title)
    }
}
