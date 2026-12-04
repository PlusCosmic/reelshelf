// @vitest-environment jsdom
import type { ReactNode } from "react";
import {
  act,
  cleanup,
  fireEvent,
  render,
  screen,
} from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type {
  AccountPlanResponse,
  PlanOffer,
  PlanSubscription,
} from "@/api-client";
import { planCopy } from "@/copy/plan";
import { ApiError } from "@/shared/services/apiError";
import { PlanSettings } from "./PlanSettings";

const mocks = vi.hoisted(() => ({
  plan: undefined as unknown,
  planError: false,
  offers: undefined as unknown,
  checkout: vi.fn(),
  checkoutError: null as unknown,
  portal: vi.fn(),
  portalError: false,
  changePlan: vi.fn(),
  changePlanError: null as unknown,
  keep: vi.fn(),
  keepError: false,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <a>{children}</a>,
}));

vi.mock("@/hooks/queries", () => ({
  usePlan: () => ({
    data: mocks.plan,
    isError: mocks.planError,
    refetch: vi.fn(),
  }),
  usePlanOffers: () => ({ data: mocks.offers }),
  useStartCheckout: () => ({
    mutate: mocks.checkout,
    isPending: false,
    error: mocks.checkoutError,
  }),
  useChangePlan: () => ({
    mutate: mocks.changePlan,
    isPending: false,
    error: mocks.changePlanError,
  }),
  useKeepPlan: () => ({
    mutate: mocks.keep,
    isPending: false,
    isError: mocks.keepError,
  }),
  useOpenBillingPortal: () => ({
    mutate: mocks.portal,
    isPending: false,
    isError: mocks.portalError,
  }),
}));

const CHECKOUT_KEY = "reelshelf.billing.checkoutLookupKey";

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
  usedSeconds: 2_220, // 37 min
  limitSeconds: 6_000, // 100 min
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
  tier: "plus",
  interval: "month",
  currentPeriodEnd: new Date("2026-11-24T12:00:00Z"),
  cancelAtPeriodEnd: false,
  cancelAt: null,
  endedAt: null,
  lookupKey: "plus_monthly",
  scheduledTier: null,
  scheduledInterval: null,
  scheduledAt: null,
  ...overrides,
});

const offers: PlanOffer[] = [
  {
    tier: "free",
    clipLimit: null,
    maxClipSeconds: 900,
    newClipLimit: null,
    hasTranscripts: false,
    prices: [],
    limitSeconds: 6_000,
    newSecondsLimit: 12_000,
    minBillableClipSeconds: 10,
  },
  {
    tier: "plus",
    clipLimit: null,
    maxClipSeconds: 900,
    newClipLimit: null,
    hasTranscripts: false,
    prices: [
      {
        lookupKey: "plus_monthly",
        interval: "month",
        unitAmount: 300,
        currency: "gbp",
      },
      {
        lookupKey: "plus_yearly",
        interval: "year",
        unitAmount: 3000,
        currency: "gbp",
      },
    ],
    limitSeconds: 120_000,
    newSecondsLimit: 240_000,
    minBillableClipSeconds: 10,
  },
  {
    tier: "pro",
    clipLimit: null,
    maxClipSeconds: 900,
    newClipLimit: null,
    hasTranscripts: true,
    prices: [
      {
        lookupKey: "pro_monthly",
        interval: "month",
        unitAmount: 800,
        currency: "gbp",
      },
      {
        lookupKey: "pro_yearly",
        interval: "year",
        unitAmount: 8000,
        currency: "gbp",
      },
    ],
    limitSeconds: 600_000,
    newSecondsLimit: 1_200_000,
    minBillableClipSeconds: 10,
  },
];

afterEach(() => {
  cleanup();
  window.sessionStorage.clear();
  mocks.plan = undefined;
  mocks.planError = false;
  mocks.offers = undefined;
  mocks.checkoutError = null;
  mocks.portalError = false;
  mocks.changePlanError = null;
  mocks.keepError = false;
  vi.clearAllMocks();
});

function alerts() {
  return document.querySelectorAll(".ui-notice");
}

