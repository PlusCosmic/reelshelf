package app.reelshelf.android.ui.signin

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withLink
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.net.toUri
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.reelshelf.android.R
import app.reelshelf.android.data.SignInProblem
import app.reelshelf.android.ui.common.Eyebrow
import app.reelshelf.android.ui.common.appContainer
import app.reelshelf.android.ui.common.openInCustomTab
import app.reelshelf.android.ui.theme.Reelshelf
import app.reelshelf.core.auth.AuthIntent
import app.reelshelf.core.auth.AuthProvider

private val ButtonHeight = 44.dp
private val ButtonGap = 8.dp
private val ButtonShape = RoundedCornerShape(8.dp)

@Composable
fun SignInScreen() {
    val container = appContainer()
    val context = LocalContext.current
    val problem by container.signIn.problem.collectAsStateWithLifecycle()
    val busy by container.signIn.busy.collectAsStateWithLifecycle()
    val lastProvider = remember { container.prefs.lastProvider }
    val start: (AuthProvider) -> Unit = { container.signIn.start(context, it, AuthIntent.Login) }

    Box(Modifier.fillMaxSize().safeDrawingPadding(), contentAlignment = Alignment.Center) {
        Column(
            modifier = Modifier
                .widthIn(max = 420.dp)
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 24.dp, vertical = 32.dp),
        ) {
            Eyebrow(stringResource(if (lastProvider != null) R.string.sign_in_returning_eyebrow else R.string.sign_in_eyebrow))
            Spacer(Modifier.height(8.dp))
            Text(signInTitle(), style = MaterialTheme.typography.displaySmall)
            Spacer(Modifier.height(32.dp))

            if (busy) {
                LinearProgressIndicator(Modifier.fillMaxWidth())
                Spacer(Modifier.height(8.dp))
                Text(stringResource(R.string.sign_in_finishing), style = MaterialTheme.typography.bodyMedium)
                Spacer(Modifier.height(24.dp))
            }

            problem?.let {
                Text(
                    stringResource(it.message()),
                    color = MaterialTheme.colorScheme.error,
                    style = MaterialTheme.typography.bodyMedium,
                )
                Spacer(Modifier.height(16.dp))
            }

            if (lastProvider != null) {
                ProviderButton(lastProvider, lastUsed = true, enabled = !busy, onClick = { start(lastProvider) })
                OtherProvidersDivider()
                Row(horizontalArrangement = Arrangement.spacedBy(ButtonGap)) {
                    AuthProvider.entries.filter { it != lastProvider }.forEach { provider ->
                        ProviderIconButton(provider, enabled = !busy, onClick = { start(provider) }, modifier = Modifier.weight(1f))
                    }
                }
            } else {
                Column(verticalArrangement = Arrangement.spacedBy(ButtonGap)) {
                    AuthProvider.entries.forEach { provider ->
                        ProviderButton(provider, lastUsed = false, enabled = !busy, onClick = { start(provider) })
                    }
                }
            }

            Spacer(Modifier.height(32.dp))
            LegalFooter(onOpen = { openInCustomTab(context, it.toUri()) })
        }
    }
}

private fun SignInProblem.message(): Int = when (this) {
    SignInProblem.Failed -> R.string.sign_in_failed
    SignInProblem.Suspended -> R.string.sign_in_suspended
    SignInProblem.AccountDeleted -> R.string.sign_in_account_deleted
    SignInProblem.Unavailable -> R.string.sign_in_unavailable
    SignInProblem.NoBrowser -> R.string.sign_in_no_browser
}

/** "Open your shelf." with "shelf" in italics, as the website sets it. */
@Composable
private fun signInTitle() = buildAnnotatedString {
    append(stringResource(R.string.sign_in_title_start))
    withStyle(SpanStyle(fontStyle = FontStyle.Italic)) { append(stringResource(R.string.sign_in_title_emphasis)) }
    append(stringResource(R.string.sign_in_title_end))
}

