import {
  Navigate,
  Outlet,
  createRootRoute,
  rootRouteId,
  useMatches,
  useRouterState,
} from "@tanstack/react-router";
import { IconMoon, IconSun } from "@tabler/icons-react";
import { type ReactNode, Suspense, lazy, useEffect, useState } from "react";
import { commonCopy } from "@/copy/common";
import { pageTitlesCopy } from "@/copy/pageTitles";
import { privacyCopy } from "@/copy/privacy";
import { shellCopy } from "@/copy/shell";
import { termsCopy } from "@/copy/terms";
import { FlagPreviewPill } from "@/components/Reelshelf/FlagPreviewPill";
import { LandingPage } from "@/components/Reelshelf/LandingPage";
import {
  InsideApp,
  NotFound,
  NotFoundPage,
} from "@/components/Reelshelf/NotFound";
import { useCurrentUser } from "@/hooks/auth.queries";
import { useRoutePageTitle } from "@/shared/hooks/usePageTitle";
import {
  AppearanceProvider,
  useAppearance,
} from "@/shared/theme/AppearanceProvider";
import { type Theme, defaultColorScheme } from "@/shared/theme/appearance";
import type { FileRoutesById } from "@/routeTree.gen";

type RouteId = keyof FileRoutesById;

/** The pages anyone can open, signed in or not. They stand on their own, outside the app's chrome. */
const publicRouteIds: ReadonlySet<RouteId> = new Set<RouteId>([
  "/share/$token",
  "/sign-in",
  "/sign-up",
  "/terms",
  "/privacy",
]);

/** The library at /, which is the front page for anyone signed out. */
const frontPageRouteId: RouteId = "/_library/";

/**
 * The name each page gives the browser tab, ahead of the site's. Null is the site's name alone: the library
 * and front page, and the pages that name themselves after the game or clip they show (usePageTitle).
 */
const pageTitles: Record<RouteId, string | null> = {
  // Nothing matched the address.
  __root__: pageTitlesCopy.notFound,
  "/_library": null,
  "/_library/": null,
  "/_library/games/$slug/": null,
  "/games/$slug/$clipId": null,
  "/share/$token": null,
  "/sign-in": pageTitlesCopy.signIn,
  "/sign-up": pageTitlesCopy.signUp,
  "/welcome": pageTitlesCopy.welcome,
  "/terms": termsCopy.title,
  "/privacy": privacyCopy.title,
  "/settings": pageTitlesCopy.settings,
  "/plan": pageTitlesCopy.plan,
  "/bin": pageTitlesCopy.bin,
  "/upload": pageTitlesCopy.addClips,
  "/device": pageTitlesCopy.device,
  "/admin/accounts": pageTitlesCopy.accounts,
  "/admin/flags": pageTitlesCopy.flags,
  "/admin/reports": pageTitlesCopy.reports,
  "/legend-detection": pageTitlesCopy.legendDetection,
  "/legend-detection_/baseline": pageTitlesCopy.legendBaseline,
  "/legend-detection_/evals": pageTitlesCopy.legendEvals,
  "/clip-transcription": pageTitlesCopy.transcription,
};

// Set once this browser has seen a signed-in session, so a first visit can show the front page
// without waiting for the session check.
const signedInStorageKey = "reelshelf-signed-in";

function wasSignedIn() {
  try {
    return window.localStorage.getItem(signedInStorageKey) === "1";
  } catch {
    return false;
  }
}

function rememberSignedIn(signedIn: boolean) {
  try {
    if (signedIn) window.localStorage.setItem(signedInStorageKey, "1");
    else window.localStorage.removeItem(signedInStorageKey);
  } catch {
    // Storage may be unavailable (private mode); the session check still decides what is shown.
  }
}

// The signed-in app is its own chunk. Someone who was signed in last time starts fetching it now,
// alongside the session check, rather than once the check returns.
const loadAppShell = () => import("@/components/Reelshelf/AppShell");
const AppShell = lazy(() =>
  loadAppShell().then((module) => ({ default: module.AppShell })),
);
if (wasSignedIn()) void loadAppShell();

function RootComponent() {
  return (
    <AppearanceProvider>
      <RootShell />
      <FlagPreviewPill />
    </AppearanceProvider>
  );
}

function RootShell() {
  const { theme, toggleTheme } = useAppearance();
  // The shell goes by the page on screen, not the address. While the next page loads the address is
  // already the new one, and choosing by it would put the old page in the new page's shell: a signed-in
  // page with none of the app around it. The matched route also reads /terms/ and /Terms as /terms.
  const routeId = useMatches({
    select: (matches): RouteId | undefined => matches.at(-1)?.routeId,
  });
  useRoutePageTitle(routeId ? pageTitles[routeId] : null);

  if (routeId && publicRouteIds.has(routeId)) {
    return (
      <PublicShell theme={theme} onToggleTheme={toggleTheme}>
        <Outlet />
      </PublicShell>
    );
  }

  return (
    <AuthenticatedShell
      routeId={routeId}
      theme={theme}
      onToggleTheme={toggleTheme}
    />
  );
}