describe("PlanSettings", () => {
  it("shows a free account its minute usage and yearly-first upgrade cards, remembering checkout in sessionStorage", () => {
    mocks.plan = free;
    mocks.offers = offers;
    render(<PlanSettings billingReturn={undefined} />);

    expect(screen.getByRole("heading", { name: "Free" })).toBeTruthy();
    expect(screen.getByText("37 of 100 min")).toBeTruthy();
    expect(screen.getByText("Clips up to 15 min long")).toBeTruthy();
    expect(screen.getByText("£0")).toBeTruthy();
    expect(screen.getByText("£2.50/mo · 2 months free")).toBeTruthy();
    expect(screen.getByText("100 min")).toBeTruthy();
    expect(screen.getByText("2,000 min")).toBeTruthy();
    expect(screen.getByText("10,000 min")).toBeTruthy();
    expect(screen.getByText("Current plan")).toBeTruthy();
    expect(screen.getByText("Best value")).toBeTruthy();
    expect(alerts()).toHaveLength(0);

    fireEvent.click(screen.getByRole("button", { name: "Upgrade to Plus" }));
    expect(mocks.checkout).toHaveBeenCalledWith("plus_yearly");
    expect(window.sessionStorage.getItem(CHECKOUT_KEY)).toBe("plus_yearly");

    fireEvent.click(screen.getByRole("button", { name: "Monthly" }));
    fireEvent.click(screen.getByRole("button", { name: "Upgrade to Plus" }));
    expect(mocks.checkout).toHaveBeenLastCalledWith("plus_monthly");
    expect(window.sessionStorage.getItem(CHECKOUT_KEY)).toBe("plus_monthly");
  });

  it("names a granted plan as granted and still offers the plans above it", () => {
    mocks.plan = {
      ...free,
      tier: "plus",
      limitSeconds: 120_000,
      grantedTier: "plus",
    };
    mocks.offers = offers;
    render(<PlanSettings billingReturn={undefined} />);

    expect(
      screen.getByRole("heading", { name: "Plus · given by Reelshelf" }),
    ).toBeTruthy();
    expect(screen.getByText("Current plan")).toBeTruthy();
    expect(
      screen.queryByRole("button", { name: "Upgrade to Plus" }),
    ).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Upgrade to Pro" }));
    expect(mocks.checkout).toHaveBeenCalledWith("pro_yearly");
  });

  it("warns when nearly full, offering an upgrade only when a higher paid plan exists", () => {
    mocks.offers = offers;
    mocks.plan = { ...free, usedSeconds: 5_580 }; // 93 min of 100 min
    const { unmount } = render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByText("Your library is nearly full.")).toBeTruthy();
    expect(
      screen.getByText(
        /At 100 min you'll need to delete some or upgrade to add more/,
      ),
    ).toBeTruthy();
    unmount();

    mocks.plan = {
      ...free,
      tier: "pro",
      limitSeconds: 600_000,
      usedSeconds: 564_000, // 9,400 min of 10,000 min
    };
    render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByText("Your library is nearly full.")).toBeTruthy();
    expect(
      screen.getByText(
        /At 10,000 min you'll need to delete some to add more\./,
      ),
    ).toBeTruthy();
  });

  it("hides upgrade cards for unlimited and billing-off accounts while keeping Manage billing for subscribers", () => {
    mocks.offers = offers;
    mocks.plan = {
      ...free,
      tier: "unlimited",
      limitSeconds: null,
      newSecondsLimit: null,
      maxClipSeconds: null,
    };
    const u1 = render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByText("37 min")).toBeTruthy();
    expect(screen.queryByRole("button", { name: /Upgrade/ })).toBeNull();
    u1.unmount();

    mocks.plan = { ...free, billingEnabled: false };
    const u2 = render(<PlanSettings billingReturn={undefined} />);
    expect(screen.queryByRole("button", { name: /Upgrade/ })).toBeNull();
    u2.unmount();

    mocks.plan = {
      ...free,
      tier: "plus",
      limitSeconds: 120_000,
      billingEnabled: false,
      canManageBilling: true,
      canChangePlan: false,
      subscription: subscription({}),
    };
    render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByRole("button", { name: "Manage billing" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: /Upgrade|Switch/ })).toBeNull();
  });

  it("shows a subscriber's renewal date and Manage billing instead of checkout cards", () => {
    mocks.plan = {
      ...free,
      tier: "plus",
      limitSeconds: 120_000,
      canManageBilling: true,
      subscription: subscription({ interval: "year" }),
    };
    mocks.offers = offers;
    render(<PlanSettings billingReturn={undefined} />);

    expect(screen.getByRole("heading", { name: "Plus, yearly" })).toBeTruthy();
    expect(screen.getByText(/Renews on/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: /Upgrade/ })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Manage billing" }));
    expect(mocks.portal).toHaveBeenCalled();
  });

  it("warns on ending and lapsed over-limit plans with Keep/Resubscribe actions", () => {
    mocks.offers = offers;
    mocks.plan = {
      ...free,
      tier: "pro",
      usedSeconds: 109_200, // 1,820 min -> 1,720 min over Free's 100 min
      limitSeconds: 600_000,
      canManageBilling: true,
      subscription: subscription({
        tier: "pro",
        cancelAtPeriodEnd: true,
        currentPeriodEnd: new Date("2027-03-02T12:00:00Z"),
      }),
    };
    const { unmount } = render(<PlanSettings billingReturn={undefined} />);
    expect(
      screen.getByText(
        /Free keeps 100 min, so when Pro ends on .* you'll have 1,720 min over\./,
      ),
    ).toBeTruthy();
    expect(screen.getByText(/deleted 14 days later/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Keep Pro" }));
    expect(mocks.portal).toHaveBeenCalled();
    expect(screen.queryByRole("button", { name: "Manage billing" })).toBeNull();
    unmount();

    mocks.plan = {
      ...free,
      usedSeconds: 7_800, // 130 min
      secondsOverLimit: 1_800, // 30 min over
      overLimitDeletesAt: new Date("2026-11-06T12:00:00Z"),
      canManageBilling: true,
      subscription: subscription({
        status: "canceled",
        endedAt: new Date("2026-10-23T12:00:00Z"),
      }),
    };
    render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByText(/30 min of clips will be deleted on/)).toBeTruthy();
    expect(screen.getByText("Choose clips to keep")).toBeTruthy();
    expect(
      screen.getByRole("button", { name: "Resubscribe to Plus" }),
    ).toBeTruthy();
  });

  it("explains past_due payment retries and combines unpaid/over-limit warnings into one alert", () => {
    mocks.plan = {
      ...free,
      tier: "plus",
      usedSeconds: 24_720, // 412 min -> 312 min over Free's 100 min
      limitSeconds: 120_000,
      canManageBilling: true,
      subscription: subscription({ status: "past_due" }),
    };
    const { unmount } = render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByText(/didn't go through/)).toBeTruthy();
    expect(
      screen.getByText(/the 312 min over them will be deleted 14 days later/),
    ).toBeTruthy();
    fireEvent.click(
      screen.getByRole("button", { name: "Update payment method" }),
    );
    expect(mocks.portal).toHaveBeenCalled();
    unmount();

    mocks.plan = {
      ...free,
      usedSeconds: 24_720,
      canManageBilling: true,
      secondsOverLimit: 18_720, // 312 min
      overLimitDeletesAt: new Date("2026-11-07T12:00:00Z"),
      subscription: subscription({ status: "unpaid", currentPeriodEnd: null }),
    };
    render(<PlanSettings billingReturn={undefined} />);
    expect(alerts()).toHaveLength(1);
    expect(
      screen.getByText(/312 min of clips will be deleted on/),
    ).toBeTruthy();
    expect(
      screen.getByText(/Plus is on hold because a payment failed/),
    ).toBeTruthy();
    expect(
      screen.getByRole("button", { name: "Update payment method" }),
    ).toBeTruthy();
    expect(screen.getByText("Choose clips to keep")).toBeTruthy();
  });

  it("handles checkout return confirmation, cancelled sessionStorage cleanup, and quiet portal returns", () => {
    mocks.offers = offers;
    // Granted tier and lapsed subscription keep confirming without showing Upgrade cards.
    mocks.plan = { ...free, tier: "plus", grantedTier: "plus" };
    const u1 = render(<PlanSettings billingReturn="success" />);
    expect(screen.getByText("Confirming your payment…")).toBeTruthy();
    expect(screen.queryByRole("button", { name: /Upgrade/ })).toBeNull();
    u1.unmount();

    mocks.plan = {
      ...free,
      subscription: subscription({
        status: "canceled",
        endedAt: new Date("2026-10-01T00:00:00Z"),
      }),
    };
    const u2 = render(<PlanSettings billingReturn="success" />);
    expect(screen.getByText("Confirming your payment…")).toBeTruthy();
    u2.unmount();

    // Bought subscription lands -> confirms tier and clears remembered lookup key.
    window.sessionStorage.setItem(CHECKOUT_KEY, "pro_monthly");
    mocks.plan = {
      ...free,
      tier: "pro",
      grantedTier: "plus",
      canManageBilling: true,
      subscription: subscription({ tier: "pro", lookupKey: "pro_monthly" }),
    };
    const u3 = render(<PlanSettings billingReturn="success" />);
    expect(screen.getByText("You're on Pro now.")).toBeTruthy();
    expect(window.sessionStorage.getItem(CHECKOUT_KEY)).toBeNull();
    u3.unmount();

    // Cancelled return shows banner and clears remembered lookup key.
    window.sessionStorage.setItem(CHECKOUT_KEY, "plus_yearly");
    mocks.plan = free;
    const u4 = render(<PlanSettings billingReturn="cancelled" />);
    expect(
      screen.getByText(planCopy.returnBanner.cancelled.title),
    ).toBeTruthy();
    expect(window.sessionStorage.getItem(CHECKOUT_KEY)).toBeNull();
    u4.unmount();

    // Portal return stays quiet.
    mocks.plan = { ...free, subscription: subscription({}) };
    render(<PlanSettings billingReturn="portal" />);
    expect(screen.queryByText(/Confirming|You're on/)).toBeNull();
  });

  it("gives up confirming a checkout payment after a fixed 30s window", () => {
    vi.useFakeTimers();
    try {
      mocks.offers = offers;
      mocks.plan = free;
      render(<PlanSettings billingReturn="success" />);
      act(() => vi.advanceTimersByTime(29_000));
      expect(screen.getByText("Confirming your payment…")).toBeTruthy();
      act(() => vi.advanceTimersByTime(1_000));
      expect(
        screen.getByText(
          "Your payment is taking longer than usual to confirm.",
        ),
      ).toBeTruthy();
      expect(screen.queryByRole("button", { name: /Upgrade/ })).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it("lets subscribers upgrade directly and confirms downgrades with their minute-limit impact", () => {
    mocks.offers = offers;
    mocks.plan = {
      ...free,
      tier: "plus",
      limitSeconds: 120_000,
      canManageBilling: true,
      canChangePlan: true,
      subscription: subscription({}),
    };
    const { unmount } = render(<PlanSettings billingReturn={undefined} />);

    expect(screen.getByText("Current plan")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Upgrade to Pro" }));
    expect(mocks.changePlan).toHaveBeenCalledWith("pro_monthly");
    fireEvent.click(screen.getByRole("button", { name: "Yearly" }));
    fireEvent.click(screen.getByRole("button", { name: "Switch to yearly" }));
    expect(mocks.changePlan).toHaveBeenLastCalledWith("plus_yearly");
    expect(mocks.checkout).not.toHaveBeenCalled();
    unmount();

    mocks.changePlan.mockClear();
    mocks.plan = {
      ...free,
      tier: "pro",
      usedSeconds: 169_200, // 2,820 min -> 820 min over Plus's 2,000 min
      limitSeconds: 600_000,
      canManageBilling: true,
      canChangePlan: true,
      subscription: subscription({
        tier: "pro",
        interval: "year",
        lookupKey: "pro_yearly",
        currentPeriodEnd: new Date("2027-03-02T12:00:00Z"),
      }),
    };
    render(<PlanSettings billingReturn={undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Switch to Plus" }));
    expect(mocks.changePlan).not.toHaveBeenCalled();
    expect(
      screen.getByText(/Switch to Plus \(yearly\) on .*2027\?/),
    ).toBeTruthy();
    expect(
      screen.getByText(/820 min will then be over its limit of 2,000 min/),
    ).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: /^Switch on / }));
    expect(mocks.changePlan.mock.calls[0][0]).toBe("plus_yearly");
  });

  it("shows a scheduled downgrade and lets the subscriber keep their current plan", () => {
    mocks.plan = {
      ...free,
      tier: "pro",
      usedSeconds: 169_200, // 2,820 min
      limitSeconds: 600_000,
      canManageBilling: true,
      canChangePlan: true,
      subscription: subscription({
        tier: "pro",
        lookupKey: "pro_monthly",
        scheduledTier: "plus",
        scheduledInterval: "month",
        scheduledAt: new Date("2026-11-24T12:00:00Z"),
      }),
    };
    mocks.offers = offers;
    render(<PlanSettings billingReturn={undefined} />);

    expect(
      screen.getByText(
        /Switches to Plus \(monthly\) on .*You keep Pro until then\./,
      ),
    ).toBeTruthy();
    expect(
      screen.getByText(
        /Plus keeps 2,000 min, so from .* you'll have 820 min over\./,
      ),
    ).toBeTruthy();
    expect(screen.getByText(/^From /)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Keep Pro" }));
    expect(mocks.keep).toHaveBeenCalled();
  });

  it("renders error notices for plan load, portal, keep, and ApiError vs generic checkout/change errors", () => {
    mocks.plan = undefined;
    mocks.planError = true;
    const u1 = render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByText(planCopy.settings.loadFailed)).toBeTruthy();
    u1.unmount();

    mocks.planError = false;
    mocks.plan = free;
    mocks.offers = offers;
    mocks.portalError = true;
    mocks.keepError = true;
    mocks.checkoutError = new ApiError("Card required", 409, "conflict");
    const u2 = render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByText(planCopy.settings.portalFailed)).toBeTruthy();
    expect(screen.getByText(planCopy.settings.keepFailed)).toBeTruthy();
    expect(screen.getByText("Card required")).toBeTruthy();
    u2.unmount();

    // Generic (non-ApiError) failure uses fallback copy.
    mocks.portalError = false;
    mocks.keepError = false;
    mocks.checkoutError = new Error("network down");
    render(<PlanSettings billingReturn={undefined} />);
    expect(screen.getByText(planCopy.offers.checkoutFailed)).toBeTruthy();
  });
});
