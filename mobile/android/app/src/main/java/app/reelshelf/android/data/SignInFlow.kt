package app.reelshelf.android.data

import android.content.Context
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.net.toUri
import app.reelshelf.android.ui.common.openInCustomTab
import app.reelshelf.api.models.AppLinkRequest
import app.reelshelf.api.models.AppSessionRequest
import app.reelshelf.core.api.ApiFailure
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.ReelshelfApi
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.auth.AppAuthProblem
import app.reelshelf.core.auth.AppSignIn
import app.reelshelf.core.auth.AuthCallback
import app.reelshelf.core.auth.AuthIntent
import app.reelshelf.core.auth.AuthProvider
import app.reelshelf.core.auth.CallbackError
import app.reelshelf.core.auth.Pkce
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.net.URI
import java.net.URISyntaxException

/** Why a sign-in didn't finish, as the sign-in screen says it. */
enum class SignInProblem { Failed, Suspended, AccountDeleted, Unavailable, NoBrowser }

/** What linking another sign-in from Settings came to. */
sealed interface LinkResult {
    data class Linked(val provider: AuthProvider, val already: Boolean) : LinkResult
    data class Failed(val problem: AppAuthProblem) : LinkResult
}

/**
 * The browser sign-in with PKCE: a Custom Tab opens `/auth/{provider}/login?client=android…`, and the verified App
 * Link `/auth/app/callback` brings back a one-time code that only this sign-in's verifier can redeem.
 */
class SignInFlow(
    private val context: Context,
    private val origin: String,
    private val api: ReelshelfApi,
    private val session: SessionManager,
    private val prefs: AppPreferences,
    private val scope: CoroutineScope,
) {
    private val busyFlow = MutableStateFlow(false)
    val busy: StateFlow<Boolean> = busyFlow.asStateFlow()

    private val problemFlow = MutableStateFlow<SignInProblem?>(null)
    val problem: StateFlow<SignInProblem?> = problemFlow.asStateFlow()

    private val linkResults = MutableSharedFlow<LinkResult>(extraBufferCapacity = 1)
    val links: SharedFlow<LinkResult> = linkResults.asSharedFlow()

    fun start(activity: Context, provider: AuthProvider, intent: AuthIntent) {
        val pkce = Pkce.create()
        prefs.savePendingSignIn(pkce.verifier, provider, intent)
        problemFlow.value = null
        val url = AppSignIn.loginUrl(origin, provider, pkce.challenge, intent)
        if (!openInCustomTab(activity, url.toUri())) {
            prefs.takePendingSignIn()
            problemFlow.value = SignInProblem.NoBrowser
        }
    }

    /** Handles [uri] if it is the sign-in callback; false for any other link. */
    fun handle(uri: Uri): Boolean {
        val parsed = try {
            URI(uri.toString())
        } catch (error: URISyntaxException) {
            return false
        }
        if (!AppSignIn.isCallback(parsed, origin)) return false
        scope.launch { complete(AppSignIn.parseCallback(parsed)) }
        return true
    }

    fun clearProblem() {
        problemFlow.value = null
    }

    private suspend fun complete(callback: AuthCallback) {
        val pending = prefs.takePendingSignIn()
        when (callback) {
            is AuthCallback.Failed -> problemFlow.value = when (callback.error) {
                CallbackError.Suspended -> SignInProblem.Suspended
                CallbackError.AccountDeleted -> SignInProblem.AccountDeleted
                CallbackError.ProviderFailed, CallbackError.Unknown -> SignInProblem.Failed
            }
            is AuthCallback.Code -> {
                if (pending == null) {
                    problemFlow.value = SignInProblem.Failed
                    return
                }
                val provider = AuthProvider.fromKey(pending.provider) ?: AuthProvider.Discord
                busyFlow.value = true
                try {
                    if (callback.intent == AuthIntent.Link) {
                        link(callback.code, pending.verifier, provider)
                    } else {
                        login(callback.code, pending.verifier, provider)
                    }
                } finally {
                    busyFlow.value = false
                }
            }
        }
    }

    private suspend fun login(code: String, verifier: String, provider: AuthProvider) {
        val request = AppSessionRequest(code = code, codeVerifier = verifier, deviceName = deviceName())
        when (val result = apiCall { api.appSessions.createAppSession(request) }) {
            is ApiResult.Success -> {
                prefs.lastProvider = provider
                problemFlow.value = null
                session.signedIn(result.value.token)
            }
            is ApiResult.Failure -> problemFlow.value = when ((result.failure as? ApiFailure.Http)?.appAuthProblem) {
                AppAuthProblem.MobileAppUnavailable -> SignInProblem.Unavailable
                AppAuthProblem.AccountSuspended -> SignInProblem.Suspended
                AppAuthProblem.AccountDeleted -> SignInProblem.AccountDeleted
                else -> SignInProblem.Failed
            }
        }
    }

    private suspend fun link(code: String, verifier: String, provider: AuthProvider) {
        val result = apiCall { api.appSessions.linkAppIdentity(AppLinkRequest(code = code, codeVerifier = verifier)) }
        linkResults.emit(
            when (result) {
                is ApiResult.Success -> LinkResult.Linked(
                    AuthProvider.fromKey(result.value.provider) ?: provider,
                    already = result.value.outcome == "already_linked",
                )
                is ApiResult.Failure -> LinkResult.Failed(
                    (result.failure as? ApiFailure.Http)?.appAuthProblem ?: AppAuthProblem.Unknown,
                )
            },
        )
    }

    /** The phone's name as its owner set it, else its maker and model, as Settings → Devices shows it. */
    private fun deviceName(): String =
        Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME)?.takeIf { it.isNotBlank() }
            ?: listOf(Build.MANUFACTURER.replaceFirstChar { it.uppercase() }, Build.MODEL).joinToString(" ")
}
