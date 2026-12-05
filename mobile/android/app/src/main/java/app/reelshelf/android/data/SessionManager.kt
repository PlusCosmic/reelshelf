package app.reelshelf.android.data

import app.reelshelf.api.models.CurrentUserResponse
import app.reelshelf.core.api.ApiFailure
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.ReelshelfApi
import app.reelshelf.core.api.SessionEvents
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.settings.ColorSchemeName
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

sealed interface SessionState {
    data object Loading : SessionState
    data object SignedOut : SessionState

    /** Signed in, but `/api/me` didn't load (offline, or the API is down). */
    data object Unreachable : SessionState

    /** Signed in, with a username or email still to give. */
    data class Onboarding(val user: CurrentUserResponse) : SessionState
    data class SignedIn(val user: CurrentUserResponse) : SessionState
}

/**
 * Who is signed in: the sealed token, the account `/api/me` describes, and what the API said about the session (a
 * 401 signs the app out; a 426 asks for an update).
 */
class SessionManager(
    private val api: () -> ReelshelfApi,
    private val tokens: TokenStore,
    private val prefs: AppPreferences,
    private val scope: CoroutineScope,
    private val onSignedOut: suspend () -> Unit,
) : SessionEvents {
    private val stateFlow = MutableStateFlow<SessionState>(SessionState.Loading)
    val state: StateFlow<SessionState> = stateFlow.asStateFlow()

    private val updateRequiredFlow = MutableStateFlow(false)
    val updateRequired: StateFlow<Boolean> = updateRequiredFlow.asStateFlow()

    val user: CurrentUserResponse?
        get() = when (val current = stateFlow.value) {
            is SessionState.SignedIn -> current.user
            is SessionState.Onboarding -> current.user
            else -> null
        }

    suspend fun refresh() {
        if (tokens.token() == null) {
            stateFlow.value = SessionState.SignedOut
            return
        }
        if (stateFlow.value !is SessionState.SignedIn) stateFlow.value = SessionState.Loading
        when (val result = apiCall { api().users.getMe() }) {
            is ApiResult.Success -> show(result.value)
            is ApiResult.Failure -> stateFlow.value = when {
                tokens.token() == null -> SessionState.SignedOut
                (result.failure as? ApiFailure.Http)?.status == 401 -> SessionState.SignedOut
                else -> SessionState.Unreachable
            }
        }
    }

    /** Shows [user], following the colour scheme the account picked on any device. */
    fun show(user: CurrentUserResponse) {
        prefs.setColorScheme(ColorSchemeName.fromKey(user.colorScheme))
        stateFlow.value = if (user.needsUsername || user.needsOnboarding) {
            SessionState.Onboarding(user)
        } else {
            SessionState.SignedIn(user)
        }
    }

    suspend fun signedIn(token: String) {
        tokens.save(token)
        refresh()
    }

    /** Signs out: revokes the app session (best effort), then forgets everything this account left on the phone. */
    suspend fun signOut(revoke: Boolean = true) {
        if (revoke && tokens.token() != null) {
            apiCall { api().appSessions.signOutCurrentAppSession() }
        }
        clearLocal()
    }

    private suspend fun clearLocal() {
        tokens.clear()
        prefs.clearAccount()
        onSignedOut()
        stateFlow.value = SessionState.SignedOut
    }

    override fun onUpgradeRequired() {
        updateRequiredFlow.value = true
    }

    override fun onSignedOut() {
        scope.launch { clearLocal() }
    }
}
