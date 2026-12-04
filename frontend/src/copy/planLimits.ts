/**
 * The plan limits copy quotes, mirroring `TierLimits` in `api/Plans/`. The signed-out pages and the
 * terms can't ask `/api/plans`, so they read these; change both together.
 */
export const planLimits = {
  free: { minutes: 100, maxClipSeconds: 900 },
  plus: { minutes: 2_000, maxClipSeconds: 900 },
  pro: { minutes: 10_000, maxClipSeconds: 900 },
  /** Clips shorter than this count as this many seconds toward a plan's minute limit. */
  minBillableClipSeconds: 10,
  /** In any 30 days an account may add this many times the minutes its plan keeps. */
  fairUseMultiple: 2,
} as const;

export const formatCount = (count: number) => count.toLocaleString("en-GB");
