package app.reelshelf.core.api

import app.reelshelf.api.infrastructure.ClientError
import app.reelshelf.api.infrastructure.ClientException
import app.reelshelf.api.infrastructure.ServerError
import app.reelshelf.api.infrastructure.ServerException
import app.reelshelf.core.auth.AppAuthProblem
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonPrimitive
import java.io.IOException

/** What a call to the API came to: its answer, or why there wasn't one. */
sealed interface ApiResult<out T> {
    data class Success<T>(val value: T) : ApiResult<T>
    data class Failure(val failure: ApiFailure) : ApiResult<Nothing>
}

inline fun <T, R> ApiResult<T>.map(transform: (T) -> R): ApiResult<R> = when (this) {
    is ApiResult.Success -> ApiResult.Success(transform(value))
    is ApiResult.Failure -> this
}

fun <T> ApiResult<T>.valueOrNull(): T? = (this as? ApiResult.Success)?.value

sealed interface ApiFailure {
    /** The API answered with an error status. [body] is the raw body, if any. */
    data class Http(val status: Int, val body: String?) : ApiFailure {
        private val json: JsonObject? by lazy { parseObject(body) }

        /** A ProblemDetails `title`, such as "Plan Limit Reached". */
        val problemTitle: String? get() = json.string("title")

        /** A ProblemDetails `detail`, or the plain-text body the API sometimes answers with. */
        val detail: String?
            get() = json.string("detail") ?: body?.trim()?.removeSurrounding("\"")?.takeIf { json == null && it.isNotEmpty() }

        /** The `error` of an `AppAuthError`, or a 426's `client_too_old`. */
        val errorCode: String? get() = json.string("error")

        val appAuthProblem: AppAuthProblem get() = AppAuthProblem.fromKey(errorCode)
    }

    /** Nothing came back: no connection, a timeout, or a body that didn't read. */
    data class Network(val cause: Throwable) : ApiFailure
}

val ApiFailure.status: Int? get() = (this as? ApiFailure.Http)?.status

/** True for a failure worth trying again later: no answer, or a 5xx/429. */
val ApiFailure.isTransient: Boolean
    get() = when (this) {
        is ApiFailure.Network -> true
        is ApiFailure.Http -> status >= 500 || status == 429 || status == 408
    }

private val lenientJson = Json { ignoreUnknownKeys = true }

private fun parseObject(body: String?): JsonObject? {
    val text = body?.trim()
    if (text.isNullOrEmpty() || !text.startsWith("{")) return null
    return runCatching { lenientJson.parseToJsonElement(text) as? JsonObject }.getOrNull()
}

private fun JsonObject?.string(name: String): String? =
    this?.get(name)?.let { runCatching { it.jsonPrimitive.contentOrNull }.getOrNull() }

/**
 * Runs a blocking generated-client call off the main thread and turns its exceptions into an [ApiResult]. A
 * cancelled coroutine still cancels.
 */
suspend fun <T> apiCall(dispatcher: CoroutineDispatcher = Dispatchers.IO, block: () -> T): ApiResult<T> =
    withContext(dispatcher) {
        try {
            ApiResult.Success(block())
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: ClientException) {
            ApiResult.Failure(ApiFailure.Http(error.statusCode, (error.response as? ClientError<*>)?.body?.toString()))
        } catch (error: ServerException) {
            ApiResult.Failure(ApiFailure.Http(error.statusCode, (error.response as? ServerError<*>)?.body?.toString()))
        } catch (error: IOException) {
            ApiResult.Failure(ApiFailure.Network(error))
        } catch (error: IllegalArgumentException) {
            // kotlinx.serialization's SerializationException: a body that didn't match the contract.
            ApiResult.Failure(ApiFailure.Network(error))
        } catch (error: IllegalStateException) {
            ApiResult.Failure(ApiFailure.Network(error))
        }
    }
