package app.reelshelf.android.ui.shelf

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material3.Icon
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.ColorMatrix
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.layout
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.reelshelf.android.R
import app.reelshelf.android.ui.common.hexColor
import app.reelshelf.android.ui.theme.Reelshelf
import app.reelshelf.api.models.ClipCategoryTotals
import app.reelshelf.api.models.GameCategoryResponse
import app.reelshelf.core.library.BookStyle
import coil3.compose.AsyncImage
import java.util.UUID

private val BookShape = RoundedCornerShape(topStart = 5.dp, topEnd = 5.dp, bottomStart = 1.dp, bottomEnd = 1.dp)
private val GrayscaleFilter = ColorFilter.colorMatrix(ColorMatrix().apply { setToSaturation(0f) })

/** The horizontal Reelshelf bookcase: cloth-bound books on a plank, with a dashed slot to add a game. */
@Composable
fun Bookcase(
    books: List<GameCategoryResponse>,
    totalsByBook: Map<UUID, ClipCategoryTotals>,
    onOpenBook: (String) -> Unit,
    onAddGame: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = Reelshelf.colors
    Surface(
        color = colors.caseBack,
        shape = RoundedCornerShape(10.dp),
        border = BorderStroke(1.dp, colors.caseUpright),
        modifier = modifier.fillMaxWidth(),
    ) {
        Column(Modifier.fillMaxWidth()) {
            LazyRow(
                contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 14.dp),
                horizontalArrangement = Arrangement.spacedBy(7.dp),
                verticalAlignment = Alignment.Bottom,
                modifier = Modifier.fillMaxWidth().heightIn(min = 158.dp),
            ) {
                itemsIndexed(books, key = { _, book -> book.id }) { index, book ->
                    val totals = totalsByBook[book.id]
                    val clipCount = (totals?.clipCount ?: 0L).toInt()
                    val unviewedCount = (totals?.unviewedCount ?: 0L).toInt()
                    if (index == 0) {
                        FeaturedBook(
                            book = book,
                            clipCount = clipCount,
                            unviewedCount = unviewedCount,
                            onClick = { onOpenBook(book.id.toString()) },
                        )
                    } else {
                        BookSpine(
                            book = book,
                            clipCount = clipCount,
                            unviewedCount = unviewedCount,
                            onClick = { onOpenBook(book.id.toString()) },
                        )
                    }
                }
                item(key = "add-book") {
                    AddBookSpine(onClick = onAddGame)
                }
            }
            Box(Modifier.fillMaxWidth().height(5.dp).background(colors.plankTop))
            Box(Modifier.fillMaxWidth().height(6.dp).background(colors.plankFront))
        }
    }
}

/** Leading book on the shelf, turned face-out in its cloth binding. */
@Composable
private fun FeaturedBook(
    book: GameCategoryResponse,
    clipCount: Int,
    unviewedCount: Int,
    onClick: () -> Unit,
) {
    val colors = Reelshelf.colors
    val binding = BookStyle.binding(book.id.toString(), book.clothColor)
    val empty = clipCount == 0
    val cloth = if (empty) colors.emptyCloth else hexColor(binding.cloth)
    val ink = if (empty) colors.fgSoft else hexColor(binding.ink)
    val countLabel = if (empty) {
        stringResource(R.string.shelf_book_empty)
    } else {
        pluralStringResource(R.plurals.clip_count, clipCount, clipCount.toString())
    }
    val description = "${book.name}, $countLabel"

    Box(
        modifier = Modifier
            .size(width = 96.dp, height = 142.dp)
            .clip(BookShape)
            .background(cloth)
            .then(if (empty) Modifier.border(1.5.dp, colors.fgSoft.copy(alpha = 0.45f), BookShape) else Modifier)
            .semantics { contentDescription = description }
            .clickable(role = Role.Button, onClick = onClick),
    ) {
        if (!empty && book.coverUrl != null) {
            AsyncImage(
                model = book.coverUrl,
                contentDescription = null,
                contentScale = ContentScale.Crop,
                colorFilter = GrayscaleFilter,
                modifier = Modifier.fillMaxSize().alpha(if (binding.light) 0.14f else 0.24f),
            )
        }
        if (!empty) {
            Box(Modifier.width(2.dp).fillMaxHeight().align(Alignment.CenterStart).background(Color.White.copy(alpha = 0.08f)))
            Box(Modifier.width(4.dp).fillMaxHeight().align(Alignment.CenterEnd).background(Color.Black.copy(alpha = 0.18f)))
        }
        Column(
            verticalArrangement = Arrangement.SpaceBetween,
            modifier = Modifier.fillMaxSize().padding(horizontal = 8.dp, vertical = 9.dp),
        ) {
            Box(
                Modifier
                    .fillMaxWidth()
                    .height(2.dp)
                    .clip(RoundedCornerShape(1.dp))
                    .background(ink.copy(alpha = if (empty) 0.3f else 0.35f)),
            )
            Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
                Text(
                    book.name,
                    color = ink,
                    fontFamily = FontFamily.Serif,
                    fontWeight = FontWeight.SemiBold,
                    fontSize = 13.5.sp,
                    lineHeight = 16.sp,
                    maxLines = 3,
                    overflow = TextOverflow.Ellipsis,
                )
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(
                        countLabel,
                        color = ink.copy(alpha = 0.88f),
                        fontSize = 10.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 1,
                    )
                    if (unviewedCount > 0) {
                        UnviewedDot(lightCloth = binding.light)
                    }
                }
            }
        }
    }
}

