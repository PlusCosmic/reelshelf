import type { ReactNode } from "react";

/** The Settings page, the first-sign-in steps, linked accounts and deleting the account. */
export const settingsCopy = {
  title: (name: string) => (
    <>
      Settings for <em>{name}</em>.
    </>
  ),
  /** Stands in for the account's name before it has loaded. */
  yourAccount: "your account",
  sections: {
    plan: "Plan",
    appearance: "Appearance",
    username: "Username",
    email: "Account email",
    linkedAccounts: "Linked accounts",
    /** Shown with the desktop-uploader or mobile-app flag; the rest of the section's words are in copy/device.ts. */
    devices: {
      title: "Devices",
      copy: (phones: boolean) =>
        phones
          ? "Phones and computers signed in to the Reelshelf apps."
          : "Computers running the Reelshelf app for Windows. They can add clips to your books and nothing else.",
    },
    yourData: {
      title: "Your data",
      copy: (privacy: ReactNode, terms: ReactNode) => (
        <>
          Read the {privacy} and {terms}.
        </>
      ),
      privacyLink: "privacy policy",
      termsLink: "terms of service",
    },
    deleteAccount: {
      title: "Delete account",
      copy: "Permanently delete your account and every clip in it. This can't be undone.",
    },
  },

  /** Settings → Appearance: light or dark on this browser, and the account's colour scheme. */
  appearance: {
    theme: {
      label: "Theme",
      light: "Light",
      dark: "Dark",
      system: "Match system",
    },
    colorScheme: {
      label: "Colour scheme",
      schemes: {
        stacks: "Stacks",
        oxblood: "Oxblood",
        ink: "Ink",
        walnut: "Walnut",
        graphite: "Graphite",
      },
      saveFailed: "Couldn't save your colour scheme. Try again.",
    },
  },

  /** Where account mail goes, in Settings and on first sign-in. */
  email: {
    label: "Email",
    placeholder: "you@example.com",
    saveFailed: "Couldn't save that address.",
    saved: "Saved.",
  },

  /** The username its owner picks, in Settings and on first sign-in. */
  username: {
    label: "Username",
    hint: "2 to 32 letters, numbers, underscores or full stops.",
    saveFailed: "Couldn't save that username.",
    saved: "Saved.",
  },

  /** The first-sign-in step confirming a username, filled in from Discord, Twitch or the account's name. */
  usernameOnboarding: {
    title: (
      <>
        Pick a <em>username</em>.
      </>
    ),
  },

  /** The first-sign-in step asking for an email address. */
  onboarding: {
    title: (
      <>
        Where should we <em>reach you</em>?
      </>
    ),
    copy: "We'll only use this address for essential messages about your account, never for marketing.",
  },

  /** /welcome, the last first-sign-in step: what linking Discord and Twitch adds. */
  welcome: {
    title: (
      <>
        Get more from your <em>shelf</em>.
      </>
    ),
    offers: {
      discord: {
        title: "Watch together",
        copy: "Queue clips from your shelf and watch them with friends in a Discord voice channel.",
      },
      twitch: {
        title: "Bring your clips",
        copy: "Pick clips from your Twitch channel and they copy straight to your shelf.",
      },
    },
    linked: (provider: string) => `${provider} linked`,
    notNow: "Not now",
    later: "You can link accounts later in Settings.",
    openShelf: "Open your shelf",
  },

  linkedAccounts: {
    /** By the `link_error` the API sends the browser back with. */
    linkErrors: {
      session_expired:
        "You were signed out while linking. Sign in and try again.",
      provider_already_linked:
        "Your account already has a sign-in from there. Unlink it first.",
      linked_to_another_account:
        "That sign-in already belongs to another Reelshelf account.",
      provider_failed: "Linking didn't finish, so nothing changed.",
    } as Record<string, string>,
    linkFailed: "Linking didn't finish, so nothing changed.",
    linked: (provider: string) => `${provider} is now linked to your account.`,
    loading: "Loading linked accounts…",
    loadFailed: "Your linked accounts didn't load.",
    primary: "primary",
    handle: (provider: string, username: string) =>
      `${provider} · @${username}`,
    unlink: "Unlink",
    /** The button's full name, for a screen reader or voice control: every linked sign-in has an "Unlink". */
    unlinkProvider: (provider: string) => `Unlink ${provider}`,
    cantUnlink: "Link another sign-in before removing this one",
    unlinkFailed: "That didn't unlink. Try again.",
    link: (provider: string) => `Link ${provider}`,
  },

  deleteAccount: {
    open: "Delete account…",
    eyebrow: "Delete account",
    title: "Delete your account?",
    intro: "This permanently deletes, and can't be undone:",
    clips: (summary: string) =>
      `every clip you've uploaded or imported${summary}, with its tags, detections and transcripts`,
    /** " (12 clips)", after the clips line. */
    clipsSummary: (clips: number) =>
      ` (${clips.toLocaleString()} ${clips === 1 ? "clip" : "clips"})`,
    shareLinks: "your share links",
    paidPlan: "your paid plan, which is cancelled straight away",
    signIns: "your linked Discord, Twitch, Google and Apple sign-ins",
    confirm: (phrase: string) => (
      <>
        Type <strong>{phrase}</strong> to confirm
      </>
    ),
    failed: "Your account couldn't be deleted. Try again.",
    submit: "Permanently delete my account",
  },
} as const;