function AuthenticatedShell({
  routeId,
  theme,
  onToggleTheme,
}: {
  routeId: RouteId | undefined;
  theme: Theme;
  onToggleTheme: () => void;
}) {
  const address = useRouterState({
    select: (state) => `${state.location.pathname}${state.location.searchStr}`,
  });
  // False while a navigation is under way: the address has moved on but the page on screen hasn't yet.
  const settled = useRouterState({
    select: (state) => state.status === "idle",
  });
  const onFrontPage = routeId === frontPageRouteId;
  const { data: user, isLoading, isError, refetch } = useCurrentUser();
  // Only the API saying there is no session counts as signed out (fetchMe answers null on a 401); a failed check
  // keeps the hint, the address and a session already loaded.
  const signedIn = !!user;
  const signedOut = !isLoading && !isError && !user;
  // Whether this page has held a session since it loaded. Signing out, or a session ending, then leads to
  // the front page; only arriving signed out is a link to sign in for and come back to.
  const [hadSession, setHadSession] = useState(false);
  if (signedIn && !hadSession) setHadSession(true);

  useEffect(() => {
    if (signedIn) rememberSignedIn(true);
    else if (signedOut) rememberSignedIn(false);
  }, [signedIn, signedOut]);

  // The colour scheme is the account's: take it up when the session loads (and when it changes from another
  // browser), and go back to the default once signed out, so the front page is always Stacks.
  const { setColorScheme } = useAppearance();
  const accountColorScheme = user?.colorScheme;
  useEffect(() => {
    if (accountColorScheme) setColorScheme(accountColorScheme);
    else if (signedOut) setColorScheme(defaultColorScheme);
  }, [accountColorScheme, signedOut, setColorScheme]);

  if (isLoading) {
    // Someone who has never signed in on this browser gets the front page straight away, rather
    // than a blank page while their session is checked. Anyone who has signed in before waits, so
    // they aren't shown the marketing page on the way to their library.
    if (onFrontPage && !wasSignedIn()) {
      return <LandingPage theme={theme} onToggleTheme={onToggleTheme} />;
    }
    return <ShellPending />;
  }

  if (!signedIn && isError) {
    return <ShellUnavailable onRetry={() => void refetch()} />;
  }

  if (!signedIn) {
    if (onFrontPage) {
      return <LandingPage theme={theme} onToggleTheme={onToggleTheme} />;
    }
    if (routeId === rootRouteId) {
      return (
        <PublicShell theme={theme} onToggleTheme={onToggleTheme}>
          <NotFoundPage />
        </PublicShell>
      );
    }
    // A navigation already under way decides where this goes: the notice after deleting an account, say.
    if (!settled) return <ShellPending />;
    // Signing out of a page deeper in the app leaves for the front page.
    if (hadSession) return <Navigate to="/" replace />;
    // A link into the app, such as the one the uploader opens to approve a device: sign in, then come back.
    return <SignInThenReturn address={address} />;
  }

  return (
    <InsideApp value={true}>
      <Suspense fallback={<ShellPending />}>
        <AppShell user={user} />
      </Suspense>
    </InsideApp>
  );
}

/** Sends a signed-out visitor to sign in, carrying the address they asked for. */
function SignInThenReturn({ address }: { address: string }) {
  // Kept from the first render: once the redirect starts, the address is the sign-in page's own.
  const [next] = useState(address);
  return <Navigate to="/sign-in" search={{ next }} replace />;
}

function ShellPending() {
  return <div className="rs-landing rs-landing-pending" aria-busy="true" />;
}

function ShellUnavailable({ onRetry }: { onRetry: () => void }) {
  return (
    <div className="rs-landing rs-landing-pending">
      <div className="rs-section rs-empty" role="alert">
        <p>{shellCopy.sessionUnavailable}</p>
        <button type="button" className="rs-primary" onClick={onRetry}>
          {commonCopy.tryAgain}
        </button>
      </div>
    </div>
  );
}

function PublicShell({
  theme,
  onToggleTheme,
  children,
}: {
  theme: Theme;
  onToggleTheme: () => void;
  children: ReactNode;
}) {
  const nextTheme = theme === "dark" ? "light" : "dark";

  return (
    <div className="rs-public-app">
      <button
        className="rs-icon-button rs-public-theme-toggle"
        type="button"
        onClick={onToggleTheme}
        aria-label={commonCopy.switchTheme(nextTheme)}
        title={commonCopy.switchTheme(nextTheme)}
      >
        {theme === "dark" ? <IconSun size={16} /> : <IconMoon size={16} />}
      </button>
      {children}
    </div>
  );
}

export const Route = createRootRoute({
  component: RootComponent,
  // Shown in place of a page when nothing lives at the address.
  notFoundComponent: NotFound,
});
