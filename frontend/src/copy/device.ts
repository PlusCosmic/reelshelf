import { plural } from "./plural";

/** The desktop uploader's Microsoft Store listing, by its Store ID. */
export const uploaderStoreUrl =
  "https://apps.microsoft.com/detail/9PC7WVJ4H5MD";

const dayFormatter = new Intl.DateTimeFormat("en-GB", {
  day: "numeric",
  month: "short",
  year: "numeric",
});

/** "6 Nov 2026". */
export const formatDeviceDate = (date: Date) => dayFormatter.format(date);

/** "just now", "4 minutes ago", "3 hours ago", then the date. */
export function formatLastUsed(date: Date, now: Date = new Date()) {
  const minutes = Math.floor((now.getTime() - date.getTime()) / 60_000);
  if (minutes < 1) return "just now";
  if (minutes < 60) return `${plural(minutes, "minute", "minutes")} ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${plural(hours, "hour", "hours")} ago`;
  return formatDeviceDate(date);
}

/** The app a device signed in, as the API names it (`client`): anything it doesn't know reads as the uploader. */
const isMonitor = (client: string | undefined) => client === "monitor";

/** Whether the device is a phone signed in to the iOS or Android app. */
const isPhone = (client: string | undefined) =>
  client === "ios" || client === "android";

/** Which app a device in Settings → Devices is signed in to. */
const clientLabel = (client: string | undefined) => {
  switch (client) {
    case "ios":
      return "Reelshelf for iPhone";
    case "android":
      return "Reelshelf for Android";
    case "monitor":
      return "Monitor";
    default:
      return "Uploader";
  }
};

/** Signing in the desktop uploader or the monitor app on /device, the devices in Settings, and the uploader's links. */
export const deviceCopy = {
  /** /device: approving a sign-in the uploader or the monitor app asked for. */
  approve: {
    /** Above the page's name: where an account's devices are looked after. */
    area: "Devices",
    /** The page's name: its heading until a code names a sign-in, then the line above that sign-in's question. */
    eyebrow: "Sign in a device",
    /** Which app is asking, above the title. */
    app: (client: string | undefined) =>
      isMonitor(client)
        ? "Reelshelf Monitor for Mac"
        : "Reelshelf uploader for Windows",
    title: (device: string, client?: string) =>
      isMonitor(client)
        ? `Let "${device}" see Reelshelf's admin pages?`
        : `Let "${device}" add clips to your library?`,
    body: (client?: string) =>
      isMonitor(client)
        ? "Check this matches the code in Reelshelf Monitor. While your account is an Admin, the Mac can see storage, the queues and AI spend, and use the accounts and reports pages as you. It can't add or change clips. Remove it any time in Settings → Devices."
        : "Check this matches the code in the Reelshelf app. The device can see your books and add clips to them. It can't change or delete anything else. Remove it any time in Settings → Devices.",
    allow: "Allow",
    deny: "Don't allow",
    working: "Saving…",
    loading: "Looking up the code…",
    codeLabel: "Enter the code shown in the Reelshelf app",
    codePlaceholder: "ABCD-EFGH",
    continue: "Continue",
    unknown:
      "That code didn't match a sign-in, so nothing changed. Check the code in the Reelshelf app, or get a new one there.",
    allowed: (device: string) =>
      `${device} is signed in. You can close this tab.`,
    denied: (device: string) => `${device} wasn't signed in. Nothing changed.`,
    failed: "That didn't go through, so nothing changed. Try again.",
    loadFailed: "The sign-in didn't load. Try again.",
    /** Beside the form or the retry, when a code led nowhere. */
    backToLibrary: "Back to your library",
  },

  /** Settings → Devices. */
  devices: {
    loading: "Loading devices…",
    loadFailed: "Your devices didn't load.",
    empty: "No devices yet.",
    used: (
      client: string | undefined,
      added: Date,
      lastUsed: Date,
      now?: Date,
    ) =>
      `${clientLabel(client)} · added ${formatDeviceDate(added)} · last used ${formatLastUsed(lastUsed, now)}`,
    remove: "Remove",
    /** The button's full name, for a screen reader or voice control: every device has a "Remove". */
    removeDevice: (device: string) => `Remove ${device}`,
    confirm: (device: string, client?: string) =>
      isPhone(client)
        ? `Remove ${device}? It's signed out at once.`
        : `Remove ${device}? It stops uploading at once.`,
    cancel: "Cancel",
    removing: "Removing…",
    removeFailed: (device: string) => `${device} wasn't removed. Try again.`,
    store: "Upload clips automatically while you play.",
    storeLink: "Get the Windows app from the Microsoft Store",
  },

  /** Beside the library's drop-on-a-book prompt, on Windows desktop browsers. */
  libraryHint: "Or upload automatically while you play",
} as const;
