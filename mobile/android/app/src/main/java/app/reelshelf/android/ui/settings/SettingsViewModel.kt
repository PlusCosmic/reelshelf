package app.reelshelf.android.ui.settings

import android.content.Context
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.reelshelf.android.AppContainer
import app.reelshelf.android.data.LinkResult
import app.reelshelf.api.models.AccountPlanResponse
import app.reelshelf.api.models.DeleteAccountRequest
import app.reelshelf.api.models.DeviceSummary
import app.reelshelf.api.models.LinkedIdentity
import app.reelshelf.api.models.SetColorSchemeRequest
import app.reelshelf.api.models.SetEmailRequest
import app.reelshelf.api.models.SetUsernameRequest
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.apiCall
import app.reelshelf.core.api.status
import app.reelshelf.core.auth.AuthIntent
import app.reelshelf.core.auth.AuthProvider
import app.reelshelf.core.settings.ColorSchemeName
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/** One part of Settings that loads on its own: still loading, loaded, or didn't load. */
sealed interface Section<out T> {
    data object Loading : Section<Nothing>
    data object Failed : Section<Nothing>
    data class Loaded<T>(val value: T) : Section<T>
}

data class SettingsState(
    val plan: Section<AccountPlanResponse> = Section.Loading,
    val identities: Section<List<LinkedIdentity>> = Section.Loading,
    val devices: Section<List<DeviceSummary>> = Section.Loading,
    val savingUsername: Boolean = false,
    val savingEmail: Boolean = false,
    val deleting: Boolean = false,
)

sealed interface SettingsEvent {
    data object Saved : SettingsEvent
    data class UsernameFailed(val status: Int?) : SettingsEvent
    data object EmailFailed : SettingsEvent
    data object ColorSchemeFailed : SettingsEvent
    data object UnlinkFailed : SettingsEvent
    data object RemoveDeviceFailed : SettingsEvent
    data object DeleteFailed : SettingsEvent
    data class Link(val result: LinkResult) : SettingsEvent
}

class SettingsViewModel(private val container: AppContainer) : ViewModel() {
    private val stateFlow = MutableStateFlow(SettingsState())
    val state: StateFlow<SettingsState> = stateFlow.asStateFlow()
    private val eventFlow = MutableSharedFlow<SettingsEvent>(extraBufferCapacity = 4)
    val events: SharedFlow<SettingsEvent> = eventFlow.asSharedFlow()

    init {
        loadAll()
        viewModelScope.launch {
            container.signIn.links.collect { result ->
                eventFlow.emit(SettingsEvent.Link(result))
                loadIdentities()
            }
        }
    }

    fun loadAll() {
        loadPlan()
        loadIdentities()
        loadDevices()
    }

    fun loadPlan() = load({ copy(plan = it) }) { container.api.users.getMyPlan() }
    fun loadIdentities() = load({ copy(identities = it) }) { container.api.users.getMyLinkedIdentities() }
    fun loadDevices() = load({ copy(devices = it) }) { container.api.devices.getMyDevices() }

    private fun <T> load(set: SettingsState.(Section<T>) -> SettingsState, call: () -> T) {
        viewModelScope.launch {
            val result = apiCall(block = call)
            stateFlow.update { state ->
                state.set(if (result is ApiResult.Success) Section.Loaded(result.value) else Section.Failed)
            }
        }
    }

    fun saveUsername(username: String) {
        stateFlow.update { it.copy(savingUsername = true) }
        viewModelScope.launch {
            val result = apiCall { container.api.users.setMyUsername(SetUsernameRequest(username.trim())) }
            stateFlow.update { it.copy(savingUsername = false) }
            if (result is ApiResult.Success) {
                container.session.refresh()
                eventFlow.emit(SettingsEvent.Saved)
            } else {
                eventFlow.emit(SettingsEvent.UsernameFailed((result as ApiResult.Failure).failure.status))
            }
        }
    }

    fun saveEmail(email: String) {
        stateFlow.update { it.copy(savingEmail = true) }
        viewModelScope.launch {
            val result = apiCall { container.api.users.setMyEmail(SetEmailRequest(email.trim())) }
            stateFlow.update { it.copy(savingEmail = false) }
            if (result is ApiResult.Success) {
                container.session.refresh()
                eventFlow.emit(SettingsEvent.Saved)
            } else {
                eventFlow.emit(SettingsEvent.EmailFailed)
            }
        }
    }

    /** Applies the scheme straight away and saves it to the account, putting the old one back if that fails. */
    fun setColorScheme(scheme: ColorSchemeName) {
        val previous = container.prefs.appearance.value.scheme
        if (scheme == previous) return
        container.prefs.setColorScheme(scheme)
        viewModelScope.launch {
            if (apiCall { container.api.users.setMyColorScheme(SetColorSchemeRequest(scheme.key)) } is ApiResult.Failure) {
                container.prefs.setColorScheme(previous)
                eventFlow.emit(SettingsEvent.ColorSchemeFailed)
            }
        }
    }

    fun link(activity: Context, provider: AuthProvider) = container.signIn.start(activity, provider, AuthIntent.Link)

    fun unlink(provider: String) {
        viewModelScope.launch {
            if (apiCall { container.api.users.unlinkMyIdentity(provider) } is ApiResult.Success) {
                loadIdentities()
            } else {
                eventFlow.emit(SettingsEvent.UnlinkFailed)
            }
        }
    }

    fun removeDevice(device: DeviceSummary) {
        viewModelScope.launch {
            if (apiCall { container.api.devices.removeMyDevice(device.id) } is ApiResult.Success) {
                // Removing this phone is signing it out.
                if (device.isCurrent) container.session.signOut(revoke = false) else loadDevices()
            } else {
                eventFlow.emit(SettingsEvent.RemoveDeviceFailed)
            }
        }
    }

    fun signOut() {
        container.scope.launch { container.session.signOut() }
    }

    fun deleteAccount(confirmation: String) {
        stateFlow.update { it.copy(deleting = true) }
        viewModelScope.launch {
            when (apiCall { container.api.users.deleteMyAccount(DeleteAccountRequest(confirmation.trim())) }) {
                is ApiResult.Success -> container.session.signOut(revoke = false)
                is ApiResult.Failure -> {
                    stateFlow.update { it.copy(deleting = false) }
                    eventFlow.emit(SettingsEvent.DeleteFailed)
                }
            }
        }
    }
}
