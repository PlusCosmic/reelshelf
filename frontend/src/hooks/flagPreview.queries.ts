import {
  type QueryClient,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import {
  clearFlagPreview,
  fetchFlagPreview,
  flagPreviewQueryKey,
  setFlagPreview,
} from "@/shared/services/flagPreview";
import {
  authProvidersQueryKey,
  planOffersQueryKey,
  planQueryKey,
} from "./auth.queries";
import { featuresQueryKey } from "./featureFlags.queries";
import { landingShelfQueryKey } from "./landingShelf.queries";

/**
 * This browser's flag preview. Everyone asks, since only the API can read the cookie, and all but an admin previewing
 * hear that there is none. Asked again on returning to the tab, as another tab may have changed it.
 */
export function useFlagPreview() {
  return useQuery({
    queryKey: flagPreviewQueryKey,
    queryFn: fetchFlagPreview,
    retry: false,
    refetchOnWindowFocus: "always",
  });
}

/** Everything the API answers differently by flag: the flags, and what it works out from them. */
function refetchFlagged(queryClient: QueryClient) {
  return Promise.all(
    [
      flagPreviewQueryKey,
      featuresQueryKey,
      authProvidersQueryKey,
      landingShelfQueryKey,
      // paid-plans reaches the page through these rather than by its key.
      planQueryKey,
      planOffersQueryKey,
    ].map((queryKey) => queryClient.invalidateQueries({ queryKey })),
  );
}

export function useSetFlagPreview() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: setFlagPreview,
    onSuccess: () => refetchFlagged(queryClient),
  });
}

export function useClearFlagPreview() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: clearFlagPreview,
    onSuccess: () => refetchFlagged(queryClient),
  });
}
