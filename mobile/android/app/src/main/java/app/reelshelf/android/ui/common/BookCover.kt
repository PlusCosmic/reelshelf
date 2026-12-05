package app.reelshelf.android.ui.common

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.graphics.toColorInt
import app.reelshelf.api.models.GameCategoryResponse
import app.reelshelf.core.library.BookStyle
import coil3.compose.AsyncImage

/** A colour from the website's `#rrggbb`. */
fun hexColor(hex: String): Color = Color(hex.toColorInt())

/**
 * A book on the shelf: its cloth (from the cover, else the book's default) with a darker spine down the left, and
 * the IGDB cover over it, or the title in the cloth's ink when there's no cover.
 */
@Composable
fun BookCover(book: GameCategoryResponse, modifier: Modifier = Modifier) {
    val binding = BookStyle.binding(book.id.toString(), book.clothColor)
    val cloth = hexColor(binding.cloth)
    val ink = hexColor(binding.ink)
    Box(modifier.clip(RoundedCornerShape(topEnd = 4.dp, bottomEnd = 4.dp, topStart = 2.dp, bottomStart = 2.dp)).background(cloth)) {
        val cover = book.coverUrl
        if (cover != null) {
            AsyncImage(
                model = cover,
                contentDescription = null,
                contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize().padding(start = 7.dp),
            )
        } else {
            val title = BookStyle.spineTitle(book.name)
            Column(Modifier.fillMaxSize().padding(start = 14.dp, end = 8.dp, top = 12.dp, bottom = 12.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                title.series?.let {
                    Text(it, color = ink.copy(alpha = 0.8f), fontSize = 11.sp, textAlign = TextAlign.Center, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
                Text(
                    title.title,
                    color = ink,
                    fontFamily = FontFamily.Serif,
                    fontWeight = FontWeight.Medium,
                    fontSize = 16.sp,
                    textAlign = TextAlign.Center,
                    maxLines = 4,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        // The spine.
        Box(Modifier.width(7.dp).fillMaxHeight().background(Color.Black.copy(alpha = 0.18f)))
    }
}
