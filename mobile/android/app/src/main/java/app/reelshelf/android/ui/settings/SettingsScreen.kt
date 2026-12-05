package app.reelshelf.android.ui.settings

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import app.reelshelf.android.R
import app.reelshelf.android.data.LinkResult
import app.reelshelf.android.data.SessionState
import app.reelshelf.android.ui.common.LocalMessenger
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.android.ui.signin.ProviderStyles
import app.reelshelf.android.ui.theme.Reelshelf
import app.reelshelf.android.ui.theme.ReelshelfPalettes
import app.reelshelf.api.models.AccountPlanResponse
import app.reelshelf.api.models.DeviceSummary
import app.reelshelf.api.models.LinkedIdentity
import app.reelshelf.core.auth.AppAuthProblem
import app.reelshelf.core.auth.AuthProvider
import app.reelshelf.core.plan.PlanLimits
import app.reelshelf.core.plan.PlanUsage
import app.reelshelf.core.settings.ColorSchemeName
import app.reelshelf.core.settings.ThemeMode
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen() {
    val container = appContainer()
    val context = LocalContext.current
    val messenger = LocalMessenger.current
    val viewModel = viewModel { SettingsViewModel(container) }
    val state by viewModel.state.collectAsStateWithLifecycle()
    val session by container.session.state.collectAsStateWithLifecycle()
    val appearance by container.prefs.appearance.collectAsStateWithLifecycle()
    val user = (session as? SessionState.SignedIn)?.user
    var deleting by rememberSaveable { mutableStateOf(false) }

    val resources = LocalResources.current
    LaunchedEffect(viewModel) {
        viewModel.events.collect { event ->
            val text = when (event) {
                SettingsEvent.Saved -> resources.getString(R.string.saved)
                is SettingsEvent.UsernameFailed -> resources.getString(
                    when (event.status) {
                        409 -> R.string.username_taken
                        400 -> R.string.username_invalid
                        else -> R.string.username_save_failed
                    },
                )
                SettingsEvent.EmailFailed -> resources.getString(R.string.email_save_failed)
                SettingsEvent.ColorSchemeFailed -> resources.getString(R.string.settings_colour_scheme_failed)
                SettingsEvent.UnlinkFailed -> resources.getString(R.string.settings_unlink_failed)
                SettingsEvent.RemoveDeviceFailed -> resources.getString(R.string.settings_device_remove_failed)
                SettingsEvent.DeleteFailed -> resources.getString(R.string.delete_failed)
                is SettingsEvent.Link -> when (val result = event.result) {
                    is LinkResult.Linked -> resources.getString(
                        if (result.already) R.string.settings_link_already else R.string.settings_linked_done,
                        result.provider.displayName,
                    )
                    is LinkResult.Failed -> resources.getString(
                        when (result.problem) {
                            AppAuthProblem.ProviderAlreadyLinked -> R.string.settings_link_provider_already_linked
                            AppAuthProblem.LinkedToAnotherAccount -> R.string.settings_link_other_account
                            else -> R.string.settings_link_failed
                        },
                    )
                }
            }
            messenger.show(text)
        }
    }

    Scaffold(topBar = { TopAppBar(title = { Text(stringResource(R.string.settings_title)) }) }) { padding ->
        LazyColumn(
            contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 8.dp, bottom = 32.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
            modifier = Modifier.fillMaxSize().padding(padding),
        ) {
            if (user != null) {
                item {
                    SettingsCard(stringResource(R.string.settings_account)) {
                        SaveField(
                            label = stringResource(R.string.username_label),
                            initial = user.username,
                            enabled = user.canSetUsername,
                            saving = state.savingUsername,
                            onSave = viewModel::saveUsername,
                        )
                        SaveField(
                            label = stringResource(R.string.email_label),
                            initial = user.email.orEmpty(),
                            enabled = true,
                            saving = state.savingEmail,
                            onSave = viewModel::saveEmail,
                        )
                    }
                }
            }
            item {
                SettingsCard(stringResource(R.string.settings_appearance)) {
                    ThemeModePicker(appearance.mode, container.prefs::setThemeMode)
                    Text(stringResource(R.string.settings_colour_scheme), style = MaterialTheme.typography.labelLarge)
                    SchemePicker(appearance.scheme, Reelshelf.colors.isDark, viewModel::setColorScheme)
                }
            }
            item {
                SettingsCard(stringResource(R.string.settings_plan)) {
                    when (val plan = state.plan) {
                        Section.Loading -> LinearProgressIndicator(Modifier.fillMaxWidth())
                        Section.Failed -> Retry(stringResource(R.string.settings_plan_load_failed), viewModel::loadPlan)
                        is Section.Loaded -> PlanSummary(plan.value)
                    }
                }
            }
            item {
                SettingsCard(stringResource(R.string.settings_linked)) {
                    when (val identities = state.identities) {
                        Section.Loading -> LinearProgressIndicator(Modifier.fillMaxWidth())
                        Section.Failed -> Retry(stringResource(R.string.settings_linked_load_failed), viewModel::loadIdentities)
                        is Section.Loaded -> LinkedSignIns(
                            identities.value,
                            onUnlink = viewModel::unlink,
                            onLink = { viewModel.link(context, it) },
                        )
                    }
                }
            }
            item {
                SettingsCard(stringResource(R.string.settings_devices)) {
                    when (val devices = state.devices) {
                        Section.Loading -> LinearProgressIndicator(Modifier.fillMaxWidth())
                        Section.Failed -> Retry(stringResource(R.string.settings_devices_load_failed), viewModel::loadDevices)
                        is Section.Loaded -> Devices(devices.value, onRemove = viewModel::removeDevice)
                    }
                }
            }
            item {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = viewModel::signOut, modifier = Modifier.fillMaxWidth()) {
                        Text(stringResource(R.string.settings_sign_out))
                    }
                    TextButton(onClick = { deleting = true }, modifier = Modifier.fillMaxWidth()) {
                        Text(stringResource(R.string.settings_delete_account), color = MaterialTheme.colorScheme.error)
                    }
                }
            }
        }
    }

    if (deleting) {
        DeleteAccountDialog(
            working = state.deleting,
            onDismiss = { deleting = false },
            onConfirm = viewModel::deleteAccount,
        )
    }
}

