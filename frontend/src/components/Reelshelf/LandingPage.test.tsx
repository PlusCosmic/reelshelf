// @vitest-environment jsdom
import type { ReactNode } from "react";
import {
  act,
  cleanup,
  fireEvent,
  render,
  screen,
  within,
} from "@testing-library/react";
import {
  afterEach,
  beforeAll,
  beforeEach,
  describe,
  expect,
  it,
  vi,
} from "vitest";
import type { LandingShelfResponse } from "@/api-client";
import { landingCopy } from "@/copy/landing";
import { LandingPage } from "./LandingPage";

type Shelf = {
  data?: LandingShelfResponse;
  isError: boolean;
  isPending: boolean;
};
const mocks = vi.hoisted(() => ({
  shelf: {} as unknown,
  providers: vi.fn<() => string[] | undefined>(),
}));

vi.mock("@/hooks/landingShelf.queries", () => ({
  useLandingShelf: () => mocks.shelf,
}));
vi.mock("@/hooks/auth.queries", () => ({
  useAuthProviders: () => ({ data: mocks.providers() }),
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => (
    <a href={to}>{children}</a>
  ),
}));

const answer = (refreshedPage: boolean, names: string[]): Shelf => ({
  isError: false,
  isPending: false,
  data: {
    updatedAt: null,
    refreshedPage,
    games: names.map((name, index) => ({
      igdbId: index + 1,
      name,
      slug: name.toLowerCase(),
      coverUrl: `https://images.example/${name}.jpg`,
      clothColor: "#5a9148",
      keyArtUrl: `https://images.example/${name}-art.jpg`,
      screenshotUrls: [],
    })),
  },
});
const waiting: Shelf = { isError: false, isPending: true };

const classic = () => screen.queryByText(landingCopy.hero.eyebrow);
const refreshed = () =>
  screen.queryByRole("heading", { name: landingCopy.refreshed.how.title });

beforeAll(() => {
  window.matchMedia ??= ((query: string) => ({
    matches: true,
    media: query,
    addEventListener: () => {},
    removeEventListener: () => {},
  })) as unknown as typeof window.matchMedia;
  globalThis.ResizeObserver ??= class {
    observe() {}
    unobserve() {}
    disconnect() {}
  } as unknown as typeof ResizeObserver;
  Element.prototype.scrollIntoView ??= () => {};
  Element.prototype.scrollTo ??= () => {};
});

beforeEach(() => vi.useFakeTimers());
afterEach(() => {
  cleanup();
  mocks.providers.mockReset();
  vi.useRealTimers();
});

describe("LandingPage", () => {
  it("shows the page the API answers with, and neither before it does", () => {
    mocks.shelf = waiting;
    const view = render(<LandingPage />);
    expect(classic()).toBeNull();
    expect(refreshed()).toBeNull();

    mocks.shelf = answer(true, ["Rust"]);
    view.rerender(<LandingPage />);
    expect(refreshed()).toBeTruthy();
    expect(classic()).toBeNull();
    cleanup();

    mocks.shelf = answer(false, ["Rust"]);
    render(<LandingPage />);
    expect(classic()).toBeTruthy();
    expect(refreshed()).toBeNull();
  });

  it("shows the classic page when the API fails or is slow, and doesn't swap it for a late answer", () => {
    mocks.shelf = { isError: true, isPending: false };
    render(<LandingPage />);
    expect(classic()).toBeTruthy();
    cleanup();

    mocks.shelf = waiting;
    const view = render(<LandingPage />);
    act(() => vi.advanceTimersByTime(1500));
    expect(classic()).toBeTruthy();

    mocks.shelf = answer(true, ["Rust"]);
    view.rerender(<LandingPage />);
    expect(classic()).toBeTruthy();
    expect(refreshed()).toBeNull();
  });

  it("swaps the page when the flag is turned on or off while it is open", () => {
    mocks.shelf = answer(true, ["Rust"]);
    const view = render(<LandingPage />);
    expect(refreshed()).toBeTruthy();

    mocks.shelf = answer(false, ["Rust"]);
    view.rerender(<LandingPage />);
    expect(classic()).toBeTruthy();
    expect(refreshed()).toBeNull();
    expect(screen.queryByText(landingCopy.refreshed.free)).toBeNull();
  });
});

describe("the refreshed landing page", () => {
  const heading = (name: string) => screen.queryByRole("heading", { name });

  it("offers the same free plan and sign-up link in the hero and closing invitation", () => {
    mocks.shelf = answer(true, ["Rust"]);
    render(<LandingPage />);
    const links = screen.getAllByRole("link", { name: landingCopy.hero.cta });
    expect(links).toHaveLength(2);
    for (const link of links) {
      expect(link.getAttribute("href")).toBe("/sign-up");
      const section = within(link.closest("section")!);
      expect(section.getByText(landingCopy.refreshed.free)).toBeTruthy();
      expect(section.getByText(landingCopy.refreshed.noCard)).toBeTruthy();
    }
    const closing = screen.getByRole("region", {
      name: "Your shelf is waiting.",
    });
    expect(closing.contains(links[1])).toBe(true);
  });

  it("mentions Apple in the invitation only when offered at sign-up", () => {
    mocks.shelf = answer(true, ["Rust"]);
    const view = render(<LandingPage />);
    expect(
      screen.getByText("Sign in with Discord, Twitch or Google."),
    ).toBeTruthy();
    mocks.providers.mockReturnValue(["discord", "twitch", "google", "apple"]);
    view.rerender(<LandingPage />);
    expect(
      screen.getByText("Sign in with Discord, Twitch, Google or Apple."),
    ).toBeTruthy();
  });

  it("opens on a book, and follows the shelf as books are picked and put back", () => {
    mocks.shelf = answer(true, ["Rust", "Celeste", "Tunic"]);
    const { container } = render(<LandingPage />);
    const banner = () => container.querySelector(".rs-game-banner h2");
    const opening = banner()!.textContent!;
    expect(screen.getByText(landingCopy.refreshed.hint)).toBeTruthy();
    expect(container.querySelectorAll(".rs-row")).toHaveLength(3);

    const other = ["Rust", "Celeste", "Tunic"].find(
      (name) => name !== opening,
    )!;
    fireEvent.click(
      screen.getByRole("button", { name: new RegExp(`^${other}`) }),
    );
    expect(heading(other)).toBeTruthy();
    expect(heading(opening)).toBeNull();
    expect(screen.queryByText(landingCopy.refreshed.hint)).toBeNull();

    // Put back: every game's clips, each saying which game it is from.
    fireEvent.click(screen.getByRole("button", { name: /Pulled out/ }));
    expect(banner()).toBeNull();
    expect(container.querySelectorAll(".rs-row-game").length).toBeGreaterThan(
      1,
    );
  });

  it("offers nothing to press in the example, only in the shelf and the ways in", () => {
    mocks.shelf = answer(true, ["Rust", "Celeste", "Tunic"]);
    const { container } = render(<LandingPage />);
    const example = screen.getByRole("region", {
      name: landingCopy.example.label,
    });
    expect(example.querySelectorAll("a, button")).toHaveLength(0);
    expect(container.querySelector('a[href="/sign-up"]')).toBeTruthy();
    expect(container.querySelector('a[href="/sign-in"]')).toBeTruthy();
    expect(container.querySelectorAll("h1")).toHaveLength(1);
  });

  it("falls back to the built-in books when there are no popular games yet", () => {
    mocks.shelf = answer(true, []);
    const { container } = render(<LandingPage />);
    expect(container.querySelector(".rs-game-banner.cloth")).toBeTruthy();
  });
});
