import { Link, useRouter } from "@tanstack/react-router";
import { IconChevronLeft } from "@tabler/icons-react";
import { type ReactNode, useEffect } from "react";
import { BrandLogo } from "@/components/Reelshelf/BrandLogo";
import { LegalContact } from "@/components/Reelshelf/LegalPage";
import { commonCopy } from "@/copy/common";
import { signInCopy } from "@/copy/signIn";
import { useCurrentUser } from "@/hooks/queries";
import { confirmPendingProvider } from "@/shared/services/auth";

/** The card /sign-in and /sign-up share: the page's own heading and buttons, then notices, terms and ways out. */
export function SignInPage({
  authError,
  accountDeleted = false,
  next,
  otherPage,
  children,
}: {
  authError?: string;
  accountDeleted?: boolean;
  /** Where to go once signed in: a path on this site, such as /device?code=... */
  next?: string;
  /** The way to the other of the two pages. */
  otherPage: ReactNode;
  children: ReactNode;
}) {
  const { data: user, isLoading } = useCurrentUser();

  // A successful provider round-trip lands back here.
  if (user) return <SignedIn next={next} />;

  return (
    <main className="rs-public-page rs-signin-page">
      <header className="rs-public-header">
        <Link to="/" className="rs-brand" aria-label={commonCopy.brand}>
          <BrandLogo />
        </Link>
      </header>

      <section className="rs-signin-card" aria-busy={isLoading}>
        {children}

        {accountDeleted ? (
          <p className="rs-signin-copy" role="status">
            {signInCopy.accountDeleted}
          </p>
        ) : null}

        {authError === "suspended" ? (
          <p className="rs-landing-error rs-signin-error" role="alert">
            {signInCopy.suspended(<LegalContact />)}
          </p>
        ) : authError ? (
          <p className="rs-landing-error rs-signin-error" role="alert">
            {signInCopy.authFailed}
          </p>
        ) : null}

        <p className="rs-signin-legal">
          {signInCopy.agreeToTerms(
            <Link to="/terms">{signInCopy.termsLink}</Link>,
            <Link to="/privacy">{signInCopy.privacyLink}</Link>,
          )}
        </p>

        <p className="rs-signin-switch">{otherPage}</p>

        <Link to="/" className="rs-signin-back">
          <IconChevronLeft size={14} aria-hidden="true" />
          {commonCopy.backToFrontPage}
        </Link>
      </section>
    </main>
  );
}

/**
 * Sends a signed-in visitor to their shelf, or back to the page that sent them to sign in, replacing this entry so
 * back doesn't return here.
 */
function SignedIn({ next = "/" }: { next?: string }) {
  const router = useRouter();
  useEffect(() => {
    confirmPendingProvider();
    router.history.replace(next);
  }, [router, next]);
  return null;
}
