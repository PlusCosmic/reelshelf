import { Link, createFileRoute } from "@tanstack/react-router";
import { SignInPage } from "@/components/Reelshelf/SignInPage";
import { SignUpOptions } from "@/components/Reelshelf/SignUpOptions";
import { signUpCopy } from "@/copy/signIn";
import { useAuthProviders } from "@/hooks/queries";
import { defaultAuthProviders } from "@/shared/services/auth";
import { returnUrlWithNext, safeNextPath } from "@/shared/utils/nextPath";

type SignUpSearch = {
  auth_error?: string;
  /** Where to go once the account is set up: a path on this site, such as /device?code=... */
  next?: string;
};

export const Route = createFileRoute("/sign-up")({
  component: SignUpRoute,
  validateSearch: (search: Record<string, unknown>): SignUpSearch => ({
    auth_error:
      typeof search.auth_error === "string" ? search.auth_error : undefined,
    next: safeNextPath(search.next),
  }),
});

function SignUpRoute() {
  const { data: providers } = useAuthProviders();
  const { auth_error, next } = Route.useSearch();

  return (
    <SignInPage
      authError={auth_error}
      next={next}
      otherPage={signUpCopy.toSignIn(
        <Link to="/sign-in" search={{ next }}>
          {signUpCopy.toSignInLink}
        </Link>,
      )}
    >
      <SignUpOptions
        returnUrl={returnUrlWithNext("/sign-up", next)}
        providers={providers ?? defaultAuthProviders}
      />
    </SignInPage>
  );
}
