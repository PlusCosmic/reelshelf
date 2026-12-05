package app.reelshelf.core.api

import app.reelshelf.api.models.SetColorSchemeRequest
import app.reelshelf.core.auth.AppAuthProblem
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.test.runTest
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import okhttp3.OkHttpClient
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

class ApiTest {
    private val server = MockWebServer()
    private var token: String? = "rsa_secret"
    private var upgrades = 0
    private var signOuts = 0
    private lateinit var api: ReelshelfApi

    @Before
    fun start() {
        server.start()
        val events = object : SessionEvents {
            override fun onUpgradeRequired() {
                upgrades++
            }

            override fun onSignedOut() {
                signOuts++
            }
        }
        val client = OkHttpClient.Builder()
            .addInterceptor(ApiSessionInterceptor(server.url("/"), clientHeaderValue("1.2.3"), { token }, events))
            .build()
        api = ReelshelfApi(server.url("/").toString().trimEnd('/'), client)
    }

    @After
    fun stop() {
        server.close()
    }

    @Test
    fun `every request carries the client header and the session token`() = runTest {
        server.enqueue(MockResponse.Builder().code(204).build())
        val result = apiCall(Dispatchers.Unconfined) { api.users.setMyColorScheme(SetColorSchemeRequest("ink")) }
        assertTrue(result is ApiResult.Success)
        val request = server.takeRequest()
        assertEquals("android/1.2.3", request.headers[CLIENT_HEADER])
        assertEquals("Bearer rsa_secret", request.headers["Authorization"])
        assertEquals("/api/me/color-scheme", request.url.encodedPath)
        assertEquals("{\"color_scheme\":\"ink\"}", request.body?.utf8())
    }

    @Test
    fun `no token means no authorization header`() = runTest {
        token = null
        server.enqueue(MockResponse.Builder().code(204).build())
        apiCall(Dispatchers.Unconfined) { api.users.setMyColorScheme(SetColorSchemeRequest("ink")) }
        assertNull(server.takeRequest().headers["Authorization"])
    }

    @Test
    fun `426 reports an update and fails`() = runTest {
        server.enqueue(
            MockResponse.Builder().code(426).body("{\"error\":\"client_too_old\",\"minimum_version\":\"2.0.0\"}").build(),
        )
        val result = apiCall(Dispatchers.Unconfined) { api.users.getMe() }
        val failure = (result as ApiResult.Failure).failure as ApiFailure.Http
        assertEquals(426, failure.status)
        assertEquals("client_too_old", failure.errorCode)
        assertEquals(1, upgrades)
    }

    @Test
    fun `401 with a token reports sign-out`() = runTest {
        server.enqueue(MockResponse.Builder().code(401).build())
        apiCall(Dispatchers.Unconfined) { api.users.getMe() }
        assertEquals(1, signOuts)
    }

    @Test
    fun `app auth errors are read from a 403`() = runTest {
        server.enqueue(
            MockResponse.Builder().code(403)
                .body("{\"error\":\"mobile_app_unavailable\",\"message\":\"Not yet.\"}").build(),
        )
        val result = apiCall(Dispatchers.Unconfined) { api.users.getMe() }
        val failure = (result as ApiResult.Failure).failure as ApiFailure.Http
        assertEquals(AppAuthProblem.MobileAppUnavailable, failure.appAuthProblem)
        assertEquals(0, signOuts)
    }

    @Test
    fun `problem details and plain bodies give a detail`() {
        val problem = ApiFailure.Http(403, "{\"title\":\"Plan Limit Reached\",\"detail\":\"Full.\",\"status\":403}")
        assertEquals("Plan Limit Reached", problem.problemTitle)
        assertEquals("Full.", problem.detail)
        assertEquals("That clip is there already.", ApiFailure.Http(409, "\"That clip is there already.\"").detail)
        assertNull(ApiFailure.Http(500, null).detail)
    }

    @Test
    fun `server errors and lost connections are transient`() = runTest {
        server.enqueue(MockResponse.Builder().code(503).body("busy").build())
        val failure = (apiCall(Dispatchers.Unconfined) { api.users.getMe() } as ApiResult.Failure).failure
        assertTrue(failure.isTransient)
        assertFalse(ApiFailure.Http(400, null).isTransient)
        assertTrue(ApiFailure.Network(java.io.IOException("gone")).isTransient)
    }

    @Test
    fun `requests elsewhere are left alone`() {
        val other = MockWebServer()
        other.start()
        other.enqueue(MockResponse.Builder().code(200).build())
        val client = OkHttpClient.Builder()
            .addInterceptor(ApiSessionInterceptor(server.url("/"), "android/1", { "rsa_secret" }, NoEvents))
            .build()
        client.newCall(okhttp3.Request.Builder().url(other.url("/part")).build()).execute().close()
        val request = other.takeRequest()
        assertNull(request.headers["Authorization"])
        assertNull(request.headers[CLIENT_HEADER])
        other.close()
    }

    private object NoEvents : SessionEvents {
        override fun onUpgradeRequired() = Unit
        override fun onSignedOut() = Unit
    }
}
