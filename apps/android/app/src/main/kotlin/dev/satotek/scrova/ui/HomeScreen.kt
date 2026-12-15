package dev.satotek.scrova.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import dev.satotek.scrova.MainViewModel
import dev.satotek.scrova.R
import dev.satotek.scrova.account.ListenBrainzState
import dev.satotek.scrova.account.SignInState
import dev.satotek.scrova.playback.NowPlaying
import uniffi.scrova_core.PlaybackState

@Composable
fun HomeScreen(model: MainViewModel, onHistory: () -> Unit, onSettings: () -> Unit) {
    val nowPlaying by model.nowPlaying.collectAsState()
    val recent by model.recent.collectAsState()
    val signIn by model.signInState.collectAsState()
    val listenBrainz by model.listenBrainzState.collectAsState()
    val access by model.notificationAccess.collectAsState()
    val failed by model.failed.collectAsState()
    // The count the user waved away; the card returns once it changes.
    var dismissedFailed by rememberSaveable { mutableLongStateOf(0L) }

    // A fixed layout: this is the screen people glance at while listening, so
    // everything fits at once and the artwork gives way to the text instead of
    // pushing it off screen.
    Column(
        modifier = Modifier.fillMaxSize().padding(horizontal = 20.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        if (!access) {
            // Nothing can be shown until access is on, so the card is the screen.
            AccessCard()
            return@Column
        }
        // At most one notice, the most pressing first, so a bad moment never
        // stacks cards on top of the artwork. Signed out, nothing can be
        // retried anyway.
        if (signIn !is SignInState.SignedIn && listenBrainz !is ListenBrainzState.Connected) {
            TextButton(onClick = onSettings, contentPadding = PaddingValues(0.dp)) {
                Text(stringResource(R.string.home_sign_in_prompt))
            }
        } else if (failed > 0uL && failed.toLong() != dismissedFailed) {
            FailedNotice(
                count = failed.toLong(),
                onRetry = model::retryFailed,
                onSettings = onSettings,
                onDismiss = { dismissedFailed = failed.toLong() },
            )
        }
        val latest: (@Composable () -> Unit)? = recent.firstOrNull()?.let { record -> { LastScrobbled(record, onHistory) } }
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val playing = nowPlaying
            // Side by side when clearly wider than tall (landscape, tablets):
            // stacked, the square artwork would leave the text a sliver.
            val roomForLatest = maxHeight >= WIDE_LATEST_MIN_HEIGHT
            if (playing != null && maxWidth > maxHeight * 1.2f) {
                Row(
                    Modifier.fillMaxSize(),
                    horizontalArrangement = Arrangement.spacedBy(32.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Artwork(playing, Modifier.weight(1f, fill = false).aspectRatio(1f, matchHeightConstraintsFirst = true))
                    // The last scrobble follows the timeline in the same column,
                    // rather than stretching across the bottom under both.
                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(16.dp)) {
                        TrackDetails(playing)
                        playing.progress?.let { ScrobbleTimeline(it, playing.tint?.let(::Color) ?: MaterialTheme.colorScheme.primary) }
                        // A phone on its side has no height to spare; there the
                        // card would be cut off, and History is one tap away.
                        if (roomForLatest) {
                            latest?.let { Box(Modifier.padding(top = 8.dp)) { it() } }
                        }
                    }
                }
            } else {
                // Capped so a tablet in portrait does not get a cover larger
                // than the text it belongs to warrants.
                Column(
                    Modifier.fillMaxHeight().widthIn(max = 640.dp).align(Alignment.TopCenter),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    NowPlayingSection(playing, Modifier.weight(1f))
                    latest?.invoke()
                }
            }
        }
    }
}

private val WIDE_LATEST_MIN_HEIGHT = 320.dp

@Composable
@OptIn(androidx.compose.material3.ExperimentalMaterial3ExpressiveApi::class)
private fun NowPlayingSection(nowPlaying: NowPlaying?, modifier: Modifier = Modifier) {
    val accent = nowPlaying?.tint?.let(::Color) ?: MaterialTheme.colorScheme.primary
    Column(modifier, verticalArrangement = Arrangement.spacedBy(16.dp)) {
        if (nowPlaying == null) {
            // An empty full-width square would be the loudest thing on screen
            // while saying nothing.
            Cover(null, 88, cornerDp = 12)
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(stringResource(R.string.home_nothing_playing), style = MaterialTheme.typography.headlineSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                Text(
                    stringResource(R.string.home_nothing_playing_detail),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.outline,
                )
            }
            return@Column
        }
        // Only the artwork flexes: it takes the height the text and timeline
        // leave, staying square and never wider than the screen.
        Artwork(
            nowPlaying,
            Modifier.weight(1f, fill = false).align(Alignment.CenterHorizontally)
                .aspectRatio(1f, matchHeightConstraintsFirst = true),
        )
        TrackDetails(nowPlaying)
        nowPlaying.progress?.let { ScrobbleTimeline(it, accent) }
    }
}

