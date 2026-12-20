package app.reelshelf.core.fixtures

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.int
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.HttpUrl
import okhttp3.Interceptor
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Protocol
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody

/**
 * Answers the API's requests from the sample data in `mobile/fixtures` instead of the network, so a debug build can
 * show every signed-in screen with no account. Only the debug app refers to it, so release builds shrink it away.
 *
 * `api.json` lists routes (`method`, `path` with `*` for any one segment, optional `query` values that must match,
 * `status`, `body`); the first route that matches answers. `fixture-media://name` in a body becomes
 * [mediaBase]`name`.
 */
class FixtureInterceptor(
    private val apiUrl: HttpUrl,
    private val mediaBase: String,
    private val enabled: () -> Boolean = { true },
    loadApiJson: () -> String,
) : Interceptor {
    private class Route(
        val method: String,
        val segments: List<String>,
        val query: Map<String, String>,
        val status: Int,
        val body: String?,
    )

    private val routes: List<Route> by lazy { parse(loadApiJson().replace(MEDIA_PREFIX, mediaBase)) }

    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        val url = request.url
        if (!enabled() || !url.host.equals(apiUrl.host, ignoreCase = true) || url.port != apiUrl.port) {
            return chain.proceed(request)
        }

        val route = find(request.method, url)
        val status = route?.status ?: 404
        val body = if (route == null) """{"title":"No fixture","detail":"${request.method} ${url.encodedPath}"}""" else route.body
        return Response.Builder()
            .request(request)
            .protocol(Protocol.HTTP_1_1)
            .code(status)
            .message("Fixture")
            .body((body ?: "").toResponseBody(JSON))
            .build()
    }

    private fun find(method: String, url: HttpUrl): Route? {
        val segments = url.pathSegments.filter { it.isNotEmpty() }
        return routes.firstOrNull { route ->
            route.method == method &&
                route.segments.size == segments.size &&
                route.segments.zip(segments).all { (pattern, segment) -> pattern == "*" || pattern.equals(segment, ignoreCase = true) } &&
                route.query.all { (name, value) -> url.queryParameter(name).equals(value, ignoreCase = true) }
        }
    }

    private fun parse(text: String): List<Route> =
        Json.parseToJsonElement(text).jsonObject.getValue("routes").jsonArray.map { element ->
            val route = element.jsonObject
            Route(
                method = route.getValue("method").jsonPrimitive.content,
                segments = route.getValue("path").jsonPrimitive.content.split('/').filter { it.isNotEmpty() },
                query = (route["query"] as? JsonObject)?.mapValues { it.value.jsonPrimitive.content }.orEmpty(),
                status = route.getValue("status").jsonPrimitive.int,
                body = route["body"]?.let(JsonElement::toString),
            )
        }

    companion object {
        const val MEDIA_PREFIX = "fixture-media://"
        private val JSON = "application/json".toMediaType()
    }
}
