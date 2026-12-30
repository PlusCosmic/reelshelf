import { commonCopy } from "./common";

/** What the browser tab says: the page's name, then the site's. Pages that show one thing are named after it. */
export const pageTitlesCopy = {
  format: (page: string | null) =>
    page ? `${page} · ${commonCopy.brand}` : commonCopy.brand,
  signIn: "Sign in",
  signUp: "Create an account",
  welcome: "Welcome",
  settings: "Settings",
  plan: "Plan",
  bin: "Bin",
  addClips: "Add clips",
  device: "Sign in a device",
  notFound: "Page not found",
  accounts: "Accounts",
  flags: "Flags",
  reports: "Reports",
  legendDetection: "Legend detection",
  legendBaseline: "Legend detection baseline",
  legendEvals: "Legend detection evals",
  transcription: "Transcription",
} as const;
