import type { ReactNode } from "react";

export const signInCopy = {
  eyebrow: "Sign in",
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
  /** To /sign-up, for someone without an account. */
  toSignUp: (link: ReactNode) => <>New to Reelshelf? {link}</>,
  toSignUpLink: "Start your shelf",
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

/** /sign-up: making an account. The provider buttons, notices and terms are signInCopy's. */
export const signUpCopy = {
  eyebrow: "Create an account",
  title: (
    <>
      Start your <em>shelf</em>.
    </>
  ),
  /** Divider above Google and Apple. */
  otherProviders: "or",
  toSignIn: (link: ReactNode) => <>Already have a shelf? {link}</>,
  toSignInLink: "Sign in",
} as const;
