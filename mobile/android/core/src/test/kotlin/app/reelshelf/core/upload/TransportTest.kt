package app.reelshelf.core.upload

import kotlinx.coroutines.test.runTest
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import okhttp3.OkHttpClient
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.time.Instant

class TransportTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val server = MockWebServer()
    private val transport = OkHttpPartTransport(OkHttpClient())

    @Before
    fun start() = server.start()

    @After
    fun stop() = server.close()

    @Test
    fun `puts exactly the part's bytes and reads the etag`() = runTest {
        val file = folder.newFile("clip.mp4").apply { writeText("0123456789abcdef") }
        server.enqueue(MockResponse.Builder().code(200).addHeader("ETag", "\"abc\"").build())
        var reported = 0L
        val result = transport.put(server.url("/part?sig=1").toString(), file, 4L..9L) { reported = it }
        assertEquals(PartResult.Sent("\"abc\""), result)
        val request = server.takeRequest()
        assertEquals("PUT", request.method)
        assertEquals("456789", request.body?.utf8())
        assertEquals(6L, reported)
    }

    @Test
    fun `refusals say whether a new url or a new upload is needed`() = runTest {
        val file = folder.newFile("clip.mp4").apply { writeText("0123") }
        server.enqueue(MockResponse.Builder().code(403).build())
        server.enqueue(MockResponse.Builder().code(404).build())
        server.enqueue(MockResponse.Builder().code(500).build())
        server.enqueue(MockResponse.Builder().code(200).build())
        val url = server.url("/part").toString()
        assertEquals(PartResult.UrlRefused, transport.put(url, file, 0L..3L) {})
        assertEquals(PartResult.UploadGone, transport.put(url, file, 0L..3L) {})
        assertEquals(PartResult.Failed, transport.put(url, file, 0L..3L) {})
        assertEquals(PartResult.Failed, transport.put(url, file, 0L..3L) {})
    }

    @Test
    fun `md5 is lowercase hex`() = runTest {
        val file = folder.newFile("empty.mp4")
        assertEquals("d41d8cd98f00b204e9800998ecf8427e", md5Hex(file))
        file.writeText("The quick brown fox jumps over the lazy dog")
        assertEquals("9e107d9d372bb6826bd81d3542a419d6", md5Hex(file))
    }

    @Test
    fun `recorded date comes from the mp4, then the file, then now`() {
        val now = Instant.parse("2026-12-05T12:00:00Z")
        assertEquals(Instant.parse("2026-11-30T21:15:02Z"), RecordedAt.resolve("20261130T211502.000Z", 5, now))
        assertEquals(Instant.parse("2026-11-30T21:15:02Z"), RecordedAt.resolve("20261130T211502Z", null, now))
        val modified = Instant.parse("2026-10-01T08:00:00Z").toEpochMilli()
        assertEquals(Instant.ofEpochMilli(modified), RecordedAt.resolve("19040101T000000.000Z", modified, now))
        assertEquals(Instant.ofEpochMilli(modified), RecordedAt.resolve(null, modified, now))
        assertEquals(now, RecordedAt.resolve("garbage", 0, now))
        assertEquals(now, RecordedAt.resolve("20301130T211502.000Z", null, now))
    }
}
