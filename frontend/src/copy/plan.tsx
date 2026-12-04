import type { ReactNode } from "react";
import { plural } from "./plural";

/** Counts here follow the browser's locale, as the plan's own numbers always have. */
const count = (value: number) => value.toLocaleString();

/** "1 clip", "1,000 clips". */
const clipCount = (value: number) =>
  value === 1 ? "1 clip" : `${count(value)} clips`;

/** "100 min", "2,000 min". */
const minutes = (value: number) => `${count(value)} min`;

/** Formats a used total in seconds for meters and messages (never reads "100" while still under 100 min). */
const usedMinutesNumber = (seconds: number) => {
  if (seconds <= 0) return "0";
  if (seconds < 60) return "< 1";
  return count(Math.floor(seconds / 60));
};

/** Formats an excess in seconds as whole minutes, rounding up so any positive excess is at least "1 min". */
const overMinutesNumber = (overSeconds: number) =>
  Math.max(1, Math.ceil(overSeconds / 60));

/** "4m 12s", "6 s", "15 min". */
const clipDuration = (seconds: number) => {
  const whole = Math.max(0, Math.round(seconds));
  if (whole < 60) return `${whole} s`;
  const m = Math.floor(whole / 60);
  const s = whole % 60;
  return s === 0 ? `${m} min` : `${m}m ${s}s`;
};

/** "yearly" or "monthly", for a billing interval (`year`, `month`). */
const intervalAdjective = (interval: string | null | undefined) =>
  interval === "year" ? "yearly" : "monthly";

/** "year" or "month", for a billing interval (`year`, `month`). */
const intervalNoun = (interval: string) =>
  interval === "year" ? "year" : "month";

const deletedLater = (days: number | null, on: string | null, tier: string) =>
  `They'll be deleted ${days} days later, on ${on}, unless you keep ${tier}.`;
const blockedUnlessKept = (tier: string) =>
  `You won't be able to add clips until you're back within it, unless you keep ${tier}.`;

