package app.reelshelf.core.api

import app.reelshelf.api.apis.AppSessionEndpointsApi
import app.reelshelf.api.apis.ClipBinEndpointsApi
import app.reelshelf.api.apis.ClipsEndpointsApi
import app.reelshelf.api.apis.DeviceEndpointsApi
import app.reelshelf.api.apis.GameCategoryEndpointsApi
import app.reelshelf.api.apis.MultipartUploadEndpointsApi
import app.reelshelf.api.apis.PlaybackEndpointsApi
import app.reelshelf.api.apis.SharedClipsEndpointsApi
import app.reelshelf.api.apis.UserEndpointsApi
import okhttp3.Call

/**
 * The generated endpoint groups the app uses, sharing one HTTP client (which carries the session interceptor). Call
 * them through [apiCall].
 */
class ReelshelfApi(val baseUrl: String, client: Call.Factory) {
    val appSessions = AppSessionEndpointsApi(baseUrl, client)
    val users = UserEndpointsApi(baseUrl, client)
    val games = GameCategoryEndpointsApi(baseUrl, client)
    val clips = ClipsEndpointsApi(baseUrl, client)
    val bin = ClipBinEndpointsApi(baseUrl, client)
    val uploads = MultipartUploadEndpointsApi(baseUrl, client)
    val devices = DeviceEndpointsApi(baseUrl, client)
    val playback = PlaybackEndpointsApi(baseUrl, client)
    val sharedClips = SharedClipsEndpointsApi(baseUrl, client)
}
