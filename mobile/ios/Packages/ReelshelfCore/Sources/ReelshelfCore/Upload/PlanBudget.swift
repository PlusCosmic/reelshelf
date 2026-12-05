import Foundation

/// The minutes an account has left, from `GET /api/me/plan`, and what that means for a clip about to be added.
/// Every clip counts for at least `minBillableClipSeconds`, as the API counts it (Used Seconds).
public struct PlanBudget: Equatable, Sendable {
    public var usedSeconds: Int
    public var limitSeconds: Int?
    public var newSecondsLast30Days: Int
    public var newSecondsLimit: Int?
    public var maxClipSeconds: Int?
    public var minBillableClipSeconds: Int

    public init(
        usedSeconds: Int,
        limitSeconds: Int?,
        newSecondsLast30Days: Int,
        newSecondsLimit: Int?,
        maxClipSeconds: Int?,
        minBillableClipSeconds: Int
    ) {
        self.usedSeconds = usedSeconds
        self.limitSeconds = limitSeconds
        self.newSecondsLast30Days = newSecondsLast30Days
        self.newSecondsLimit = newSecondsLimit
        self.maxClipSeconds = maxClipSeconds
        self.minBillableClipSeconds = max(1, minBillableClipSeconds)
    }

    public init(plan: AccountPlan) {
        self.init(
            usedSeconds: Int(plan.usedSeconds),
            limitSeconds: plan.limitSeconds.map(Int.init),
            newSecondsLast30Days: Int(plan.newSecondsLast30Days),
            newSecondsLimit: plan.newSecondsLimit.map(Int.init),
            maxClipSeconds: plan.maxClipSeconds.map(Int.init),
            minBillableClipSeconds: Int(plan.minBillableClipSeconds)
        )
    }

    /// Seconds still free under both the library limit and the 30-day limit; nil when neither applies.
    public var remainingSeconds: Int? {
        let library = limitSeconds.map { max(0, $0 - usedSeconds) }
        let window = newSecondsLimit.map { max(0, $0 - newSecondsLast30Days) }
        switch (library, window) {
        case let (library?, window?): return min(library, window)
        case let (library?, nil): return library
        case let (nil, window?): return window
        case (nil, nil): return nil
        }
    }

    /// The longest a clip added now can be: the plan's longest clip or the minutes left, whichever is less.
    public var applicableLimitSeconds: Int? {
        switch (maxClipSeconds, remainingSeconds) {
        case let (clip?, remaining?): min(clip, remaining)
        case let (clip?, nil): clip
        case let (nil, remaining?): remaining
        case (nil, nil): nil
        }
    }

    /// What a clip counts for: its length rounded up, and at least the minimum.
    public func billableSeconds(_ duration: Double) -> Int {
        max(minBillableClipSeconds, Int(duration.rounded(.up)))
    }

    /// What to do with a clip of this length.
    public func decision(forDuration duration: Double) -> TrimDecision {
        if let remaining = remainingSeconds, remaining < minBillableClipSeconds {
            return .libraryFull
        }

        if let limit = applicableLimitSeconds, duration > Double(limit) {
            return .mustTrim(maxSeconds: Double(limit))
        }

        return .fits
    }

    /// The budget after adding a clip of this (trimmed) length.
    public func adding(duration: Double) -> PlanBudget {
        var next = self
        let seconds = billableSeconds(duration)
        next.usedSeconds += seconds
        next.newSecondsLast30Days += seconds
        return next
    }

    /// Whether a passthrough trim came out too long to upload: cuts land on keyframes, so up to a second over the
    /// limit is allowed and anything more needs re-encoding.
    public static func needsReencode(exportedDuration: Double, limitSeconds: Double) -> Bool {
        exportedDuration > limitSeconds + 1
    }
}

public enum TrimDecision: Equatable, Sendable {
    /// Upload as is (trimming is still offered).
    case fits
    /// Longer than the plan allows: the trimmer opens with its end at `maxSeconds`.
    case mustTrim(maxSeconds: Double)
    /// Under `minBillableClipSeconds` left: nothing more can be added.
    case libraryFull
}

/// One clip's place in a batch: its decision, given the clips before it.
public struct BatchBudgetEntry: Equatable, Sendable {
    public var duration: Double
    public var decision: TrimDecision
}

public extension PlanBudget {
    /// Decisions for a batch in order, each clip spending its (possibly trimmed) length before the next is judged.
    func decisions(forDurations durations: [Double]) -> [BatchBudgetEntry] {
        var budget = self
        return durations.map { duration in
            let decision = budget.decision(forDuration: duration)
            switch decision {
            case .fits:
                budget = budget.adding(duration: duration)
            case let .mustTrim(maxSeconds):
                budget = budget.adding(duration: maxSeconds)
            case .libraryFull:
                break
            }
            return BatchBudgetEntry(duration: duration, decision: decision)
        }
    }
}