/** Settings → Plan, the plan meter and the /plan page. */
export const planCopy = {
  tierNames: {
    free: "Free",
    plus: "Plus",
    pro: "Pro",
    unlimited: "Unlimited",
  } as Record<string, string>,
  /** "15 min", "15 min 30 s", "45 s". */
  clipLength: {
    minutes: (mins: number) => `${mins} min`,
    minutesSeconds: (mins: number, secs: number) => `${mins} min ${secs} s`,
    seconds: (secs: number) => `${secs} s`,
  },
  clipCount,
  clipDuration,
  minutes,
  usedMinutesNumber,
  overMinutesNumber,
  intervalAdjective,

  /** The meter of minutes kept against the plan's limit. */
  meter: {
    label: "Minutes kept",
    noLimit: (usedSeconds: number) => `${usedMinutesNumber(usedSeconds)} min`,
    overCompact: (usedSeconds: number, overSeconds: number) =>
      `${usedMinutesNumber(usedSeconds)} min · ${minutes(overMinutesNumber(overSeconds))} over the limit`,
    over: (
      usedSeconds: number,
      overSeconds: number,
      tier: string,
      limitSeconds: number,
    ) =>
      `${usedMinutesNumber(usedSeconds)} min, ${minutes(overMinutesNumber(overSeconds))} over ${tier}'s limit of ${minutes(limitSeconds / 60)}`,
    ofLimit: (usedSeconds: number, limitSeconds: number) =>
      `${usedMinutesNumber(usedSeconds)} of ${minutes(limitSeconds / 60)}`,
    nearlyFull: " · nearly full",
    tier: (tier: string) => ` · ${tier}`,
  },

  /** Settings → Plan. */
  settings: {
    loadFailed: "Your plan didn't load. Refresh to try again.",
    title: {
      subscribed: (tier: string, interval: string | null | undefined) =>
        `${tier}, ${intervalAdjective(interval)}`,
      granted: (tier: string) => `${tier} · given by Reelshelf`,
    },
    clipsUpTo: (length: string) => `Clips up to ${length} long`,
    anyLength: "Clips of any length",
    chooseClipsToKeep: "Choose clips to keep",
    keep: (tier: string) => `Keep ${tier}`,
    manageBilling: "Manage billing",
    billingHistory: "Billing history",
    portalHint: "Opens Stripe's billing portal",
    portalFailed: "Billing couldn't be opened. Try again.",
    keepFailed: "Your plan couldn't be kept. Try again.",
    /** Stands in for the tier's name when the subscription doesn't say. */
    yourPlan: "your plan",
    /** "Plus (monthly)". */
    planName: (tier: string, interval: string) =>
      `${tier} (${intervalAdjective(interval)})`,
  },

  /** When the plan renews or ends. */
  subscription: {
    unlimited: "Unlimited clips of any length.",
    endsOn: (on: string, tier: string) =>
      `Ends on ${on}. You keep ${tier} until then.`,
    renewsOn: (on: string) => `Renews on ${on}.`,
    endedOn: (tier: string, on: string) => `${tier} ended on ${on}.`,
    switchesBilling: (interval: string | null | undefined, on: string | null) =>
      `Switches to ${intervalAdjective(interval)} billing on ${on}.`,
    switchesTo: (plan: string, on: string | null, tier: string) =>
      `Switches to ${plan} on ${on}. You keep ${tier} until then.`,
  },

  /** The one thing the account most needs to know, if anything. */
  alerts: {
    updatePaymentMethod: "Update payment method",
    overDeletesOn: (overSeconds: number, on: string) =>
      `${minutes(overMinutesNumber(overSeconds))} of clips will be deleted on ${on}.`,
    overLimit: (overSeconds: number) =>
      `${minutes(overMinutesNumber(overSeconds))} of clips are over your plan's limit.`,
    paymentProblemOver: (pastDue: boolean, tier: string) =>
      `${
        pastDue
          ? `Your last payment for ${tier} didn't go through.`
          : `${tier} is on hold because a payment failed, so you're on Free's limits.`
      } Update your payment method to keep them, or choose which clips to keep.`,
    pastDue: {
      title: (tier: string) =>
        `Your last payment for ${tier} didn't go through.`,
      body: (tier: string, cost: string) =>
        `We'll try your card again. If that fails too, ${tier} ends and you'll be on Free's limits${cost}. Update your payment method to keep ${tier}.`,
      deletedLater: (overSeconds: number, days: number) =>
        `, and the ${minutes(overMinutesNumber(overSeconds))} over them will be deleted ${days} days later`,
      cantAdd: (overSeconds: number) =>
        `, and you can't add clips while ${minutes(overMinutesNumber(overSeconds))} are over them`,
    },
    onHold: {
      title: (tier: string) => `${tier} is on hold because a payment failed.`,
      body: "You're on Free's limits until you update your payment method.",
    },
    over: {
      deletes: (limitSeconds: number, canUpgrade: boolean) =>
        `Your plan keeps ${minutes(limitSeconds / 60)} of clips. Choose which to keep and download the rest${
          canUpgrade ? ", or pick a plan below to keep them all" : ""
        }.`,
      blocked: (limitSeconds: number) =>
        `Your plan keeps ${minutes(limitSeconds / 60)} of clips, so you can't add more until you're back within it.`,
    },
    scheduled: {
      title: (
        plan: string,
        on: string | null,
        overSeconds: number,
        limitSeconds: number,
      ) =>
        `${plan} keeps ${minutes(limitSeconds / 60)}, so from ${on} you'll have ${minutes(overMinutesNumber(overSeconds))} over.`,
      deletedLater,
      blocked: blockedUnlessKept,
    },
    ending: {
      title: (
        tier: string,
        on: string | null,
        overSeconds: number,
        freeLimitSeconds: number,
      ) =>
        `Free keeps ${minutes(freeLimitSeconds / 60)}, so when ${tier} ends on ${on} you'll have ${minutes(overMinutesNumber(overSeconds))} over.`,
      deletedLater,
      blocked: blockedUnlessKept,
    },
    full: {
      title: "Your library is full.",
      nearlyTitle: "Your library is nearly full.",
      deleteOrUpgrade: "delete some or upgrade",
      deleteSome: "delete some",
      body: (way: string) => `You can't add clips until you ${way}.`,
      nearlyBody: (usedSeconds: number, limitSeconds: number, way: string) =>
        `You've used ${usedMinutesNumber(usedSeconds)} of ${minutes(limitSeconds / 60)}. At ${minutes(limitSeconds / 60)} you'll need to ${way} to add more.`,
    },
  },

  /** Coming back from Checkout. */
  returnBanner: {
    cancelled: {
      title: "Checkout was cancelled.",
      body: "Nothing was charged.",
    },
    upgraded: {
      title: (tier: string) => `You're on ${tier} now.`,
      body: "Thanks for subscribing.",
    },
    slow: {
      title: "Your payment is taking longer than usual to confirm.",
      body: "Refresh in a minute. If your plan still hasn't changed, email us before trying again.",
    },
    confirming: {
      title: "Confirming your payment…",
      body: "This usually takes a few seconds.",
    },
  },

  /** The plan cards. */
  offers: {
    changeFailed: "Your plan couldn't be changed. Try again.",
    checkoutFailed: "Checkout couldn't be started. Try again.",
    currentPlan: "Current plan",
    upgradeTo: (tier: string) => `Upgrade to ${tier}`,
    resubscribeTo: (tier: string) => `Resubscribe to ${tier}`,
    switchTo: (tier: string) => `Switch to ${tier}`,
    switchToInterval: (interval: string) =>
      `Switch to ${intervalAdjective(interval)}`,
    from: (on: string | null) => `From ${on}`,
    billingPeriod: "Billing period",
    interval: { year: "Yearly", month: "Monthly" },
    bestValue: "Best value",
    noCard: "No card needed",
    billedMonthly: "Billed monthly",
    perMonth: (price: string) => `${price}/mo`,
    perMonthFree: (price: string, months: number) =>
      `${price}/mo · ${plural(months, "month", "months")} free`,
    price: (price: string, interval: string) =>
      `${price} / ${intervalNoun(interval)}`,
    notAvailable: "Not available",
    minuteLimit: (limitSeconds: number) => minutes(limitSeconds / 60),
    unlimitedClips: "Unlimited clips",
    upTo: (length: string) => `Up to ${length} each`,
    anyLength: "Any length",
    included: (minBillableSeconds: number) =>
      `Every plan includes legend detection for Apex Legends clips. Clips shorter than ${minBillableSeconds} s count as ${minBillableSeconds} s.`,
    changeFootnote: (switchesOn: string | null) =>
      `Upgrades are charged now, less what's left of your current plan. Moving to a smaller plan, or to monthly, waits until ${switchesOn ?? "your plan renews"}. `,
    pricesFootnote: (currency: string, checkout: boolean) =>
      `Prices are in ${currency}${checkout ? "; Checkout shows your own currency where it can" : ""}. Plans are sold by Stripe through Link, so charges show as LINK.COM* REELSHELF.`,
  },

  /** Confirming a downgrade, which waits for the end of the paid period. */
  downgrade: {
    title: (plan: string, on: string | null) =>
      `Switch to ${plan}${on ? ` on ${on}` : ""}?`,
    body: (current: string, price: string, interval: string, cost: string) =>
      `You keep ${current} until then, and pay ${price} a ${intervalNoun(interval)} from then on.${cost}`,
    deletedLater: (overSeconds: number, limitSeconds: number, days: number) =>
      ` ${minutes(overMinutesNumber(overSeconds))} will then be over its limit of ${minutes(limitSeconds / 60)}, and deleted ${days} days later unless you switch back.`,
    blocked: (overSeconds: number, limitSeconds: number) =>
      ` ${minutes(overMinutesNumber(overSeconds))} will then be over its limit of ${minutes(limitSeconds / 60)}, so you won't be able to add clips until you're back within it.`,
    confirm: (on: string | null) => `Switch${on ? ` on ${on}` : ""}`,
  },

  /** The /plan page: clips over the limit, picked clips and downloads. */
  page: {
    eyebrow: "Plan",
    overTitle: (overSeconds: number) => (
      <>
        <em>{minutes(overMinutesNumber(overSeconds))}</em> over your plan's
        limit.
      </>
    ),
    title: "Your clips and downloads.",
    loadFailed: "Your clips couldn't be loaded. Refresh to try again.",
    overIntro: (
      limitSeconds: number | null | undefined,
      overCount: number,
      overSeconds: number,
      deletesOn: string | null,
      /** The link to Settings, or null when no plan that can be bought keeps more minutes. */
      upgradeLink: ReactNode | null,
    ) => (
      <>
        Your plan keeps {limitSeconds != null ? minutes(limitSeconds / 60) : ""}{" "}
        of clips.{" "}
        {deletesOn
          ? `The ${clipCount(overCount)} below (${minutes(overMinutesNumber(overSeconds))}) will be deleted on ${deletesOn}, and we'll email you a download of them first.`
          : `The ${clipCount(overCount)} below (${minutes(overMinutesNumber(overSeconds))}) are over the limit, so you can't add more until you're back within it.`}{" "}
        {upgradeLink ? (
          <>To keep them here, {upgradeLink} or pick other clips to let go.</>
        ) : (
          "To keep them here, pick other clips to let go."
        )}
      </>
    ),
    upgradeLink: "upgrade in Settings",
    withinPlan: (settingsLink: ReactNode) => (
      <>All your clips are within your plan. {settingsLink}.</>
    ),
    settingsLink: "See your plan in Settings",
    downloads: "Downloads",
    overTheLimit: "Over the limit",
    overSummary: (clips: number, overSeconds: number) =>
      `${clipCount(clips)} · ${minutes(overMinutesNumber(overSeconds))}`,
    picked: "Picked to keep",
    pickedSummary: (
      pickedSeconds: number,
      limitSeconds: number | null | undefined,
    ) =>
      limitSeconds != null
        ? `${usedMinutesNumber(pickedSeconds)} of ${minutes(limitSeconds / 60)} picked`
        : `${usedMinutesNumber(pickedSeconds)} min picked`,
    pickedCopy: (limitSeconds: number | null | undefined) =>
      limitSeconds != null
        ? `Clips you picked are kept before your newest ones, until your ${minutes(limitSeconds / 60)} limit is full.`
        : "Clips you picked are kept before your newest ones.",
    countsAsFloor: (minBillableSeconds: number) =>
      `counts as ${minBillableSeconds} s`,
    exportFailed: "The download couldn't be started. Try again.",
    makingExport: "Making your download…",
    startExport: "Download clips over the limit",
    exports: {
      graceEnded: (clips: number) =>
        `${clipCount(clips)} deleted when your grace ended`,
      overLimit: (clips: number) => `${clipCount(clips)} over the limit`,
      readyUntil: (until: string | null) => `Ready until ${until}`,
      failed: "This download couldn't be made. Email us and we'll sort it out.",
      expired: "Expired",
      making: "Being made. This page updates when it's ready.",
      part: (index: number) => `Part ${index} · `,
    },
    untitledClip: "Untitled clip",
    keepInstead: "Keep instead",
    unpick: "Unpick",
    showAll: (clips: number) => `Show all ${count(clips)}`,
  },
} as const;
