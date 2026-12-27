import { createUserApi } from "./apiClients";

/**
 * Every feature flag the frontend checks (ADR-0009), mirroring `FeatureFlagKeys` in the API. A flag is temporary:
 * removing its key here makes every `useFeature` call for it a type error, so the gated code goes with it.
 * Add a key here and in `FeatureFlagKeys.All` together.
 */
export const featureFlagKeys = [
  /** Buying a paid plan; the API folds it into `billing_enabled` and the plans' prices, so nothing checks it here yet. */
  "paid-plans",
  /** The desktop uploader: /device, Settings → Devices and the links to its Store listing (ADR-0010). */
  "desktop-uploader",
  /** Searching the library by description (ADR-0005); only plans with transcripts can use it, whatever the flag says. */
  "clip-search",
  /** The monitor app's operations endpoints (/api/admin/ops/), for Admins only; nothing in the site checks it. */
  "ops-monitor",
  /** Streaming transcode: upload container header parts first and start encoding before remaining parts finish. */
  "streaming-transcode",
  /** Sign in with Apple on the web: gates linking Apple in Settings per account and Apple on /sign-in once global. */
  "apple-sign-in",
  /** The iOS and Android apps: signing in to them, and Settings → Devices listing the phones signed in. */
  "mobile-app",
  /** The refreshed library: the shelf in wood, and the clip list headed by night rather than by month. */
  "library-refresh",
  /** The refreshed landing page. Its visitors are signed out, so it goes by the landing shelf's answer, not this list. */
  "landing-refresh",
] as const;

export type FeatureFlagKey = (typeof featureFlagKeys)[number];

/** The keys of the flags on for the signed-in account; the API alone decides, so the browser can't turn one on. */
export async function fetchFeatures(): Promise<string[]> {
  const features = await createUserApi().getMyFeatures();
  return features.enabled;
}

/** Off until the flags have loaded, and off if they can't be: a flagged feature never flashes in and out. */
export function isFeatureOn(
  enabled: readonly string[] | undefined,
  key: FeatureFlagKey,
): boolean {
  return enabled?.includes(key) ?? false;
}
