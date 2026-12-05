package app.reelshelf.android.ui.main

import kotlinx.serialization.Serializable

@Serializable
data object ShelfRoute

@Serializable
data class BookRoute(val id: String? = null)

@Serializable
data object BinRoute

@Serializable
data object SettingsRoute

@Serializable
data class PlayerRoute(val clipId: String)

/** The upload sheet, over whatever was open, for the picked videos (as `content://` strings). */
@Serializable
data class UploadRoute(val uris: List<String>, val bookId: String?)
