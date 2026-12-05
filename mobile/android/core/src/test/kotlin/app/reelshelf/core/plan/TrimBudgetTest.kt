package app.reelshelf.core.plan

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TrimBudgetTest {
    private fun plan(
        used: Int = 0,
        limit: Int? = 3600,
        new30: Int = 0,
        newLimit: Int? = null,
        maxClip: Int? = 300,
    ) = PlanLimits(used, limit, new30, newLimit, maxClip, minBillableClipSeconds = 10)

    @Test
    fun `remaining is the tighter of the total and the 30-day allowance`() {
        assertEquals(600, plan(used = 3000).remainingSeconds)
        assertEquals(100, plan(used = 3000, new30 = 500, newLimit = 600).remainingSeconds)
        assertEquals(0, plan(used = 4000).remainingSeconds)
        assertNull(plan(limit = null).remainingSeconds)
    }

    @Test
    fun `short clips still count for the minimum`() {
        assertEquals(10, plan().billableSeconds(3.2))
        assertEquals(46, plan().billableSeconds(45.1))
    }

    @Test
    fun `a clip that fits is only offered trimming`() {
        assertEquals(TrimDecision.Fits, TrimBudget.decide(120.0, plan()))
        assertEquals(TrimDecision.Fits, TrimBudget.decide(5000.0, plan(limit = null, maxClip = null)))
    }

    @Test
    fun `a clip past the plan's longest must be trimmed to it`() {
        assertEquals(TrimDecision.MustTrim(300, TrimReason.ClipTooLong), TrimBudget.decide(301.0, plan()))
    }

    @Test
    fun `a clip past what is left must be trimmed to what is left`() {
        assertEquals(TrimDecision.MustTrim(90, TrimReason.OverBudget), TrimBudget.decide(120.0, plan(used = 3510)))
        assertEquals(
            TrimDecision.MustTrim(50, TrimReason.OverBudget),
            TrimBudget.decide(120.0, plan(new30 = 550, newLimit = 600)),
        )
    }

    @Test
    fun `earlier clips in the batch use up the budget`() {
        assertEquals(TrimDecision.MustTrim(40, TrimReason.OverBudget), TrimBudget.decide(60.0, plan(used = 3500), 60))
        assertEquals(TrimDecision.LibraryFull, TrimBudget.decide(60.0, plan(used = 3500), 95))
    }

    @Test
    fun `under ten seconds left means the library is full`() {
        assertEquals(TrimDecision.LibraryFull, TrimBudget.decide(5.0, plan(used = 3591)))
        assertEquals(TrimDecision.Fits, TrimBudget.decide(5.0, plan(used = 3590)))
    }

    @Test
    fun `the trimmer opens on the allowed length`() {
        assertEquals(TrimSelection(0.0, 300.0), TrimBudget.initialSelection(420.5, 300))
        assertEquals(TrimSelection(0.0, 42.0), TrimBudget.initialSelection(42.0, 300))
        assertEquals(TrimSelection(0.0, 42.0), TrimBudget.initialSelection(42.0, null))
    }

    @Test
    fun `dragging the end past the limit pulls the start along`() {
        val clamped = TrimBudget.clamp(TrimSelection(10.0, 400.0), durationSeconds = 600.0, maxSeconds = 300)
        assertEquals(TrimSelection(100.0, 400.0), clamped)
    }

    @Test
    fun `dragging the start back pushes the end along`() {
        val clamped = TrimBudget.clamp(TrimSelection(0.0, 400.0), 600.0, 300, movedStart = true)
        assertEquals(TrimSelection(0.0, 300.0), clamped)
    }

    @Test
    fun `a selection stays inside the clip and at least a second long`() {
        assertEquals(TrimSelection(0.0, 30.0), TrimBudget.clamp(TrimSelection(-5.0, 40.0), 30.0, null))
        assertEquals(TrimSelection(9.0, 10.0), TrimBudget.clamp(TrimSelection(10.0, 10.0), 30.0, null))
        assertEquals(TrimSelection(10.0, 11.0), TrimBudget.clamp(TrimSelection(10.0, 10.0), 30.0, null, movedStart = true))
        assertEquals(TrimSelection(25.0, 26.0), TrimBudget.clamp(TrimSelection(25.0, 20.0), 30.0, null, movedStart = true))
    }

    @Test
    fun `only a trim over a second past its limit is re-encoded`() {
        assertFalse(TrimBudget.needsReencode(60.9, 60.0))
        assertFalse(TrimBudget.needsReencode(61.0, 60.0))
        assertTrue(TrimBudget.needsReencode(61.2, 60.0))
    }

    @Test
    fun `usage shows minutes, rounding used time up`() {
        val usage = PlanUsage.from(plan(used = 61, limit = 600, new30 = 1, newLimit = 300))
        assertEquals(PlanUsage(2, 10, 1, 5), usage)
        assertEquals(0.2f, usage.fraction!!, 0.0001f)
        assertEquals(0.2f, usage.windowFraction!!, 0.0001f)
        assertNull(PlanUsage.from(plan(limit = null)).fraction)
    }
}
