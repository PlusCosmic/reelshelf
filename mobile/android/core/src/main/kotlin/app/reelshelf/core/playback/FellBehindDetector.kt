package app.reelshelf.core.playback

/**
 * Notices AV1 decoding falling behind from ExoPlayer's dropped-frame reports (`onDroppedVideoFrames`), so the
 * player can switch to the stream at the same moment. It trips once: when [windowThreshold] frames drop within
 * [windowMs], after a [graceMs] start-up during which the decoder warms up.
 */
class FellBehindDetector(
    private val windowMs: Long = 4_000,
    private val windowThreshold: Int = 24,
    private val graceMs: Long = 1_500,
) {
    private val drops = ArrayDeque<Pair<Long, Int>>()
    private var startedAt: Long? = null
    var tripped: Boolean = false
        private set

    /** Playback started (or resumed after a seek) at [now]. */
    fun onPlaying(now: Long) {
        startedAt = now
        drops.clear()
    }

    /** [count] frames dropped, reported at [now]. True the one time it decides decoding fell behind. */
    fun onDroppedFrames(count: Int, now: Long): Boolean {
        if (tripped) return false
        val start = startedAt ?: now.also { startedAt = it }
        if (now - start < graceMs) return false
        drops.addLast(now to count)
        while (drops.isNotEmpty() && now - drops.first().first > windowMs) drops.removeFirst()
        if (drops.sumOf { it.second } >= windowThreshold) {
            tripped = true
            return true
        }
        return false
    }
}
