import { useQuery } from "@tanstack/react-query";
import {
  fetchFeatures,
  isFeatureOn,
  type FeatureFlagKey,
} from "@/shared/services/featureFlags";

export const featuresQueryKey = ["user", "me", "features"] as const;

/**
 * The flags on for the signed-in account. Only for the signed-in app, never the landing page. A change of flag
 * shows on returning to the tab, as soon as the API has it.
 */
export function useFeatures(enabled = true) {
  return useQuery({
    queryKey: featuresQueryKey,
    queryFn: fetchFeatures,
    enabled,
    retry: false,
    staleTime: 0,
    refetchOnWindowFocus: "always",
  });
}

/** Whether a flag is on for the signed-in account; false while loading or when the flags can't be read. */
export function useFeature(key: FeatureFlagKey): boolean {
  const { data } = useFeatures();
  return isFeatureOn(data, key);
}
