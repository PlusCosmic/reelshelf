package app.reelshelf.core.fixtures

import app.reelshelf.api.models.BinClipsRequest
import app.reelshelf.api.models.RestoreClipsRequest
import app.reelshelf.api.models.SetColorSchemeRequest
import app.reelshelf.api.models.UpdateTitleRequest
import app.reelshelf.core.api.ApiFailure
import app.reelshelf.core.api.ApiResult
import app.reelshelf.core.api.ReelshelfApi
import app.reelshelf.core.api.apiCall
import kotlinx.coroutines.test.runTest
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.util.UUID

/** The sample data in `mobile/fixtures` still fits the API's contract: every screen's call decodes. */
class FixtureInterceptorTest {
    private val fixtures = File(System.getProperty("reelshelf.fixtures"))
    private val origin = "https://reelshelf.app"
    private val mediaBase = fixtures.resolve("media").toURI().toString()
    private val api = ReelshelfApi(
        origin,
        OkHttpClient.Builder()
            .addInterceptor(FixtureInterceptor(origin.toHttpUrl(), mediaBase) { fixtures.resolve("api.json").readText() })
            .build(),
    )

    @Test
    fun everyReadDecodes() {
        assertEquals("sample", api.users.getMe().username)
        api.users.getMyPlan()
        assertEquals(2, api.users.getMyLinkedIdentities().size)
        assertEquals(3, api.devices.getMyDevices().size)
        assertEquals(5, api.games.getUserGameCategories().size)
        assertEquals(3, api.games.searchGames("de").size)
        assertEquals(2, api.bin.getClipBin().clips.size)
        assertEquals(3, api.clips.getClipLegends().size)

        val library = api.clips.getClipLibrary()
        val clips = api.clips.getClips(page = 1, pageSize = 48).clips
        assertEquals(library.totals.clipCount, clips.size.toLong())
        clips.forEach { assertEquals(it.clipId, api.clips.getVideoById(it.clipId).clipId) }
        library.categories.forEach { assertEquals(it.id, api.games.getGameCategoryById(it.id).id) }
    }

    @Test
    fun clipsFilterByBookAndLegend() {
        val library = api.clips.getClipLibrary()
        library.categoryTotals.forEach { totals ->
            assertEquals(totals.clipCount, api.clips.getClips(categoryId = totals.gameCategoryId).totalClips)
        }

        val apex = library.categories.first { it.slug == "apex-legends" }
        val wraith = api.clips.getClips(categoryId = apex.id, legend = "Wraith").clips
        assertEquals(2, wraith.size)
        assertTrue(wraith.all { it.legend == "Wraith" })
    }

    @Test
    fun writesAreAcknowledged() {
        val clip = api.clips.getClips().clips.first()
        api.users.setMyColorScheme(SetColorSchemeRequest("ink"))
        api.clips.updateClipTitle(clip.clipId, UpdateTitleRequest("New"))
        api.bin.binClips(BinClipsRequest(clipIds = listOf(clip.clipId), filter = null))
        api.bin.restoreClips(RestoreClipsRequest(listOf(clip.clipId)))
        api.clips.markVideoAsViewed(clip.clipId)
        api.clips.shareVideo(clip.clipId)
        api.appSessions.signOutCurrentAppSession()
    }

    @Test
    fun mediaPointsAtFilesThatExist() {
        val clips = api.clips.getClips().clips
        val urls = clips.flatMap { listOfNotNull(it.video.thumbnailUrl) + it.video.sources.map { source -> source.url } }
        assertTrue(urls.isNotEmpty())
        urls.forEach { assertTrue("$it is missing", File(java.net.URI(it)).isFile) }
    }

    @Test
    fun anUnknownRouteIsNotFound() = runTest {
        val result = apiCall { api.clips.getVideoById(UUID.fromString("00000000-0000-0000-0000-00000000ffff")) }
        assertEquals(404, ((result as ApiResult.Failure).failure as ApiFailure.Http).status)
    }
}
