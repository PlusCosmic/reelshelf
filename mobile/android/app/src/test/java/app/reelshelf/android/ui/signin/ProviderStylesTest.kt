package app.reelshelf.android.ui.signin

import androidx.compose.ui.graphics.Color
import app.reelshelf.core.auth.AuthProvider
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ProviderStylesTest {
    @Test
    fun `brand colours`() {
        assertEquals(Color(0xFF5865F2), ProviderStyles.of(AuthProvider.Discord, dark = false).container)
        assertEquals(Color(0xFF9146FF), ProviderStyles.of(AuthProvider.Twitch, dark = true).container)
        val google = ProviderStyles.of(AuthProvider.Google, dark = true)
        assertEquals(Color.White, google.container)
        assertFalse(google.tintIcon)
        assertTrue(google.border != null)
    }

    @Test
    fun `apple is black on light and white on dark`() {
        assertEquals(Color.Black, ProviderStyles.of(AuthProvider.Apple, dark = false).container)
        assertEquals(Color.White, ProviderStyles.of(AuthProvider.Apple, dark = false).content)
        assertEquals(Color.White, ProviderStyles.of(AuthProvider.Apple, dark = true).container)
        assertEquals(Color.Black, ProviderStyles.of(AuthProvider.Apple, dark = true).content)
    }
}
