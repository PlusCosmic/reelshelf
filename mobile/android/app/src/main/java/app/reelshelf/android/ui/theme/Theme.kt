package app.reelshelf.android.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.reelshelf.android.data.Appearance
import app.reelshelf.core.settings.ThemeMode

val LocalReelshelfColors = staticCompositionLocalOf { ReelshelfPalettes.of(app.reelshelf.core.settings.ColorSchemeName.Default, false) }

/** The scheme's tokens, for what Material's roles don't name (the bookcase, warnings). */
object Reelshelf {
    val colors: ReelshelfColors
        @Composable get() = LocalReelshelfColors.current
}

fun ReelshelfColors.toMaterial(): ColorScheme {
    val base = if (isDark) darkColorScheme() else lightColorScheme()
    return base.copy(
        primary = fill,
        onPrimary = fillInk,
        primaryContainer = bgSoft,
        onPrimaryContainer = fg,
        secondary = accent,
        onSecondary = if (isDark) bg else fillInk,
        secondaryContainer = bgSoft,
        onSecondaryContainer = fg,
        tertiary = info,
        background = bg,
        onBackground = fg,
        surface = bg,
        onSurface = fg,
        surfaceVariant = bgSoft,
        onSurfaceVariant = fgSoft,
        surfaceContainerLowest = surface,
        surfaceContainerLow = surface,
        surfaceContainer = surface,
        surfaceContainerHigh = bgSoft,
        surfaceContainerHighest = bgSoft,
        surfaceBright = surface,
        surfaceDim = bgSoft,
        inverseSurface = fg,
        inverseOnSurface = bg,
        inversePrimary = accent,
        outline = trackBg,
        outlineVariant = line,
        error = danger,
        onError = if (isDark) bg else fillInk,
        scrim = shadow,
    )
}

/** Fraunces on the website; the phone's own serif here, for display titles. */
private val displayFamily = FontFamily.Serif

private val typography = Typography().let { base ->
    base.copy(
        displaySmall = base.displaySmall.copy(fontFamily = displayFamily, fontWeight = FontWeight.Medium),
        headlineMedium = base.headlineMedium.copy(fontFamily = displayFamily, fontWeight = FontWeight.Medium),
        headlineSmall = base.headlineSmall.copy(fontFamily = displayFamily, fontWeight = FontWeight.Medium),
        titleLarge = base.titleLarge.copy(fontWeight = FontWeight.SemiBold),
    )
}

/** The small uppercase line above a title, as the website's eyebrows read. */
val EyebrowStyle = TextStyle(fontSize = 12.sp, fontWeight = FontWeight.SemiBold, letterSpacing = 1.2.sp)

private val shapes = Shapes(
    extraSmall = RoundedCornerShape(4.dp),
    small = RoundedCornerShape(6.dp),
    medium = RoundedCornerShape(10.dp),
    large = RoundedCornerShape(16.dp),
    extraLarge = RoundedCornerShape(24.dp),
)

@Composable
fun ReelshelfTheme(appearance: Appearance, content: @Composable () -> Unit) {
    val dark = when (appearance.mode) {
        ThemeMode.System -> isSystemInDarkTheme()
        ThemeMode.Light -> false
        ThemeMode.Dark -> true
    }
    val colors = ReelshelfPalettes.of(appearance.scheme, dark)
    CompositionLocalProvider(LocalReelshelfColors provides colors) {
        MaterialTheme(colorScheme = colors.toMaterial(), typography = typography, shapes = shapes, content = content)
    }
}
