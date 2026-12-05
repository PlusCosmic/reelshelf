package app.reelshelf.android.ui.main

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.FloatingActionButton
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.rememberVectorPainter
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties
import androidx.navigation.NavDestination
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.NavGraph.Companion.findStartDestination
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.dialog
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import app.reelshelf.android.R
import app.reelshelf.android.ui.bin.BinScreen
import app.reelshelf.android.ui.book.BookScreen
import app.reelshelf.android.ui.common.LocalMessenger
import app.reelshelf.android.ui.common.Messenger
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.android.ui.player.PlayerScreen
import app.reelshelf.android.ui.settings.SettingsScreen
import app.reelshelf.android.ui.shelf.ShelfScreen
import app.reelshelf.android.ui.upload.UploadRequest
import app.reelshelf.android.ui.upload.UploadScreen

/** Most clips the photo picker hands over at once. */
private const val MAX_PICKED = 50

/** The signed-in app: Shelf, Bin and Settings, the floating + that adds clips, and the player. */
@Composable
fun MainScaffold() {
    val container = appContainer()
    val nav = rememberNavController()
    val entry by nav.currentBackStackEntryAsState()
    val destination = entry?.destination
    val snackbar = remember { SnackbarHostState() }
    val scope = rememberCoroutineScope()
    val messenger = remember(snackbar, scope) { Messenger(snackbar, scope) }

    val onPlayer = destination?.hasRoute<PlayerRoute>() == true
    val onBook = destination?.hasRoute<BookRoute>() == true
    val bookId = entry?.takeIf { onBook }?.toRoute<BookRoute>()?.id
    val showFab = destination?.hasRoute<ShelfRoute>() == true || onBook

    var preferredBook by rememberSaveable { mutableStateOf<String?>(null) }
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(MAX_PICKED)) { uris: List<Uri> ->
        if (uris.isNotEmpty()) nav.navigate(UploadRoute(uris.map(Uri::toString), preferredBook))
    }
    val queuedMessage = stringResource(R.string.upload_queued)

    CompositionLocalProvider(LocalMessenger provides messenger) {
        Scaffold(
            contentWindowInsets = WindowInsets(0),
            snackbarHost = { SnackbarHost(snackbar) },
            bottomBar = { if (!onPlayer) BottomBar(destination, onSelect = { nav.navigateToTab(it) }) },
            floatingActionButton = {
                if (showFab) {
                    FloatingActionButton(
                        onClick = {
                            // In a book, its game; on the shelf, the book picked last time.
                            preferredBook = bookId ?: container.prefs.lastBookId
                            picker.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.VideoOnly))
                        },
                        shape = RoundedCornerShape(16.dp),
                        containerColor = MaterialTheme.colorScheme.primary,
                        contentColor = MaterialTheme.colorScheme.onPrimary,
                        modifier = Modifier.size(56.dp),
                    ) {
                        Icon(Icons.Filled.Add, contentDescription = stringResource(R.string.add_clips))
                    }
                }
            },
        ) { padding ->
            NavHost(
                navController = nav,
                startDestination = ShelfRoute,
                modifier = Modifier.padding(padding).consumeWindowInsets(padding),
            ) {
                composable<ShelfRoute> {
                    ShelfScreen(
                        onOpenBook = { nav.navigate(BookRoute(it)) },
                        onOpenAllClips = { nav.navigate(BookRoute(null)) },
                        onOpenClip = { nav.navigate(PlayerRoute(it)) },
                    )
                }
                composable<BookRoute> { backStack ->
                    BookScreen(
                        bookId = backStack.toRoute<BookRoute>().id,
                        onBack = { nav.popBackStack() },
                        onOpenClip = { nav.navigate(PlayerRoute(it)) },
                    )
                }
                composable<BinRoute> { BinScreen() }
                composable<SettingsRoute> { SettingsScreen() }
                composable<PlayerRoute> { backStack ->
                    PlayerScreen(clipId = backStack.toRoute<PlayerRoute>().clipId, onBack = { nav.popBackStack() })
                }
                dialog<UploadRoute>(dialogProperties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) { backStack ->
                    val route = backStack.toRoute<UploadRoute>()
                    UploadScreen(
                        request = UploadRequest(route.uris.map(Uri::parse), route.bookId),
                        onDismiss = { nav.popBackStack() },
                        onQueued = {
                            nav.popBackStack()
                            messenger.show(queuedMessage)
                        },
                    )
                }
            }
        }
    }
}

private enum class Tab { Shelf, Bin, Settings }

@Composable
private fun BottomBar(destination: NavDestination?, onSelect: (Tab) -> Unit) {
    val current = when {
        destination?.hasRoute<BinRoute>() == true -> Tab.Bin
        destination?.hasRoute<SettingsRoute>() == true -> Tab.Settings
        else -> Tab.Shelf
    }
    NavigationBar {
        Tab.entries.forEach { tab ->
            val (label, icon) = when (tab) {
                Tab.Shelf -> R.string.nav_shelf to painterResource(R.drawable.ic_shelf)
                Tab.Bin -> R.string.nav_bin to rememberVectorPainter(Icons.Filled.Delete)
                Tab.Settings -> R.string.nav_settings to rememberVectorPainter(Icons.Filled.Settings)
            }
            NavigationBarItem(
                selected = tab == current,
                onClick = { onSelect(tab) },
                icon = { Icon(icon, contentDescription = null) },
                label = { Text(stringResource(label)) },
            )
        }
    }
}

private fun androidx.navigation.NavHostController.navigateToTab(tab: Tab) {
    val route: Any = when (tab) {
        Tab.Shelf -> ShelfRoute
        Tab.Bin -> BinRoute
        Tab.Settings -> SettingsRoute
    }
    navigate(route) {
        popUpTo(graph.findStartDestination().id) { saveState = true }
        launchSingleTop = true
        restoreState = true
    }
}
