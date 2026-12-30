import { plural } from "./plural";

/** The signed-in app's chrome: the topbar and the profile menu, and the page for an address nothing lives at. */
export const shellCopy = {
  /** The session check failed for a reason other than being signed out, such as the network. */
  sessionUnavailable: "Reelshelf couldn't check whether you're signed in.",
  brandLink: "Reelshelf, your library",
  profileMenu: {
    settings: "Settings",
    legendDetection: "Legend detection",
    transcription: "Transcription",
    accounts: "Accounts",
    flags: "Flags",
    reports: "Reports",
    signOut: "Sign out",
  },
  /** The note in the corner while an admin's browser is previewing flags. */
  flagPreview: {
    label: "Flag preview",
    title: "Previewing flags",
    detail: (count: number, device: string | null) =>
      [plural(count, "override", "overrides"), device]
        .filter(Boolean)
        .join(" · "),
    change: "Change",
    clear: "Clear",
    clearFailed: "The preview wasn't cleared. Try again.",
  },
  notFound: {
    title: "There's nothing at this address.",
    note: "The link may be mistyped or out of date.",
    library: "Back to your library",
  },
} as const;