@Composable
private fun SettingsCard(title: String, content: @Composable () -> Unit) {
    Surface(
        color = MaterialTheme.colorScheme.surfaceContainer,
        shape = MaterialTheme.shapes.medium,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
        modifier = Modifier.fillMaxWidth(),
    ) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text(title, style = MaterialTheme.typography.titleMedium)
            content()
        }
    }
}

@Composable
private fun Retry(message: String, onRetry: () -> Unit) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(message, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
        TextButton(onClick = onRetry) { Text(stringResource(R.string.action_try_again)) }
    }
}

@Composable
private fun SaveField(label: String, initial: String, enabled: Boolean, saving: Boolean, onSave: (String) -> Unit) {
    var value by rememberSaveable(initial) { mutableStateOf(initial) }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedTextField(
            value = value,
            onValueChange = { value = it },
            label = { Text(label) },
            singleLine = true,
            enabled = enabled,
            modifier = Modifier.weight(1f),
        )
        if (enabled && value.trim() != initial) {
            TextButton(onClick = { onSave(value) }, enabled = !saving && value.isNotBlank()) {
                Text(stringResource(R.string.action_save))
            }
        }
    }
}

@Composable
private fun ThemeModePicker(mode: ThemeMode, onPick: (ThemeMode) -> Unit) {
    val modes = ThemeMode.entries
    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
        modes.forEachIndexed { index, option ->
            SegmentedButton(
                selected = option == mode,
                onClick = { onPick(option) },
                shape = SegmentedButtonDefaults.itemShape(index, modes.size),
            ) {
                Text(
                    stringResource(
                        when (option) {
                            ThemeMode.System -> R.string.settings_theme_system
                            ThemeMode.Light -> R.string.settings_theme_light
                            ThemeMode.Dark -> R.string.settings_theme_dark
                        },
                    ),
                )
            }
        }
    }
}

@Composable
private fun SchemePicker(selected: ColorSchemeName, dark: Boolean, onPick: (ColorSchemeName) -> Unit) {
    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
        ColorSchemeName.entries.forEach { scheme ->
            val colors = ReelshelfPalettes.of(scheme, dark)
            val isSelected = scheme == selected
            Column(
                horizontalAlignment = Alignment.CenterHorizontally,
                modifier = Modifier
                    .weight(1f)
                    .clip(RoundedCornerShape(8.dp))
                    .clickable(role = Role.RadioButton) { onPick(scheme) }
                    .padding(vertical = 6.dp),
            ) {
                Box(
                    Modifier
                        .size(36.dp)
                        .border(if (isSelected) 2.dp else 1.dp, if (isSelected) MaterialTheme.colorScheme.secondary else MaterialTheme.colorScheme.outlineVariant, CircleShape)
                        .padding(4.dp)
                        .clip(CircleShape)
                        .background(colors.bg),
                ) {
                    Box(Modifier.size(14.dp).align(Alignment.Center).clip(CircleShape).background(colors.fill))
                }
                Text(
                    stringResource(scheme.label()),
                    style = MaterialTheme.typography.labelSmall,
                    fontWeight = if (isSelected) FontWeight.SemiBold else FontWeight.Normal,
                    maxLines = 1,
                    modifier = Modifier.padding(top = 4.dp),
                )
            }
        }
    }
}

private fun ColorSchemeName.label(): Int = when (this) {
    ColorSchemeName.Stacks -> R.string.scheme_stacks
    ColorSchemeName.Oxblood -> R.string.scheme_oxblood
    ColorSchemeName.Ink -> R.string.scheme_ink
    ColorSchemeName.Walnut -> R.string.scheme_walnut
    ColorSchemeName.Graphite -> R.string.scheme_graphite
}

