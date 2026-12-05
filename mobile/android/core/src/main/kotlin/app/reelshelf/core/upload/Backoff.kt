package app.reelshelf.core.upload

import kotlin.math.min

/** Waits between tries, as the desktop uploader uses them (`desktop/core/src/uploads`). */
object Backoff {
    /** Tries per clip before it fails. */
    const val MAX_ATTEMPTS = 5

    private const val FIRST_RETRY_MS = 15_000L
    const val MAX_RETRY_MS = 5 * 60_000L

    /** Waits between tries of one part: 1, 2, 4 and 8 seconds. */
    val partRetryDelaysMs = listOf(1_000L, 2_000L, 4_000L, 8_000L)

    /** The wait after [attempts] failed tries of a clip: 15 s doubling to 5 minutes. */
    fun clipRetryDelayMs(attempts: Int): Long {
        val doublings = (attempts - 1).coerceIn(0, 16)
        return min(FIRST_RETRY_MS shl doublings, MAX_RETRY_MS)
    }
}
