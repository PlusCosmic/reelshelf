// @vitest-environment jsdom
// The root route decides which shell a page gets and where a signed-out visitor goes. These tests run it in a
// real router over stand-in pages that carry the real route ids. (They live outside routes/, where every file
// is a route.)
import {
  type AnyRouter,
  Outlet,
  RouterProvider,
  createMemoryHistory,
  createRoute,
  createRouter,
} from "@tanstack/react-router";
import { act, cleanup, render, screen } from "@testing-library/react";
import { createContext, useContext, type ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { commonCopy } from "@/copy/common";
import { shellCopy } from "@/copy/shell";
import { Route as rootRoute } from "@/routes/__root";

const mocks = vi.hoisted(() => {
  type Session = {
    data: { id: string } | null | undefined;
    isLoading: boolean;
    isError: boolean;
  };
  const listeners = new Set<() => void>();
  let session: Session = { data: null, isLoading: false, isError: false };
  return {
    read: () => session,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    set(next: Session) {
      session = next;
      listeners.forEach((listener) => listener());
    },
  };
});

vi.mock("@/hooks/auth.queries", async () => {
  const { useSyncExternalStore } = await import("react");
  return {
    useCurrentUser: () => ({
      ...useSyncExternalStore(mocks.subscribe, mocks.read),
      refetch: vi.fn(),
    }),
  };
});

// The real shell provides what the signed-in pages need (uploads, the bin). The stand-in marks its
// inside, so a signed-in page drawn outside it fails the way the real ones do.
const InsideApp = createContext(false);

vi.mock("@/components/Reelshelf/AppShell", async () => {
  const { Outlet: RouterOutlet } = await import("@tanstack/react-router");
  return {
    AppShell: () => (
      <InsideApp.Provider value={true}>
        <div data-testid="app">
          <RouterOutlet />
        </div>
      </InsideApp.Provider>
    ),
  };
});

vi.mock("@/components/Reelshelf/FlagPreviewPill", () => ({
  FlagPreviewPill: () => null,
}));

vi.mock("@/components/Reelshelf/LandingPage", () => ({
  LandingPage: () => <div>front page</div>,
}));

function SignedInPage({ children }: { children: ReactNode }) {
  if (!useContext(InsideApp)) {
    throw new Error("A signed-in page was drawn outside the app");
  }
  return <div>{children}</div>;
}

const signedOut = { data: null, isLoading: false, isError: false };
const signedIn = { data: { id: "someone" }, isLoading: false, isError: false };

/** Lets a test hold a page's load open, the way fetching its code over the network does. */
function gate() {
  let open = () => {};
  const closed = new Promise<void>((resolve) => {
    open = resolve;
  });
  return { closed, open };
}

let signInGate: ReturnType<typeof gate> | undefined;
let router: AnyRouter;

function start(address: string) {
  const library = createRoute({
    getParentRoute: () => rootRoute,
    id: "_library",
    component: () => (
      <SignedInPage>
        library
        <Outlet />
      </SignedInPage>
    ),
  });
  const page = (path: string, name: string) =>
    createRoute({
      getParentRoute: () => rootRoute,
      path,
      component: () => <SignedInPage>{name}</SignedInPage>,
    });
  router = createRouter({
    routeTree: rootRoute.addChildren([
      library.addChildren([
        createRoute({ getParentRoute: () => library, path: "/" }),
      ]),
      page("/settings", "settings"),
      page("/device", "device"),
      createRoute({
        getParentRoute: () => rootRoute,
        path: "/sign-in",
        loader: () => signInGate?.closed,
        component: () => <div>sign-in page</div>,
      }),
      createRoute({
        getParentRoute: () => rootRoute,
        path: "/terms",
        component: () => <div>terms page</div>,
      }),
      createRoute({
        getParentRoute: () => rootRoute,
        path: "/share/$token",
        component: () => <div>shared clip</div>,
      }),
    ]),
    history: createMemoryHistory({ initialEntries: [address] }),
  });
  render(<RouterProvider router={router} />);
}

const address = () => router.history.location.href;

describe("the root route", () => {
  beforeEach(() => {
    window.matchMedia = vi.fn().mockReturnValue({
      matches: false,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
    });
    // jsdom has no scrolling; the router resets the scroll position on every navigation.
    window.scrollTo = vi.fn();
    mocks.set(signedOut);
    signInGate = undefined;
  });

  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it.each(["/terms", "/terms/", "/Terms"])(
    "shows a public page at %s to a signed-out visitor",
    async (path) => {
      start(path);

      expect(await screen.findByText("terms page")).toBeTruthy();
      expect(screen.queryByText("front page")).toBeNull();
    },
  );

  it("keeps the front page up, and nothing of the app outside its shell, while the next page loads", async () => {
    const errors = vi.spyOn(console, "error").mockImplementation(() => {});
    signInGate = gate();
    start("/");
    expect(await screen.findByText("front page")).toBeTruthy();

    await act(async () => {
      void router.navigate({ to: "/sign-in" });
      await Promise.resolve();
    });

    // The address has moved on; the page hasn't.
    expect(address()).toBe("/sign-in");
    expect(screen.getByText("front page")).toBeTruthy();
    expect(screen.queryByText("library")).toBeNull();

    await act(async () => {
      signInGate?.open();
      await signInGate?.closed;
    });

    expect(await screen.findByText("sign-in page")).toBeTruthy();
    expect(errors).not.toHaveBeenCalled();
  });

  it.each([
    ["/settings", "/sign-in?next=%2Fsettings"],
    ["/device?code=KDRW-TPLM", "/sign-in?next=%2Fdevice%3Fcode%3DKDRW-TPLM"],
  ])(
    "sends a signed-out visitor at %s to sign in and come back",
    async (path, signIn) => {
      start(path);

      expect(await screen.findByText("sign-in page")).toBeTruthy();
      expect(address()).toBe(signIn);
    },
  );

  it.each(["/nowhere", "/share/", "/share/a/b"])(
    "tells a signed-out visitor nothing lives at %s",
    async (path) => {
      start(path);

      expect(await screen.findByText(shellCopy.notFound.title)).toBeTruthy();
      expect(
        screen.getByRole("link", { name: commonCopy.goToFrontPage }),
      ).toBeTruthy();
      expect(screen.queryByTestId("app")).toBeNull();
      expect(address()).toBe(path);
    },
  );

  it.each(["/nowhere", "/settings/nowhere"])(
    "tells someone signed in nothing lives at %s, inside the app",
    async (path) => {
      mocks.set(signedIn);
      start(path);

      const title = await screen.findByText(shellCopy.notFound.title);
      expect(screen.getByTestId("app").contains(title)).toBe(true);
      expect(
        screen.getByRole("link", { name: shellCopy.notFound.library }),
      ).toBeTruthy();
    },
  );

  it("names the tab after the page", async () => {
    mocks.set(signedIn);
    start("/settings");
    expect(await screen.findByText("settings")).toBeTruthy();
    expect(document.title).toBe("Settings · Reelshelf");

    await act(() => router.navigate({ to: "/" }));
    expect(document.title).toBe("Reelshelf");

    act(() => router.history.push("/settings/nowhere"));
    expect(await screen.findByText(shellCopy.notFound.title)).toBeTruthy();
    expect(document.title).toBe("Page not found · Reelshelf");
  });

  it("goes to the front page when someone signs out of a page deeper in the app", async () => {
    mocks.set(signedIn);
    start("/settings");
    expect(await screen.findByText("settings")).toBeTruthy();

    act(() => mocks.set(signedOut));

    expect(await screen.findByText("front page")).toBeTruthy();
    expect(address()).toBe("/");
  });

  it("leaves a navigation that starts as the session ends to finish", async () => {
    // Deleting an account ends the session and goes to the sign-in page's notice in the same breath.
    signInGate = gate();
    mocks.set(signedIn);
    start("/settings");
    expect(await screen.findByText("settings")).toBeTruthy();

    await act(async () => {
      mocks.set(signedOut);
      void router.navigate({
        to: "/sign-in",
        search: { account_deleted: true },
      });
      await Promise.resolve();
    });
    await act(async () => {
      signInGate?.open();
      await signInGate?.closed;
    });

    expect(await screen.findByText("sign-in page")).toBeTruthy();
    expect(address()).toBe("/sign-in?account_deleted=true");
  });
});
