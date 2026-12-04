// @vitest-environment jsdom
import { act, renderHook } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { AccountPlanResponse, PlanSubscription } from "@/api-client";
import {
  billingReturnReducer,
  checkoutLanded,
  initialBillingReturnPhase,
  pollAfterReturnMs,
  pollIntervalMs,
  rememberCheckout,
  rememberedCheckout,
  useBillingReturn,
  type BillingReturn,
} from "./billingReturn";

const free: AccountPlanResponse = {
  tier: "free",
  clipCount: 37,
  clipLimit: null,
  newClipsLast30Days: 12,
  newClipLimit: null,
  maxClipSeconds: 900,
  storageUsedBytes: 1_000,
  hasTranscripts: false,
  billingEnabled: true,
  canManageBilling: false,
  subscription: null,
  clipsOverLimit: 0,
  overLimitDeletesAt: null,
  freeClipLimit: null,
  overLimitGraceDays: 14,
  canChangePlan: false,
  grantedTier: null,
  usedSeconds: 2_220,
  limitSeconds: 6_000,
  newSecondsLast30Days: 720,
  newSecondsLimit: 12_000,
  minBillableClipSeconds: 10,
  secondsOverLimit: 0,
  freeLimitSeconds: 6_000,
};

const subscription = (
  overrides: Partial<PlanSubscription>,
): PlanSubscription => ({
  status: "active",
  tier: "pro",
  interval: "month",
  currentPeriodEnd: new Date("2026-12-04T12:00:00Z"),
  cancelAtPeriodEnd: false,
  cancelAt: null,
  endedAt: null,
  lookupKey: "pro_monthly",
  scheduledTier: null,
  scheduledInterval: null,
  scheduledAt: null,
  ...overrides,
});

afterEach(() => {
  window.sessionStorage.clear();
  vi.useRealTimers();
});

describe("billingReturn", () => {
  it("confirms checkoutLanded only for a current subscription matching the bought price (or any when unremembered)", () => {
    expect(checkoutLanded(undefined, "pro_monthly")).toBe(false);
    expect(checkoutLanded(free, "pro_monthly")).toBe(false);

    const granted = { ...free, tier: "plus", grantedTier: "plus" };
    expect(checkoutLanded(granted, "pro_monthly")).toBe(false);
    expect(checkoutLanded(granted, null)).toBe(false);

    for (const status of ["canceled", "incomplete_expired", "unpaid"]) {
      const lapsed = {
        ...free,
        subscription: subscription({
          status,
          endedAt: new Date("2026-10-01T00:00:00Z"),
        }),
      };
      expect(checkoutLanded(lapsed, "pro_monthly")).toBe(false);
    }

    for (const status of ["active", "trialing", "past_due"]) {
      const paid = {
        ...free,
        tier: "pro",
        subscription: subscription({ status }),
      };
      expect(checkoutLanded(paid, "pro_monthly")).toBe(true);
    }

    const otherPrice = {
      ...free,
      tier: "plus",
      subscription: subscription({ tier: "plus", lookupKey: "plus_monthly" }),
    };
    expect(checkoutLanded(otherPrice, "pro_monthly")).toBe(false);
    expect(checkoutLanded(otherPrice, null)).toBe(true);
  });

  it("tracks initial phases and reducer transitions including late confirmation after timeout", () => {
    expect(initialBillingReturnPhase("success")).toBe("waiting");
    expect(initialBillingReturnPhase("portal")).toBe("waiting");
    expect(initialBillingReturnPhase("cancelled")).toBe("idle");
    expect(initialBillingReturnPhase(undefined)).toBe("idle");

    expect(billingReturnReducer("waiting", "confirmed")).toBe("confirmed");
    expect(billingReturnReducer("waiting", "timedOut")).toBe("timedOut");
    expect(billingReturnReducer("confirmed", "timedOut")).toBe("confirmed");
    expect(billingReturnReducer("timedOut", "timedOut")).toBe("timedOut");
    expect(billingReturnReducer("timedOut", "confirmed")).toBe("confirmed");
    expect(billingReturnReducer("idle", "confirmed")).toBe("idle");
    expect(billingReturnReducer("idle", "timedOut")).toBe("idle");
  });

  it("polls every 2s via useBillingReturn, stops on confirm or 30s timeout, supports late confirm, and clears sessionStorage", () => {
    vi.useFakeTimers();

    // Case 1: polls every 2s, clears sessionStorage on mount, and stops polling once purchase confirms.
    rememberCheckout("pro_monthly");
    const refetch = vi.fn();
    const hook1 = renderHook(
      ({
        billingReturn,
        plan,
      }: {
        billingReturn: BillingReturn;
        plan: AccountPlanResponse | undefined;
      }) => useBillingReturn(billingReturn, plan, refetch),
      {
        initialProps: { billingReturn: "success" as BillingReturn, plan: free },
      },
    );

    expect(hook1.result.current).toBe("waiting");
    expect(rememberedCheckout()).toBeNull();

    act(() => vi.advanceTimersByTime(pollIntervalMs * 2));
    expect(refetch).toHaveBeenCalledTimes(2);

    hook1.rerender({
      billingReturn: "success",
      plan: { ...free, tier: "pro", subscription: subscription({}) },
    });
    expect(hook1.result.current).toBe("confirmed");

    refetch.mockClear();
    act(() => vi.advanceTimersByTime(pollAfterReturnMs));
    expect(refetch).not.toHaveBeenCalled();
    hook1.unmount();

    // Case 2: times out at 30s, stops polling, then still confirms if plan arrives later.
    rememberCheckout("pro_monthly");
    const refetch2 = vi.fn();
    const hook2 = renderHook(
      ({ plan }: { plan: AccountPlanResponse }) =>
        useBillingReturn("success", plan, refetch2),
      { initialProps: { plan: free } },
    );

    act(() => vi.advanceTimersByTime(pollAfterReturnMs));
    expect(hook2.result.current).toBe("timedOut");
    const callsAtTimeout = refetch2.mock.calls.length;
    expect(callsAtTimeout).toBe(pollAfterReturnMs / pollIntervalMs);

    act(() => vi.advanceTimersByTime(pollIntervalMs * 3));
    expect(refetch2).toHaveBeenCalledTimes(callsAtTimeout);

    hook2.rerender({
      plan: { ...free, tier: "pro", subscription: subscription({}) },
    });
    expect(hook2.result.current).toBe("confirmed");
    hook2.unmount();
  });
});
