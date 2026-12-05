package app.reelshelf.android.ui.common

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import app.reelshelf.android.AppContainer
import app.reelshelf.android.R
import app.reelshelf.android.ReelshelfApplication
import app.reelshelf.android.ui.theme.EyebrowStyle

/** The app's services, from any composable. */
@Composable
fun appContainer(): AppContainer = (LocalContext.current.applicationContext as ReelshelfApplication).container

/** Room left under scrolling lists so the floating + never covers their last row. */
val FabClearance = 96.dp

@Composable
fun Eyebrow(text: String, modifier: Modifier = Modifier) {
    Text(
        text = text.uppercase(),
        style = EyebrowStyle,
        color = MaterialTheme.colorScheme.secondary,
        modifier = modifier,
    )
}

@Composable
fun LoadingState(modifier: Modifier = Modifier) {
    Box(modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        CircularProgressIndicator()
    }
}

/** A message in the middle of the screen, with an optional way forward. */
@Composable
fun MessageState(
    title: String,
    modifier: Modifier = Modifier,
    body: String? = null,
    action: String? = null,
    onAction: (() -> Unit)? = null,
) {
    Box(modifier.fillMaxSize().padding(32.dp), contentAlignment = Alignment.Center) {
        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text(title, style = MaterialTheme.typography.titleMedium, textAlign = TextAlign.Center)
            if (body != null) {
                Text(
                    body,
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    textAlign = TextAlign.Center,
                )
            }
            if (action != null && onAction != null) {
                OutlinedButton(onClick = onAction) { Text(action) }
            }
        }
    }
}

@Composable
fun LoadFailedState(message: String, onRetry: () -> Unit, modifier: Modifier = Modifier) {
    MessageState(title = message, modifier = modifier, action = stringResource(R.string.action_try_again), onAction = onRetry)
}
