package app.reelshelf.android.ui.common

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.browser.customtabs.CustomTabsIntent

/** Opens [uri] in a Custom Tab (or the browser); false when the phone has nothing to open it with. */
fun openInCustomTab(context: Context, uri: Uri): Boolean = try {
    val intent = CustomTabsIntent.Builder().setShowTitle(true).build()
    if (context !is android.app.Activity) intent.intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    intent.launchUrl(context, uri)
    true
} catch (error: ActivityNotFoundException) {
    false
}
