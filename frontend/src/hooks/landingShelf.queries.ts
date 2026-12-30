import { useQuery } from "@tanstack/react-query";
import { fetchLandingShelf } from "@/shared/services/landingShelf";

export const landingShelfQueryKey = ["landing-shelf"] as const;

/** The popular games the landing page's shelf picks from. The API refreshes them daily. */
export function useLandingShelf() {
  return useQuery({
    queryKey: landingShelfQueryKey,
    queryFn: fetchLandingShelf,
    // The page reads it in more than one place, so not on every mount.
    staleTime: 30_000,
    // Whether the refreshed page is on can change while the tab is away. The games are the same all day, and the same
    // answer keeps its identity in the cache, so the shelf keeps the dozen it picked.
    refetchOnWindowFocus: "always",
    retry: false,
  });
}
