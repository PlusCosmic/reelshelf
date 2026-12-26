import { Link, createFileRoute } from "@tanstack/react-router";
import { SignInOptions } from "@/components/Reelshelf/SignInOptions";
import { SignInPage } from "@/components/Reelshelf/SignInPage";
import { signInCopy } from "@/copy/signIn";
import { useAuthProviders } from "@/hooks/queries";
import { defaultAuthProviders } from "@/shared/services/auth";
import { returnUrlWithNext, safeNextPath } from "@/shared/utils/nextPath";

type SignInSearch = {
  auth_error?: string;
  account_deleted?: boolean;
  /** Where to go once signed in: a path on this site, such as /device?code=... */
  next?: string;
};

export const Route = createFileRoute("/sign-in")({
  component: SignInRoute,
  validateSearch: (search: Record<string, unknown>): SignInSearch => ({
    auth_error:
      typeof search.auth_error === "string" ? search.auth_error : undefined,
    account_deleted: search.account_deleted === true ? true : undefined,
    next: safeNextPath(search.next),
  }),
});

function SignInRoute() {
  const { data: providers } = useAuthProviders();
  const { auth_error, account_deleted, next } = Route.useSearch();

  return (
    <SignInPage
      authError={auth_error}
      accountDeleted={account_deleted}
      next={next}
      otherPage={signInCopy.toSignUp(
        <Link to="/sign-up" search={{ next }}>
          {signInCopy.toSignUpLink}
        </Link>,
      )}
    >
      <SignInOptions
        returnUrl={returnUrlWithNext("/sign-in", next)}
        providers={providers ?? defaultAuthProviders}
      />
    </SignInPage>
  );
}