@Composable
private fun ProviderButton(provider: AuthProvider, lastUsed: Boolean, enabled: Boolean, onClick: () -> Unit) {
    val style = ProviderStyles.of(provider, Reelshelf.colors.isDark)
    Button(
        onClick = onClick,
        enabled = enabled,
        shape = ButtonShape,
        colors = ButtonDefaults.buttonColors(containerColor = style.container, contentColor = style.content),
        border = style.border?.let { BorderStroke(1.dp, it) },
        modifier = Modifier.fillMaxWidth().height(ButtonHeight),
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = if (lastUsed) Arrangement.Start else Arrangement.Center,
            modifier = Modifier.fillMaxWidth(),
        ) {
            ProviderMark(style)
            Spacer(Modifier.width(10.dp))
            Text(
                stringResource(R.string.sign_in_continue_with, provider.displayName),
                fontWeight = FontWeight.SemiBold,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = if (lastUsed) Modifier.weight(1f) else Modifier,
            )
            if (lastUsed) {
                Spacer(Modifier.width(8.dp))
                Surface(
                    shape = RoundedCornerShape(50),
                    color = style.content.copy(alpha = 0.16f),
                    contentColor = style.content,
                ) {
                    Text(
                        stringResource(R.string.sign_in_last_used),
                        fontSize = 11.sp,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 2.dp),
                    )
                }
            }
        }
    }
}

@Composable
private fun ProviderIconButton(provider: AuthProvider, enabled: Boolean, onClick: () -> Unit, modifier: Modifier) {
    val style = ProviderStyles.of(provider, Reelshelf.colors.isDark)
    val label = stringResource(R.string.sign_in_continue_with, provider.displayName)
    Button(
        onClick = onClick,
        enabled = enabled,
        shape = ButtonShape,
        colors = ButtonDefaults.buttonColors(containerColor = style.container, contentColor = style.content),
        border = style.border?.let { BorderStroke(1.dp, it) },
        modifier = modifier.height(ButtonHeight).semantics { contentDescription = label },
    ) {
        ProviderMark(style)
    }
}

@Composable
private fun ProviderMark(style: ProviderStyle) {
    val painter = painterResource(style.icon)
    if (style.tintIcon) {
        Icon(painter, contentDescription = null, modifier = Modifier.size(18.dp))
    } else {
        Image(painter, contentDescription = null, modifier = Modifier.size(18.dp))
    }
}

@Composable
private fun OtherProvidersDivider() {
    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(vertical = 16.dp)) {
        HorizontalDivider(Modifier.weight(1f))
        Text(
            stringResource(R.string.sign_in_other_providers),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.padding(horizontal = 12.dp),
        )
        HorizontalDivider(Modifier.weight(1f))
    }
}

/** "By continuing you agree to the terms of service and privacy policy.", each opening in a Custom Tab. */
@Composable
private fun LegalFooter(onOpen: (String) -> Unit) {
    val container = appContainer()
    val terms = stringResource(R.string.sign_in_terms)
    val privacy = stringResource(R.string.sign_in_privacy)
    val sentence = stringResource(R.string.sign_in_legal, terms, privacy)
    val linkStyle = TextLinkStyles(SpanStyle(color = MaterialTheme.colorScheme.secondary, textDecoration = TextDecoration.Underline))
    val text = buildAnnotatedString {
        val links = listOf(terms to "${container.origin}/terms", privacy to "${container.origin}/privacy")
            .map { (label, url) -> Triple(sentence.indexOf(label), label, url) }
            .filter { it.first >= 0 }
            .sortedBy { it.first }
        var cursor = 0
        for ((start, label, url) in links) {
            append(sentence.substring(cursor, start))
            withLink(LinkAnnotation.Clickable(tag = url, styles = linkStyle) { onOpen(url) }) { append(label) }
            cursor = start + label.length
        }
        append(sentence.substring(cursor))
    }
    Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
}