/** Standing cloth-bound book spine. */
@Composable
private fun BookSpine(
    book: GameCategoryResponse,
    clipCount: Int,
    unviewedCount: Int,
    onClick: () -> Unit,
) {
    val colors = Reelshelf.colors
    val binding = BookStyle.binding(book.id.toString(), book.clothColor)
    val size = BookStyle.spineSize(book.id.toString(), clipCount)
    val empty = clipCount == 0
    val cloth = if (empty) colors.emptyCloth else hexColor(binding.cloth)
    val ink = if (empty) colors.fgSoft else hexColor(binding.ink)
    val split = BookStyle.spineTitle(book.name)
    val countLabel = if (empty) stringResource(R.string.shelf_book_empty) else clipCount.toString()
    val description = if (empty) {
        "${book.name}, ${stringResource(R.string.shelf_book_empty)}"
    } else {
        "${book.name}, ${pluralStringResource(R.plurals.clip_count, clipCount, clipCount.toString())}"
    }

    Box(
        modifier = Modifier
            .size(width = size.widthDp.dp, height = size.heightDp.dp)
            .clip(BookShape)
            .background(cloth)
            .then(if (empty) Modifier.border(1.5.dp, colors.fgSoft.copy(alpha = 0.45f), BookShape) else Modifier)
            .semantics { contentDescription = description }
            .clickable(role = Role.Button, onClick = onClick),
    ) {
        if (!empty && book.coverUrl != null) {
            AsyncImage(
                model = book.coverUrl,
                contentDescription = null,
                contentScale = ContentScale.Crop,
                colorFilter = GrayscaleFilter,
                modifier = Modifier.fillMaxSize().alpha(if (binding.light) 0.14f else 0.24f),
            )
        }
        if (!empty) {
            Box(Modifier.width(1.5.dp).fillMaxHeight().align(Alignment.CenterStart).background(Color.White.copy(alpha = 0.08f)))
            Box(Modifier.width(4.dp).fillMaxHeight().align(Alignment.CenterEnd).background(Color.Black.copy(alpha = 0.18f)))
        }
        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            modifier = Modifier.fillMaxSize().padding(top = 8.dp, bottom = 7.dp, start = 4.dp, end = 4.dp),
        ) {
            Box(
                Modifier
                    .fillMaxWidth(0.64f)
                    .height(2.dp)
                    .clip(RoundedCornerShape(1.dp))
                    .background(ink.copy(alpha = if (empty) 0.3f else 0.35f)),
            )
            Spacer(Modifier.height(4.dp))
            Box(
                contentAlignment = Alignment.Center,
                modifier = Modifier.weight(1f).fillMaxWidth(),
            ) {
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    modifier = Modifier.verticalRotated(),
                ) {
                    split.series?.let { series ->
                        Text(
                            series,
                            color = ink.copy(alpha = 0.82f),
                            fontSize = 8.5.sp,
                            fontWeight = FontWeight.SemiBold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                    Text(
                        split.title,
                        color = ink,
                        fontFamily = FontFamily.Serif,
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 11.5.sp,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            Spacer(Modifier.height(4.dp))
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(3.dp)) {
                Text(
                    countLabel,
                    color = ink.copy(alpha = 0.9f),
                    fontFamily = if (empty) FontFamily.Default else FontFamily.Serif,
                    fontWeight = FontWeight.SemiBold,
                    fontSize = if (empty) 9.5.sp else 11.sp,
                    maxLines = 1,
                )
                if (unviewedCount > 0) {
                    UnviewedDot(lightCloth = binding.light)
                }
            }
        }
    }
}

@Composable
private fun AddBookSpine(onClick: () -> Unit) {
    val borderColor = Reelshelf.colors.fgSoft.copy(alpha = 0.45f)
    val label = stringResource(R.string.upload_add_game)
    Box(
        contentAlignment = Alignment.Center,
        modifier = Modifier
            .size(width = 44.dp, height = 104.dp)
            .clip(BookShape)
            .drawBehind {
                drawRoundRect(
                    color = borderColor,
                    cornerRadius = CornerRadius(5.dp.toPx(), 5.dp.toPx()),
                    style = Stroke(
                        width = 1.5.dp.toPx(),
                        pathEffect = PathEffect.dashPathEffect(floatArrayOf(12f, 10f), 0f),
                    ),
                )
            }
            .semantics { contentDescription = label }
            .clickable(role = Role.Button, onClick = onClick),
    ) {
        Icon(
            Icons.Filled.Add,
            contentDescription = null,
            tint = Reelshelf.colors.fgSoft,
            modifier = Modifier.size(20.dp),
        )
    }
}

@Composable
private fun UnviewedDot(lightCloth: Boolean) {
    val dotColor = if (lightCloth) Color(0xFF1F6B45) else Color(0xFF97CCA8)
    Box(Modifier.size(5.dp).clip(CircleShape).background(dotColor))
}

/** Rotates content counter-clockwise 90 degrees and swaps measured width and height so ellipsis happens vertically. */
private fun Modifier.verticalRotated(): Modifier = layout { measurable, constraints ->
    val placeable = measurable.measure(
        constraints.copy(
            minWidth = constraints.minHeight,
            maxWidth = constraints.maxHeight,
            minHeight = constraints.minWidth,
            maxHeight = constraints.maxWidth,
        ),
    )
    layout(placeable.height, placeable.width) {
        placeable.placeWithLayer(
            x = (placeable.height - placeable.width) / 2,
            y = (placeable.width - placeable.height) / 2,
        ) {
            rotationZ = -90f
        }
    }
}
