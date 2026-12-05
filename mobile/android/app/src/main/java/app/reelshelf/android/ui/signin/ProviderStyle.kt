package app.reelshelf.android.ui.signin

import androidx.annotation.DrawableRes
import androidx.compose.ui.graphics.Color
import app.reelshelf.android.R
import app.reelshelf.core.auth.AuthProvider

/** How each provider's button looks, following its own brand rules and the website's `.rs-provider-login`. */
data class ProviderStyle(
    val container: Color,
    val content: Color,
    val border: Color?,
    @param:DrawableRes val icon: Int,
    /** Google's mark keeps its four colours; the others take the button's ink. */
    val tintIcon: Boolean,
)

object ProviderStyles {
    private val discord = Color(0xFF5865F2)
    private val twitch = Color(0xFF9146FF)
    private val googleInk = Color(0xFF1F1F1F)
    private val googleOutline = Color(0xFF747775)

    fun of(provider: AuthProvider, dark: Boolean): ProviderStyle = when (provider) {
        AuthProvider.Discord -> ProviderStyle(discord, Color.White, null, R.drawable.ic_provider_discord, tintIcon = true)
        AuthProvider.Twitch -> ProviderStyle(twitch, Color.White, null, R.drawable.ic_provider_twitch, tintIcon = true)
        AuthProvider.Google -> ProviderStyle(Color.White, googleInk, googleOutline, R.drawable.ic_provider_google, tintIcon = false)
        // Apple's guidelines: black on a light page, white on a dark one.
        AuthProvider.Apple -> if (dark) {
            ProviderStyle(Color.White, Color.Black, null, R.drawable.ic_provider_apple, tintIcon = true)
        } else {
            ProviderStyle(Color.Black, Color.White, null, R.drawable.ic_provider_apple, tintIcon = true)
        }
    }
}