@Composable
@OptIn(androidx.compose.material3.ExperimentalMaterial3ExpressiveApi::class)
private fun Artwork(nowPlaying: NowPlaying, modifier: Modifier) {
    val paused = nowPlaying.progress?.state == PlaybackState.PAUSED
    Box(
        modifier.clip(MaterialTheme.shapes.extraLargeIncreased)
            .background(MaterialTheme.colorScheme.surfaceVariant),
        contentAlignment = Alignment.Center,
    ) {
        val art = nowPlaying.artwork
        if (art != null) {
            Image(art.asImageBitmap(), contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
        } else {
            Icon(painterResource(R.drawable.ic_music_note), contentDescription = null, tint = MaterialTheme.colorScheme.outline, modifier = Modifier.size(48.dp))
        }
        // A dimmed cover reads as "paused" at a glance, without another label.
        if (paused) {
            Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.4f)))
            Icon(painterResource(R.drawable.ic_pause), contentDescription = stringResource(R.string.home_paused), tint = Color.White, modifier = Modifier.size(44.dp))
        }
    }
}

@Composable
private fun TrackDetails(nowPlaying: NowPlaying) {
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(nowPlaying.track.title, style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
        if (nowPlaying.track.artist.isNotEmpty()) {
            Text(nowPlaying.track.artist, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        nowPlaying.track.album?.takeIf { it.isNotEmpty() }?.let {
            Text(it, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.outline, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        // Several apps can play on Android, so say which one this is; set
        // apart from the album so the two are not read as one line of metadata.
        Text(
            nowPlaying.appLabel,
            style = MaterialTheme.typography.labelMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier
                .padding(top = 6.dp)
                .background(MaterialTheme.colorScheme.surfaceContainerHigh, RoundedCornerShape(50))
                .padding(horizontal = 10.dp, vertical = 4.dp),
        )
    }
}

@Composable
internal fun AccessCard() {
    val context = LocalContext.current
    Card(shape = MaterialTheme.shapes.large, colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh)) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(stringResource(R.string.access_title), style = MaterialTheme.typography.titleMedium)
            Text(
                stringResource(R.string.access_body),
                style = MaterialTheme.typography.bodyMedium,
            )
            Button(onClick = { openNotificationSettings(context) }) { Text(stringResource(R.string.access_open_settings)) }
            // Sideloaded apps hit Android's restricted settings: the switch is
            // greyed out until the user allows it from App info.
            Text(
                stringResource(R.string.restricted_settings_hint),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            TextButton(onClick = { openAppInfo(context) }) { Text(stringResource(R.string.action_open_app_info)) }
        }
    }
}

/**
 * Scrobbles Last.fm rejected do not go out on their own, so the glance screen
 * says so once. Retry is offered in place; the card itself leads to Settings,
 * where the reason is explained.
 */
@Composable
private fun FailedNotice(count: Long, onRetry: () -> Unit, onSettings: () -> Unit, onDismiss: () -> Unit) {
    Card(
        onClick = onSettings,
        shape = MaterialTheme.shapes.large,
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
    ) {
        Row(
            Modifier.fillMaxWidth().padding(start = 16.dp, top = 4.dp, end = 4.dp, bottom = 12.dp),
            verticalAlignment = Alignment.Top,
        ) {
            Column(Modifier.weight(1f).padding(top = 8.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    pluralStringResource(R.plurals.home_failed_title, count.toInt(), count),
                    style = MaterialTheme.typography.titleSmall,
                    color = MaterialTheme.colorScheme.error,
                )
                Text(
                    stringResource(R.string.home_failed_detail),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                FilledTonalButton(onClick = onRetry, modifier = Modifier.padding(top = 6.dp)) {
                    Text(stringResource(R.string.action_retry))
                }
            }
            IconButton(onClick = onDismiss) {
                Icon(
                    Icons.Default.Close,
                    contentDescription = stringResource(R.string.action_dismiss),
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}
