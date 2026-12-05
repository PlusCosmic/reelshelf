import type { ReactNode } from "react";

export const signInCopy = {
  eyebrow: "Sign in or create an account",
  /** Above the title when this browser has signed in before. */
  returningEyebrow: "Welcome back",
  title: (
    <>
      Open your <em>shelf</em>.
    </>
  ),
  continueWith: (provider: string) => `Continue with ${provider}`,
  /** Badge on the provider this browser signed in with last time. */
  lastUsed: "Last used",
  /** Divider above the other providers, for a returning visitor. */
  otherProviders: "or use another account",
  accountDeleted:
    "Your account has been deleted. We're removing its clips now.",
  suspended: (contact: ReactNode) => (
    <>
      This account has been suspended for breaking our terms of service. If you
      think we've got that wrong, email {contact}.
    </>
  ),
  authFailed: "Sign-in didn't finish, so nothing changed. Try again.",
  agreeToTerms: (terms: ReactNode, privacy: ReactNode) => (
    <>
      By continuing you agree to the {terms} and {privacy}.
    </>
  ),
  termsLink: "terms of service",
  privacyLink: "privacy policy",
} as const;
