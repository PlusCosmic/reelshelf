import { planCopy } from "@/copy/plan";
import { type AccountPlan, tierNames } from "@/shared/services/plans";

/** At this share of the limit the meter turns amber and the account is "nearly full". */
export const nearLimitFraction = 0.9;

/**
 * How many minutes of clips the account keeps against its plan's limit; the CSS is the old storage meter's. Settings
 * names the plan above it (`showTier` false); the compact one in the profile menu names it in the label.
 */
export function PlanMeter({
  plan,
  compact = false,
  showTier = true,
}: {
  plan: AccountPlan | undefined;
  compact?: boolean;
  showTier?: boolean;
}) {
  if (!plan) return null;

  const tier = tierNames[plan.tier] ?? plan.tier;
  const limitSeconds = plan.limitSeconds ?? null;
  const usedSeconds = plan.usedSeconds;
  const fraction =
    limitSeconds !== null && limitSeconds > 0
      ? Math.min(1, usedSeconds / limitSeconds)
      : 0;
  // Over the limit (clips will be deleted) and nearly full (new clips soon refused) are told apart, in words as
  // well as colour.
  const overLimit = limitSeconds !== null && usedSeconds > limitSeconds;
  const nearLimit =
    limitSeconds !== null &&
    !overLimit &&
    (limitSeconds === 0 || fraction >= nearLimitFraction);
  let label: string;
  if (limitSeconds === null) {
    label = planCopy.meter.noLimit(usedSeconds);
  } else if (overLimit) {
    const overSeconds = usedSeconds - limitSeconds;
    label = compact
      ? planCopy.meter.overCompact(usedSeconds, overSeconds)
      : planCopy.meter.over(usedSeconds, overSeconds, tier, limitSeconds);
  } else {
    label = planCopy.meter.ofLimit(usedSeconds, limitSeconds);
    if (nearLimit && compact) label += planCopy.meter.nearlyFull;
  }
  if (showTier && !(overLimit && !compact)) label += planCopy.meter.tier(tier);

  return (
    <div
      className={`rs-storage-meter${compact ? " compact" : ""}${
        nearLimit ? " near-limit" : ""
      }${overLimit ? " over-limit" : ""}`}
      role="meter"
      aria-label={planCopy.meter.label}
      aria-valuemin={0}
      aria-valuemax={limitSeconds !== null ? limitSeconds / 60 : undefined}
      aria-valuenow={Math.floor(usedSeconds / 60)}
      aria-valuetext={label}
    >
      <span className="rs-storage-meter-label">{label}</span>
      {limitSeconds !== null ? (
        <span className="rs-storage-meter-track" aria-hidden="true">
          <span
            className="rs-storage-meter-fill"
            style={{ width: `${Math.round(fraction * 100)}%` }}
          />
        </span>
      ) : null}
    </div>
  );
}
