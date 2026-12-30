import {
  type QueryClient,
  hashKey,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { ApiError } from "@/shared/services/apiError";
import { fetchAuthProviders, logout } from "@/shared/services/auth";
import { flagPreviewQueryKey } from "@/shared/services/flagPreview";
import {
  changePlan,
  keepPlan,
  fetchExports,
  fetchOverLimit,
  fetchPlan,
  fetchPlanOffers,
  openBillingPortal,
  setClipKept,
  startCheckout,
  startExport,
} from "@/shared/services/plans";
import {
  deleteAccount,
  fetchLinkedIdentities,
  fetchMe,
  setEmail,
  setColorScheme,
  setUsername,
  unlinkIdentity,
} from "@/shared/services/user";
import type { CurrentUser } from "@/shared/services/user";
import type { ColorScheme } from "@/shared/theme/appearance";

export const currentUserQueryKey = ["user", "me"] as const;
export const planQueryKey = ["user", "me", "plan"] as const;
export const planOffersQueryKey = ["plans"] as const;
export const overLimitQueryKey = ["user", "me", "over-limit"] as const;
export const exportsQueryKey = ["user", "me", "exports"] as const;
export const linkedIdentitiesQueryKey = ["user", "me", "identities"] as const;
export const authProvidersQueryKey = ["auth", "providers"] as const;

/**
 * Forgets the signed-in account. `clear()` alone removes the queries without telling their
 * observers, so the root shell would keep showing the app until a reload; setting the current user
 * to null re-renders it as signed out, and everything else the account owned is then dropped. The flag preview is the
 * browser's rather than the account's, and outlasts the session.
 */
function forgetSignedInUser(queryClient: QueryClient) {
  queryClient.setQueryData(currentUserQueryKey, null);
  const kept = [currentUserQueryKey, flagPreviewQueryKey].map((key) =>
    hashKey(key),
  );
  queryClient.removeQueries({
    predicate: (query) => !kept.includes(query.queryHash),
  });
}

export function useCurrentUser() {
  return useQuery({
    queryKey: currentUserQueryKey,
    queryFn: fetchMe,
    retry: false,
    staleTime: 5 * 60_000,
  });
}

/**
 * Providers offered on the anonymous sign-in page; defaults to the always-on providers while loading. Asked again on
 * returning to the tab, since Apple is behind a flag.
 */
export function useAuthProviders() {
  return useQuery({
    queryKey: authProvidersQueryKey,
    queryFn: fetchAuthProviders,
    retry: false,
    staleTime: 0,
    refetchOnWindowFocus: "always",
  });
}

export function usePlan(enabled = true) {
  return useQuery({
    queryKey: planQueryKey,
    queryFn: fetchPlan,
    enabled,
    retry: false,
    staleTime: 30_000,
  });
}

export function usePlanOffers(enabled = true) {
  return useQuery({
    queryKey: planOffersQueryKey,
    queryFn: fetchPlanOffers,
    enabled,
    retry: false,
    staleTime: 10 * 60_000,
  });
}

export function useOverLimit() {
  return useQuery({
    queryKey: overLimitQueryKey,
    queryFn: fetchOverLimit,
    retry: false,
  });
}

/** Picks or unpicks a clip to keep; the lists and the plan follow. */
export function useSetClipKept() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ clipId, keep }: { clipId: string; keep: boolean }) =>
      setClipKept(clipId, keep),
    onSettled: async () => {
      await queryClient.invalidateQueries({ queryKey: overLimitQueryKey });
    },
  });
}

/** The account's exports; refetched every 5 s while one is being made. */
export function useExports() {
  return useQuery({
    queryKey: exportsQueryKey,
    queryFn: fetchExports,
    retry: false,
    refetchInterval: (query) =>
      query.state.data?.some(
        (e) => e.status === "pending" || e.status === "running",
      )
        ? 5_000
        : false,
  });
}

export function useStartExport() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: startExport,
    onSettled: async () => {
      await queryClient.invalidateQueries({ queryKey: exportsQueryKey });
    },
  });
}

/** Starts Stripe Checkout for a price and sends the browser there. */
export function useStartCheckout() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: startCheckout,
    onSuccess: (url) => {
      window.location.assign(url);
    },
    onError: (error) => {
      // Refused because the account already has a plan (perhaps one just paid for in another tab): show it.
      if (error instanceof ApiError && error.status === 409) {
        void queryClient.invalidateQueries({ queryKey: planQueryKey });
      }
    },
  });
}

/** Changes plan: off to Stripe to confirm an upgrade, or a downgrade scheduled here and shown at once. */
export function useChangePlan() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: changePlan,
    onSuccess: (change) => {
      if (change.url) {
        window.location.assign(change.url);
        return;
      }
      void queryClient.invalidateQueries({ queryKey: planQueryKey });
    },
  });
}

/** Drops a downgrade waiting for the end of the paid period. */
export function useKeepPlan() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: keepPlan,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: planQueryKey });
    },
  });
}

/** Opens Stripe's Customer Portal in this tab. */
export function useOpenBillingPortal() {
  return useMutation({
    mutationFn: openBillingPortal,
    onSuccess: (url) => {
      window.location.assign(url);
    },
  });
}

export function useLinkedIdentities(enabled = true) {
  return useQuery({
    queryKey: linkedIdentitiesQueryKey,
    queryFn: fetchLinkedIdentities,
    enabled,
    retry: false,
    staleTime: 30_000,
  });
}

export function useUnlinkIdentity() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: unlinkIdentity,
    onSuccess: async () => {
      // Unlinking the primary identity changes the account's name and avatar too.
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: linkedIdentitiesQueryKey }),
        queryClient.invalidateQueries({ queryKey: currentUserQueryKey }),
        queryClient.invalidateQueries({ queryKey: planQueryKey }),
      ]);
    },
  });
}

export function useSetEmail() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: setEmail,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: currentUserQueryKey });
    },
  });
}

/**
 * Saves the account's colour scheme. The cached account changes at once, so the shell (which follows it) repaints
 * before the request answers, and goes back if the API refuses it.
 */
export function useSetColorScheme() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: setColorScheme,
    onMutate: async (colorScheme: ColorScheme) => {
      await queryClient.cancelQueries({ queryKey: currentUserQueryKey });
      const previous = queryClient.getQueryData<CurrentUser | null>(
        currentUserQueryKey,
      );
      if (previous) {
        queryClient.setQueryData<CurrentUser>(currentUserQueryKey, {
          ...previous,
          colorScheme,
        });
      }
      return { previous };
    },
    onError: (_error, _colorScheme, context) => {
      if (context?.previous) {
        queryClient.setQueryData(currentUserQueryKey, context.previous);
      }
    },
  });
}

export function useSetUsername() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: setUsername,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: currentUserQueryKey });
    },
  });
}

export function useLogout() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: logout,
    onSuccess: () => {
      forgetSignedInUser(queryClient);
    },
  });
}

export function useDeleteAccount() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: deleteAccount,
    onSuccess: () => {
      // The session is gone along with the account, so nothing cached belongs to anyone any more.
      forgetSignedInUser(queryClient);
    },
  });
}
