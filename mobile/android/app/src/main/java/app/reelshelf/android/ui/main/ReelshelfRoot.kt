package app.reelshelf.android.ui.main

import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.reelshelf.android.AppContainer
import app.reelshelf.android.R
import app.reelshelf.android.data.SessionState
import app.reelshelf.android.ui.common.LoadFailedState
import app.reelshelf.android.ui.common.LoadingState
import app.reelshelf.android.ui.onboarding.OnboardingScreen
import app.reelshelf.android.ui.player.SharedClipScreen
import app.reelshelf.android.ui.signin.SignInScreen
import app.reelshelf.android.ui.theme.ReelshelfTheme
import kotlinx.coroutines.launch

/** What the app shows: an update prompt, a share link, sign-in, onboarding, or the library. */
@Composable
fun ReelshelfRoot(container: AppContainer) {
    val appearance by container.prefs.appearance.collectAsStateWithLifecycle()
    ReelshelfTheme(appearance) {
        val updateRequired by container.session.updateRequired.collectAsStateWithLifecycle()
        val state by container.session.state.collectAsStateWithLifecycle()
        val sharedLink by container.sharedLink.collectAsStateWithLifecycle()
        val scope = rememberCoroutineScope()
        Surface(color = MaterialTheme.colorScheme.background, modifier = Modifier.fillMaxSize()) {
            val token = sharedLink
            when {
                updateRequired -> UpdateRequiredScreen()
                token != null -> SharedClipScreen(token = token, onClose = { container.sharedLink.value = null })
                else -> when (val current = state) {
                    SessionState.Loading -> LoadingState()
                    SessionState.SignedOut -> SignInScreen()
                    SessionState.Unreachable -> LoadFailedState(
                        message = stringResource(R.string.shelf_load_failed),
                        onRetry = { scope.launch { container.session.refresh() } },
                    )
                    is SessionState.Onboarding -> OnboardingScreen(current.user)
                    is SessionState.SignedIn -> MainScaffold()
                }
            }
        }
    }
}
