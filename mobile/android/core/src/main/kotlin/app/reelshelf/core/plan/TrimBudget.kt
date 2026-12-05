package app.reelshelf.core.plan

import app.reelshelf.api.models.AccountPlanResponse
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min

/** The parts of `/api/me/plan` that decide how much a new clip may add, in seconds. Null limits are unlimited. */
data class PlanLimits(
    val usedSeconds: Int,
    val limitSeconds: Int?,
    val newSecondsLast30Days: Int,
    val newSecondsLimit: Int?,
    val maxClipSeconds: Int?,
    val minBillableClipSeconds: Int,
) {
    /**
     * Seconds the library can still take before either the plan's total or its 30-day allowance is reached, or
     * null when neither is limited.
     */
    val remainingSeconds: Int?
        get() {
            val total = limitSeconds?.let { it - usedSeconds }
            val window = newSecondsLimit?.let { it - newSecondsLast30Days }
            val tightest = listOfNotNull(total, window).minOrNull() ?: return null
            return max(0, tightest)
        }

    /** What a clip of [durationSeconds] counts for: its whole seconds, and never less than the minimum. */
    fun billableSeconds(durationSeconds: Double): Int = max(ceil(durationSeconds).toInt(), minBillableClipSeconds)

    companion object {
        fun from(plan: AccountPlanResponse) = PlanLimits(
            usedSeconds = plan.usedSeconds,
            limitSeconds = plan.limitSeconds,
            newSecondsLast30Days = plan.newSecondsLast30Days,
            newSecondsLimit = plan.newSecondsLimit,
            maxClipSeconds = plan.maxClipSeconds,
            minBillableClipSeconds = plan.minBillableClipSeconds,
        )
    }
}

/** What the upload sheet does with a clip before it is queued. */
sealed interface TrimDecision {
    /** It fits; trimming is offered but not needed. */
    data object Fits : TrimDecision

    /** It is longer than the plan allows: the trimmer opens with the selection ending at [maxSeconds]. */
    data class MustTrim(val maxSeconds: Int, val reason: TrimReason) : TrimDecision

    /** Less than the shortest billable clip is left, so nothing more can be added. */
    data object LibraryFull : TrimDecision
}

enum class TrimReason {
    /** Longer than the plan's longest clip. */
    ClipTooLong,

    /** Longer than what is left of the plan's minutes or 30-day allowance. */
    OverBudget,
}

object TrimBudget {
    /** A passthrough trim cuts on keyframes, so it may run up to this much past the limit before it is re-encoded. */
    const val KEYFRAME_TOLERANCE_SECONDS = 1.0

    /**
     * Decides for a clip of [durationSeconds], after [queuedSeconds] (billable) already picked in the same batch.
     */
    fun decide(durationSeconds: Double, plan: PlanLimits, queuedSeconds: Int = 0): TrimDecision {
        val remaining = plan.remainingSeconds?.let { max(0, it - queuedSeconds) }
        if (remaining != null && remaining < plan.minBillableClipSeconds) {
            return TrimDecision.LibraryFull
        }

        val maxClip = plan.maxClipSeconds
        val budget = remaining
        val limit = listOfNotNull(maxClip, budget).minOrNull() ?: return TrimDecision.Fits
        if (durationSeconds <= limit) {
            return TrimDecision.Fits
        }

        val reason = if (maxClip != null && limit == maxClip && durationSeconds > maxClip) {
            TrimReason.ClipTooLong
        } else {
            TrimReason.OverBudget
        }
        return TrimDecision.MustTrim(limit, reason)
    }

    /**
     * The selection the trimmer opens with: the start of the clip to [maxSeconds] (or the whole clip without a
     * limit).
     */
    fun initialSelection(durationSeconds: Double, maxSeconds: Int?): TrimSelection {
        val end = if (maxSeconds == null) durationSeconds else min(durationSeconds, maxSeconds.toDouble())
        return TrimSelection(0.0, end)
    }

    /**
     * Keeps a selection the user dragged inside the clip, at least [minSeconds] long and no longer than
     * [maxSeconds]. Moving the start pushes the end along rather than past the limit, and the other way round.
     */
    fun clamp(
        selection: TrimSelection,
        durationSeconds: Double,
        maxSeconds: Int?,
        minSeconds: Double = 1.0,
        movedStart: Boolean = false,
    ): TrimSelection {
        val longest = min(durationSeconds, maxSeconds?.toDouble() ?: durationSeconds)
        val shortest = min(minSeconds, durationSeconds)
        var start = selection.start.coerceIn(0.0, durationSeconds)
        var end = selection.end.coerceIn(0.0, durationSeconds)
        if (end < start) {
            if (movedStart) end = start else start = end
        }
        if (end - start > longest) {
            if (movedStart) end = start + longest else start = end - longest
        }
        if (end - start < shortest) {
            if (movedStart) {
                end = min(durationSeconds, start + shortest)
                start = end - shortest
            } else {
                start = max(0.0, end - shortest)
                end = start + shortest
            }
        }
        return TrimSelection(start, end)
    }

    /** A passthrough trim landed on keyframes too far past [limitSeconds]: re-encode it instead. */
    fun needsReencode(trimmedSeconds: Double, limitSeconds: Double): Boolean =
        trimmedSeconds > limitSeconds + KEYFRAME_TOLERANCE_SECONDS
}

data class TrimSelection(val start: Double, val end: Double) {
    val length: Double get() = end - start
}

/** The plan bar in Settings: minutes used of the plan's total, and of its 30-day allowance. */
data class PlanUsage(
    val usedMinutes: Int,
    val limitMinutes: Int?,
    val windowUsedMinutes: Int,
    val windowLimitMinutes: Int?,
) {
    val fraction: Float? get() = limitMinutes?.let { if (it <= 0) 1f else (usedMinutes.toFloat() / it).coerceIn(0f, 1f) }
    val windowFraction: Float?
        get() = windowLimitMinutes?.let { if (it <= 0) 1f else (windowUsedMinutes.toFloat() / it).coerceIn(0f, 1f) }

    companion object {
        /** Plans are shown in minutes; used time rounds up so a part-used minute shows as used. */
        fun from(plan: PlanLimits) = PlanUsage(
            usedMinutes = ceilMinutes(plan.usedSeconds),
            limitMinutes = plan.limitSeconds?.let { it / 60 },
            windowUsedMinutes = ceilMinutes(plan.newSecondsLast30Days),
            windowLimitMinutes = plan.newSecondsLimit?.let { it / 60 },
        )

        private fun ceilMinutes(seconds: Int): Int = (seconds + 59) / 60
    }
}
