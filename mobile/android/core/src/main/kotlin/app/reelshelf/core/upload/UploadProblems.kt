package app.reelshelf.core.upload

/** How the API words its refusals of a new clip (`GlobalExceptionHandler`, `TierLimits`, `AccountPlan`). */
object UploadProblems {
    /** The ProblemDetails title of a `PlanLimitExceededException` (403). */
    const val PLAN_LIMIT_TITLE = "Plan Limit Reached"

    /** The only upload protocol this app can upload with. */
    const val MULTIPART_PROTOCOL = "s3-multipart"

    /** The length refusal (422) rather than an unreadable file. */
    fun isAboutLength(detail: String?): Boolean {
        val text = detail?.lowercase() ?: return false
        return "your plan keeps clips up to" in text || "clips can be up to" in text || "this clip is" in text
    }

    /** The plan-limit refusal on completion, when the real length exceeded the room left. */
    fun isAboutPlanLimit(detail: String?): Boolean {
        val text = detail?.lowercase() ?: return false
        return "would put you over your plan's" in text || "your plan keeps up to" in text || "in the last 30 days" in text
    }
}
