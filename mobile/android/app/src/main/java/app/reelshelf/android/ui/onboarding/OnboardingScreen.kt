package app.reelshelf.android.ui.onboarding

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import app.reelshelf.android.R
import app.reelshelf.android.ui.common.Eyebrow
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.api.models.CurrentUserResponse
import app.reelshelf.api.models.SetEmailRequest
import app.reelshelf.api.models.SetUsernameRequest
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.api.status
import kotlinx.coroutines.launch

/** The first sign-in's steps: a username for accounts without one, then an email address. */
@Composable
fun OnboardingScreen(user: CurrentUserResponse) {
    if (user.needsUsername) {
        UsernameStep(user)
    } else {
        EmailStep(user)
    }
}

@Composable
private fun UsernameStep(user: CurrentUserResponse) {
    val container = appContainer()
    val scope = rememberCoroutineScope()
    var username by rememberSaveable { mutableStateOf(user.username) }
    var error by remember { mutableStateOf<Int?>(null) }
    var saving by remember { mutableStateOf(false) }

    fun submit() {
        if (!USERNAME.matches(username.trim())) {
            error = R.string.username_invalid
            return
        }
        saving = true
        scope.launch {
            val result = apiCall { container.api.users.setMyUsername(SetUsernameRequest(username.trim())) }
            error = when (result) {
                is ApiResult.Success -> null
                is ApiResult.Failure -> when (result.failure.status) {
                    409 -> R.string.username_taken
                    400 -> R.string.username_invalid
                    else -> R.string.username_save_failed
                }
            }
            if (result is ApiResult.Success) container.session.refresh()
            saving = false
        }
    }

    Step(
        eyebrow = stringResource(R.string.onboarding_username_eyebrow),
        title = stringResource(R.string.onboarding_username_title),
        copy = null,
    ) {
        OutlinedTextField(
            value = username,
            onValueChange = {
                username = it
                error = null
            },
            label = { Text(stringResource(R.string.username_label)) },
            singleLine = true,
            isError = error != null,
            supportingText = error?.let { { Text(stringResource(it)) } },
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
            modifier = Modifier.fillMaxWidth(),
        )
        Button(onClick = ::submit, enabled = !saving && username.isNotBlank(), modifier = Modifier.fillMaxWidth().height(48.dp)) {
            Text(stringResource(R.string.onboarding_username_submit))
        }
    }
}

@Composable
private fun EmailStep(user: CurrentUserResponse) {
    val container = appContainer()
    val scope = rememberCoroutineScope()
    var email by rememberSaveable { mutableStateOf(user.email ?: user.suggestedEmail.orEmpty()) }
    var failed by remember { mutableStateOf(false) }
    var saving by remember { mutableStateOf(false) }

    fun submit() {
        saving = true
        scope.launch {
            val result = apiCall { container.api.users.setMyEmail(SetEmailRequest(email.trim())) }
            failed = result is ApiResult.Failure
            if (result is ApiResult.Success) container.session.refresh()
            saving = false
        }
    }

    Step(
        eyebrow = stringResource(R.string.onboarding_email_eyebrow),
        title = stringResource(R.string.onboarding_email_title),
        copy = stringResource(R.string.onboarding_email_copy),
    ) {
        OutlinedTextField(
            value = email,
            onValueChange = {
                email = it
                failed = false
            },
            label = { Text(stringResource(R.string.email_label)) },
            singleLine = true,
            isError = failed,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Email, imeAction = ImeAction.Done),
            modifier = Modifier.fillMaxWidth(),
        )
        if (failed) {
            Text(stringResource(R.string.email_save_failed), color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodyMedium)
        }
        Button(onClick = ::submit, enabled = !saving && email.contains('@'), modifier = Modifier.fillMaxWidth().height(48.dp)) {
            Text(stringResource(R.string.onboarding_email_submit))
        }
    }
}

@Composable
private fun Step(eyebrow: String, title: String, copy: String?, content: @Composable () -> Unit) {
    Box(Modifier.fillMaxSize().safeDrawingPadding(), contentAlignment = Alignment.Center) {
        Column(
            modifier = Modifier.widthIn(max = 420.dp).fillMaxWidth().verticalScroll(rememberScrollState()).padding(24.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            Eyebrow(eyebrow)
            Text(title, style = MaterialTheme.typography.displaySmall)
            if (copy != null) {
                Text(copy, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            content()
        }
    }
}

/** The API's username rule (`Usernames`): 2 to 32 letters, numbers, underscores or full stops. */
private val USERNAME = Regex("^[A-Za-z0-9_.]{2,32}$")
