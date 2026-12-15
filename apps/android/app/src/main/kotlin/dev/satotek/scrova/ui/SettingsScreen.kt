@file:OptIn(androidx.compose.material3.ExperimentalMaterial3ExpressiveApi::class)

package dev.satotek.scrova.ui

import android.app.Activity
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ButtonGroup
import androidx.compose.material3.ButtonGroupDefaults
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.ListItem
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.LoadingIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.Alignment
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import dev.satotek.scrova.MainViewModel
import dev.satotek.scrova.R
import dev.satotek.scrova.account.ListenBrainzConnectError
import dev.satotek.scrova.account.ListenBrainzNotice
import dev.satotek.scrova.account.ListenBrainzState
import dev.satotek.scrova.account.SignInState
import dev.satotek.scrova.settings.ScrobbleTiming

@Composable
fun SettingsScreen(model: MainViewModel, onAbout: () -> Unit) {
    val state by model.signInState.collectAsState()
    val notice by model.signInNotice.collectAsState()
    val listenBrainz by model.listenBrainzState.collectAsState()
    val listenBrainzError by model.listenBrainzConnectError.collectAsState()
    val listenBrainzNotice by model.listenBrainzNotice.collectAsState()
    val listenBrainzConnected = listenBrainz is ListenBrainzState.Connected
    val pending by model.pending.collectAsState()
    val failed by model.failed.collectAsState()
    val recent by model.recent.collectAsState()
    val access by model.notificationAccess.collectAsState()
    val rules by model.scrobbleRules.collectAsState()
    var confirmSignOut by rememberSaveable { mutableStateOf(false) }
    // Not rememberSaveable: the token is a secret and should not land in saved state.
    var listenBrainzToken by remember { mutableStateOf("") }
    LaunchedEffect(listenBrainzConnected) { if (listenBrainzConnected) listenBrainzToken = "" }
    val context = LocalContext.current
    val activity = context as Activity
    LazyColumn(contentPadding = PaddingValues(20.dp), verticalArrangement = Arrangement.spacedBy(24.dp)) {
        item {
            SettingsSection(stringResource(R.string.settings_section_lastfm)) {
                when (val current = state) {
                    SignInState.SignedOut -> {
                        Button(onClick = { model.signIn(activity) }, enabled = model.hasLastfmCredentials) { Text(stringResource(R.string.settings_sign_in)) }
                        if (!model.hasLastfmCredentials) {
                            Text(stringResource(R.string.settings_no_api_key), style = MaterialTheme.typography.bodyMedium)
                        }
                    }
                    is SignInState.AwaitingApproval -> {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            LoadingIndicator(Modifier.size(40.dp))
                            Text(stringResource(R.string.settings_approve), modifier = Modifier.weight(1f))
                        }
                        // ButtonGroup's item builder is not composable, so labels resolve here.
                        val reopen = stringResource(R.string.settings_reopen_approval)
                        val cancel = stringResource(R.string.action_cancel)
                        ButtonGroup(overflowIndicator = { ButtonGroupDefaults.OverflowIndicator(it) }) {
                            clickableItem(onClick = { model.reopenApproval(activity) }, label = reopen)
                            clickableItem(onClick = model::cancelSignIn, label = cancel)
                        }
                    }
                    is SignInState.SignedIn -> {
                        SettingsLink(current.username, stringResource(R.string.settings_open_profile)) { openExternal(context, lastfmProfileUrl(current.username)) }
                        TextButton(onClick = { confirmSignOut = true }, colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error)) { Text(stringResource(R.string.settings_sign_out)) }
                    }
                }
            }
        }
        item {
            SettingsSection(stringResource(R.string.settings_section_listenbrainz)) {
                if (listenBrainzNotice == ListenBrainzNotice.TokenRejected) {
                    Text(
                        stringResource(R.string.listenbrainz_notice_rejected),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
                when (val current = listenBrainz) {
                    is ListenBrainzState.Connected -> {
                        Text(stringResource(R.string.settings_listenbrainz_connected_as, current.username), style = MaterialTheme.typography.bodyLarge)
                        TextButton(
                            onClick = model::disconnectListenBrainz,
                            colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                        ) { Text(stringResource(R.string.settings_listenbrainz_disconnect)) }
                    }
                    ListenBrainzState.Disconnected, ListenBrainzState.Connecting -> {
                        val connecting = current is ListenBrainzState.Connecting
                        Text(stringResource(R.string.settings_listenbrainz_body), style = MaterialTheme.typography.bodyMedium)
                        FilledTonalButton(onClick = { openExternal(context, LISTENBRAINZ_SETTINGS_URL) }) {
                            Text(stringResource(R.string.settings_listenbrainz_get_token))
                        }
                        OutlinedTextField(
                            value = listenBrainzToken,
                            onValueChange = {
                                listenBrainzToken = it
                                model.clearListenBrainzConnectError()
                            },
                            label = { Text(stringResource(R.string.settings_listenbrainz_token_label)) },
                            singleLine = true,
                            enabled = !connecting,
                            visualTransformation = PasswordVisualTransformation(),
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                            modifier = Modifier.fillMaxWidth(),
                        )
                        listenBrainzError?.let { error ->
                            Text(
                                stringResource(
                                    when (error) {
                                        ListenBrainzConnectError.InvalidToken -> R.string.settings_listenbrainz_invalid_token
                                        ListenBrainzConnectError.Unreachable -> R.string.settings_listenbrainz_unreachable
                                    },
                                ),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.error,
                            )
                        }
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                            Button(onClick = { model.connectListenBrainz(listenBrainzToken) }, enabled = !connecting) {
                                Text(stringResource(R.string.settings_listenbrainz_connect))
                            }
                            if (connecting) LoadingIndicator(Modifier.size(40.dp))
                        }
                    }
                }
            }
        }
        item {
            SettingsSection(stringResource(R.string.settings_section_sending)) {
                Text(stringResource(R.string.settings_waiting, pending.toLong()), style = MaterialTheme.typography.bodyLarge)
                FilledTonalButton(onClick = model::sendNow, enabled = pending > 0uL && (state is SignInState.SignedIn || listenBrainzConnected)) { Text(stringResource(R.string.action_send_now)) }
                // Only while there is something to explain, so a healthy queue
                // keeps the section to its plain rows.
                if (failed > 0uL) {
                    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Text(stringResource(R.string.settings_failed, failed.toLong()), style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.error)
                        Text(stringResource(R.string.settings_failed_detail), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                    // Retrying only re-queues; it is safe while signed out and
                    // sends once an account is back.
                    FilledTonalButton(onClick = model::retryFailed) { Text(stringResource(R.string.settings_retry_failed)) }
                }
                (notice ?: recent.firstNotNullOfOrNull { it.lastError })?.let {
                    Text(it, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.error)
                }
            }
        }
        item {
            SettingsSection(stringResource(R.string.settings_section_scrobble_timing)) {
                Text(stringResource(R.string.settings_scrobble_after), style = MaterialTheme.typography.bodyLarge)
                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    ScrobbleTiming.percentChoices.forEach { percent ->
                        val selected = rules.percent.toInt() == percent
                        Row(
                            modifier = Modifier.fillMaxWidth().selectable(
                                selected = selected,
                                role = Role.RadioButton,
                                onClick = { model.setScrobbleTiming(percent, rules.capAtFourMinutes) },
                            ),
                            horizontalArrangement = Arrangement.spacedBy(12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            RadioButton(selected = selected, onClick = null)
                            Text(
                                stringResource(
                                    if (percent == ScrobbleTiming.MIN_PERCENT) {
                                        R.string.settings_scrobble_percent_default
                                    } else {
                                        R.string.settings_scrobble_percent_of_track
                                    },
                                    percent,
                                ),
                            )
                        }
                    }
                }
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text(stringResource(R.string.settings_scrobble_cap), modifier = Modifier.weight(1f))
                    Switch(
                        checked = rules.capAtFourMinutes,
                        onCheckedChange = { model.setScrobbleTiming(rules.percent.toInt(), it) },
                    )
                }
                Text(
                    stringResource(R.string.settings_scrobble_timing_footer),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
        item {
            SettingsSection(stringResource(R.string.settings_section_permissions)) {
                Text(stringResource(if (access) R.string.settings_access_on else R.string.settings_access_off), style = MaterialTheme.typography.bodyLarge)
                FilledTonalButton(onClick = { openNotificationSettings(context) }) { Text(stringResource(R.string.settings_open_settings)) }
                if (!access) {
                    Text(stringResource(R.string.restricted_settings_hint), style = MaterialTheme.typography.bodyMedium)
                    TextButton(onClick = { openAppInfo(context) }) { Text(stringResource(R.string.action_open_app_info)) }
                }
            }
        }
        item { SettingsSection(stringResource(R.string.settings_section_about)) { SettingsLink(stringResource(R.string.title_about), onClick = onAbout) } }
    }
    if (confirmSignOut) {
        AlertDialog(
            onDismissRequest = { confirmSignOut = false },
            title = { Text(stringResource(R.string.settings_sign_out_title)) },
            text = { Text(stringResource(R.string.settings_sign_out_body)) },
            confirmButton = {
                TextButton(onClick = { confirmSignOut = false; model.signOut() }, colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error)) { Text(stringResource(R.string.settings_sign_out)) }
            },
            dismissButton = { TextButton(onClick = { confirmSignOut = false }) { Text(stringResource(R.string.action_cancel)) } },
        )
    }
}

@Composable
internal fun SettingsSection(title: String, content: @Composable ColumnScope.() -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Text(title, style = MaterialTheme.typography.titleMedium)
        Surface(shape = MaterialTheme.shapes.large, color = MaterialTheme.colorScheme.surfaceContainer) {
            Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp), content = content)
        }
    }
}

@Composable
internal fun SettingsLink(title: String, supporting: String? = null, onClick: () -> Unit) {
    ListItem(
        onClick = onClick,
        supportingContent = supporting?.let { { Text(it) } },
        colors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.surfaceContainer),
    ) { Text(title) }
}