/** Minutes used of the plan, and of its 30-day allowance. Read-only: plans are changed on the website. */
@Composable
private fun PlanSummary(plan: AccountPlanResponse) {
    val usage = PlanUsage.from(PlanLimits.from(plan))
    Text(stringResource(R.string.settings_plan_tier, plan.tier), style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.SemiBold)
    val fraction = usage.fraction
    if (usage.limitMinutes != null && fraction != null) {
        UsageBar(stringResource(R.string.settings_plan_minutes, usage.usedMinutes.toString(), usage.limitMinutes.toString()), fraction)
    } else {
        Text(stringResource(R.string.settings_plan_unlimited, usage.usedMinutes.toString()), style = MaterialTheme.typography.bodyMedium)
    }
    val windowFraction = usage.windowFraction
    if (usage.windowLimitMinutes != null && windowFraction != null) {
        UsageBar(
            stringResource(R.string.settings_plan_window, usage.windowUsedMinutes.toString(), usage.windowLimitMinutes.toString()),
            windowFraction,
        )
    }
}

@Composable
private fun UsageBar(label: String, fraction: Float) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(label, style = MaterialTheme.typography.bodyMedium)
        LinearProgressIndicator(
            progress = { fraction },
            color = if (fraction >= 1f) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.primary,
            trackColor = Reelshelf.colors.trackBg,
            modifier = Modifier.fillMaxWidth(),
        )
    }
}

@Composable
private fun LinkedSignIns(identities: List<LinkedIdentity>, onUnlink: (String) -> Unit, onLink: (AuthProvider) -> Unit) {
    val dark = Reelshelf.colors.isDark
    identities.forEach { identity ->
        val provider = AuthProvider.fromKey(identity.provider)
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            if (provider != null) {
                val style = ProviderStyles.of(provider, dark)
                Icon(painterResource(style.icon), contentDescription = null, modifier = Modifier.size(20.dp), tint = if (style.tintIcon) MaterialTheme.colorScheme.onSurface else androidx.compose.ui.graphics.Color.Unspecified)
            }
            Column(Modifier.weight(1f)) {
                Text(
                    stringResource(R.string.settings_linked_handle, provider?.displayName ?: identity.provider, identity.username),
                    style = MaterialTheme.typography.bodyMedium,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                if (identity.isPrimary) {
                    Text(stringResource(R.string.settings_linked_primary), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            TextButton(onClick = { onUnlink(identity.provider) }, enabled = identities.size > 1) {
                Text(stringResource(R.string.settings_unlink))
            }
        }
    }
    if (identities.size == 1) {
        Text(stringResource(R.string.settings_cant_unlink), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
    val linked = identities.mapNotNull { AuthProvider.fromKey(it.provider) }.toSet()
    val unlinked = AuthProvider.entries.filterNot { it in linked }
    if (unlinked.isNotEmpty()) {
        HorizontalDivider()
        unlinked.forEach { provider ->
            val style = ProviderStyles.of(provider, dark)
            OutlinedButton(onClick = { onLink(provider) }, modifier = Modifier.fillMaxWidth()) {
                Icon(painterResource(style.icon), contentDescription = null, modifier = Modifier.size(18.dp), tint = if (style.tintIcon) MaterialTheme.colorScheme.onSurface else androidx.compose.ui.graphics.Color.Unspecified)
                Text(stringResource(R.string.settings_link, provider.displayName), modifier = Modifier.padding(start = 8.dp))
            }
        }
    }
}

@Composable
private fun Devices(devices: List<DeviceSummary>, onRemove: (DeviceSummary) -> Unit) {
    val format = remember { DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM) }
    devices.forEach { device ->
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(device.name, style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f, fill = false))
                    if (device.isCurrent) {
                        Surface(shape = RoundedCornerShape(50), color = MaterialTheme.colorScheme.secondaryContainer) {
                            Text(
                                stringResource(R.string.settings_device_current),
                                style = MaterialTheme.typography.labelSmall,
                                modifier = Modifier.padding(horizontal = 8.dp, vertical = 2.dp),
                            )
                        }
                    }
                }
                Text(
                    stringResource(R.string.settings_device_last_used, device.lastUsedAt.toLocalDate().format(format)),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            TextButton(onClick = { onRemove(device) }) { Text(stringResource(R.string.settings_device_remove)) }
        }
    }
}

@Composable
private fun DeleteAccountDialog(working: Boolean, onDismiss: () -> Unit, onConfirm: (String) -> Unit) {
    val phrase = stringResource(R.string.delete_confirm_phrase)
    var typed by rememberSaveable { mutableStateOf("") }
    val matches = typed.trim().equals(phrase, ignoreCase = true)
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.delete_title)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.delete_intro))
                listOf(R.string.delete_clips, R.string.delete_collections, R.string.delete_paid_plan, R.string.delete_sign_ins).forEach {
                    Text("· ${stringResource(it)}", style = MaterialTheme.typography.bodyMedium)
                }
                OutlinedTextField(
                    value = typed,
                    onValueChange = { typed = it },
                    label = { Text(stringResource(R.string.delete_confirm_label, phrase)) },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )
            }
        },
        confirmButton = {
            Button(
                onClick = { onConfirm(typed) },
                enabled = matches && !working,
                colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error, contentColor = MaterialTheme.colorScheme.onError),
            ) {
                Text(stringResource(R.string.delete_submit))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.action_cancel)) } },
    )
}
