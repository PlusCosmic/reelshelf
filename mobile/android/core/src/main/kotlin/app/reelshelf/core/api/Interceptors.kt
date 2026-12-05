package app.reelshelf.core.api

import okhttp3.HttpUrl
import okhttp3.Interceptor
import okhttp3.Response

const val CLIENT_HEADER = "X-Reelshelf-Client"

/** `android/<versionName>`, which the API's version gate reads (`ClientVersionGate`). */
fun clientHeaderValue(versionName: String): String = "android/$versionName"

/** What the API said about the app's session, wherever in the app the request came from. */
interface SessionEvents {
    /** 426: this version is older than the API accepts. */
    fun onUpgradeRequired()

    /** 401 to a request that carried the app's token: the session was revoked or expired. */
    fun onSignedOut()
}

/**
 * Adds `X-Reelshelf-Client` and the app session's bearer token to requests for the API (never to storage's
 * presigned URLs or image hosts), and reports 426 and 401 answers to [events].
 */
class ApiSessionInterceptor(
    private val apiUrl: HttpUrl,
    private val clientHeader: String,
    private val token: () -> String?,
    private val events: SessionEvents,
) : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        if (!request.url.host.equals(apiUrl.host, ignoreCase = true) || request.url.port != apiUrl.port) {
            return chain.proceed(request)
        }

        val bearer = token()
        val builder = request.newBuilder().header(CLIENT_HEADER, clientHeader)
        if (bearer != null && request.header("Authorization") == null) {
            builder.header("Authorization", "Bearer $bearer")
        }
        val response = chain.proceed(builder.build())
        when (response.code) {
            426 -> events.onUpgradeRequired()
            401 -> if (bearer != null) events.onSignedOut()
        }
        return response
    }
}
