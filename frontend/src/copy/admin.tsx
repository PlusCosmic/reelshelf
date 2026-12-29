import type { ReactNode } from "react";
import { plural } from "./plural";

/** The admin pages: accounts, flags and content reports, each in the order it reads. */
export const adminCopy = {
  accounts: {
    adminsOnly: "Accounts are only available to admins.",
    eyebrow: "Accounts",
    title: "Roles and granted plans.",
    roles: {
      viewer: "Viewer",
      editor: "Editor",
      admin: "Admin",
    } as Record<string, string>,
    states: {
      active: "Active",
      suspended: "Suspended",
    },
    search: {
      label: "Find an account",
      placeholder: "Username, display name or Discord/Twitch id",
      failed: "The search didn't work.",
      searching: "Searching…",
      noMatch: "No account matches.",
    },
    pickAccount: "Pick an account to see or change its role and granted plan.",
    loadFailed: "That account couldn't be loaded.",
    granted: (tier: string) => `${tier} granted`,
    suspendedBadge: "Suspended",
    onTier: (tier: string, granted: boolean) =>
      `On ${tier} now${granted ? ", by a grant" : ""}.`,
    accountId: "Account ID",
    suspendedSince: (date: string) =>
      `Suspended since ${date}: it can't sign in and its share links don't work. Its clips are kept.`,
    form: {
      role: "Role",
      grantedPlan: "Granted plan",
      noGrant: "None",
      account: "Account",
      reason: "Reason",
      reasonPlaceholder: "Why, for the record",
      cantChangeSelf: "You can't change your own role or suspend yourself.",
      cantSuspendAdmin: "Admins can't be suspended; change the role first.",
    },
    changes: {
      empty: "No changes recorded.",
      when: "When",
      change: "Change",
      by: "By",
      reason: "Reason",
      suspended: "Suspended",
      suspensionLifted: "Suspension lifted",
      role: "Role",
      grantedPlan: "Granted plan",
      changed: (field: string, from: string, to: string) =>
        `${field}: ${from} → ${to}`,
      none: "none",
    },
  },
  flags: {
    adminsOnly: "Flags are only available to admins.",
    eyebrow: "Flags",
    title: "Preview flags in this browser.",
    intro:
      "Turn a flag on or off for this browser alone; nobody else sees a change. The preview lasts 7 days and stays when you sign out, so you can look at the front page and sign-in page with it.",
    loadFailed: "This browser's preview didn't load. Reload the page.",
    active: (date: string) => `Previewing in this browser until ${date}.`,
    columns: {
      flag: "Flag",
      now: "For you now",
      preview: "In this browser",
    },
    choices: {
      default: "Default",
      on: "On",
      off: "Off",
    },
    unknown: "—",
    choose: (flag: string) => `Preview ${flag}`,
    device: {
      label: "Device name (optional)",
      hint: "Target this browser while it's signed out, with preview_device in the flag's conditions.",
      placeholder: "laptop",
    },
    apply: "Apply preview",
    applying: "Applying…",
    clear: "Clear preview",
  },
  reports: {
    adminsOnly: "Reports are only available to admins.",
    eyebrow: "Reports",
    title: (resolved: boolean) =>
      resolved ? "Reports dealt with." : "Reported shared clips.",
    toggle: (resolved: boolean) =>
      resolved ? "Show open reports" : "Show dealt with",
    loadFailed: "The reports couldn't be loaded.",
    empty: (resolved: boolean) =>
      resolved ? "No report has been dealt with yet." : "No open reports.",
    statuses: {
      open: "Open",
      taken_down: "Taken down",
      dismissed: "Dismissed",
      removed: "Removed",
    } as Record<string, string>,
    reported: (date: string) => `Reported ${date}`,
    openReportsOnClip: (count: number) =>
      `${plural(count, "open report", "open reports")} on this clip`,
    untitled: "Untitled clip",
    byOwner: (name: string) => ` by ${name}`,
    openSharedClip: "Open the shared clip",
    reporter: (email: ReactNode) => <>Reporter: {email}</>,
    childSafetyWarning: (clipId: string | null | undefined) =>
      `Don't open or download this clip. If the report looks genuine, remove it, then report it to the IWF (UK) or NCMEC's CyberTipline (US) with the clip's id (${clipId ?? "deleted"}). Its share link stays hidden until you decide.`,
    resolvedBy: (name: string) => ` by ${name}`,
    shareState: {
      removed: "Removed from Reelshelf.",
      deleted: "The clip has since been deleted.",
      blocked: "Taken down: it can't be shared.",
      hidden:
        "Its share link is hidden while a child-safety or terrorism report is open.",
      noLink: "It has no live share link.",
    },
    removal: {
      nothingKept: "Nothing was kept: the clip had already been deleted.",
      failed: (error: string | null | undefined) =>
        `Needs attention: the private evidence copy still isn't made (${error ?? "no error was recorded"}). It is still being retried, and nothing is deleted until it works. The video is quarantined, off public access, until the copy is made. Fix the cause (reelshelf-docs/moderation.md).`,
      pending:
        "Quarantining the clip off public access and keeping a private copy…",
      retrying: (error: string) => ` Retrying after: ${error}`,
      kept: (date: string) =>
        `Kept privately as evidence until ${date}, and gone from public storage.`,
      notPurged:
        "The media domain wasn't purged, so it may still serve cached copies. Purge the clip's files from the media domain's CDN by hand.",
      ownerSuspended: "The owner's account is suspended.",
      ownerNotSuspended:
        "The owner's account isn't suspended (Admins can't be).",
    },
    resolve: {
      removeExplain: (owner: string | null | undefined) =>
        `Removing it deletes the clip from Reelshelf, keeps a private copy for a year for the authorities, and suspends ${owner ?? "the owner"}. They aren't emailed.`,
      note: "Note",
      notePlaceholder: (urgent: boolean) =>
        `Why, for the record (needed to ${urgent ? "remove" : "take down"})`,
      remove: "Remove clip",
      takeDown: "Take down",
      dismiss: "Dismiss",
    },
  },
} as const;
