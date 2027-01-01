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
import { builtInShelf, shelfCycleMs } from "./landingShelf";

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
  vi.unstubAllGlobals();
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
    expect(screen.queryByText("Who can see my clips?")).toBeNull();
  });
});

describe("the refreshed landing page", () => {
  function showShelf(reducedMotion = false) {
    vi.stubGlobal("matchMedia", (media: string) => ({
      matches: reducedMotion,
      media,
      addEventListener: () => {},
      removeEventListener: () => {},
    }));
    vi.stubGlobal(
      "IntersectionObserver",
      class {
        constructor(private readonly callback: IntersectionObserverCallback) {}
        observe() {
          this.callback(
            [{ isIntersecting: true } as IntersectionObserverEntry],
            this as unknown as IntersectionObserver,
          );
        }
        disconnect() {}
      },
    );
  }

  const wait = () => act(() => vi.advanceTimersByTime(shelfCycleMs));
  const cover = () =>
    screen
      .getByRole("img", { name: landingCopy.shelfDemo.label })
      .querySelector(".rs-book-face-cover img")
      ?.getAttribute("src");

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

  it("opens the privacy answer first and lets visitors expand questions independently", () => {
    mocks.shelf = answer(true, ["Rust"]);
    render(<LandingPage />);
    const faq = screen.getByRole("region", { name: "Before you start." });
    const questions = Array.from(faq.querySelectorAll("details"));
    expect(questions.map((item) => item.open)).toEqual([
      true,
      false,
      false,
      false,
    ]);

    fireEvent.click(
      within(faq).getByText("What counts towards my 100 minutes?"),
    );
    expect(questions[2].open).toBe(true);
    expect(questions[0].open).toBe(true);
    fireEvent.click(within(faq).getByText("Who can see my clips?"));
    expect(questions[0].open).toBe(false);
    expect(questions[2].open).toBe(true);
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

  it("goes straight from a display shelf to the illustrated features", () => {
    mocks.shelf = answer(true, ["Rust", "Celeste", "Tunic"]);
    const { container } = render(<LandingPage />);
    const shelf = screen.getByRole("img", {
      name: landingCopy.shelfDemo.label,
    });
    expect(shelf.querySelector(".rs-bookcase-row")?.hasAttribute("inert")).toBe(
      true,
    );
    expect(shelf.querySelectorAll(".rs-book-face")).toHaveLength(1);
    expect(shelf.querySelectorAll(".rs-book-spine")).toHaveLength(2);
    expect(
      container.querySelector(".rs-game-banner, .rs-filmstrip, .rs-front-hint"),
    ).toBeNull();
    expect(screen.getAllByRole("heading", { level: 2 })[0]).toBe(refreshed());
    expect(screen.getByRole("link", { name: "IGDB" })).toBeTruthy();
    expect(container.querySelector('a[href="/sign-in"]')).toBeTruthy();
    expect(container.querySelectorAll("h1")).toHaveLength(1);
  });

  it("cycles from the middle book and lets visitors pause and resume under the shelf", () => {
    showShelf();
    mocks.shelf = answer(true, []);
    render(<LandingPage />);
    const middle = Math.floor(builtInShelf.length / 2);
    expect(cover()).toBe(builtInShelf[middle].coverUrl);
    wait();
    expect(cover()).toBe(builtInShelf[middle + 1].coverUrl);
    fireEvent.click(screen.getByRole("button", { name: "Pause shelf" }));
    wait();
    expect(cover()).toBe(builtInShelf[middle + 1].coverUrl);
    fireEvent.click(screen.getByRole("button", { name: "Resume shelf" }));
    wait();
    expect(cover()).toBe(builtInShelf[middle + 2].coverUrl);
    wait();
    expect(cover()).toBe(builtInShelf[0].coverUrl);
  });

  it("starts paused with reduced motion and cycles only on request", () => {
    showShelf(true);
    mocks.shelf = answer(true, ["Rust", "Celeste", "Tunic"]);
    render(<LandingPage />);
    const initial = cover();
    expect(initial).toBeTruthy();
    wait();
    expect(cover()).toBe(initial);
    fireEvent.click(screen.getByRole("button", { name: "Resume shelf" }));
    wait();
    expect(cover()).not.toBe(initial);
  });

  it("omits the motion control for a single game", () => {
    showShelf();
    mocks.shelf = answer(true, ["Rust"]);
    render(<LandingPage />);
    expect(cover()).toBe("https://images.example/Rust.jpg");
    expect(screen.queryByRole("button", { name: "Pause shelf" })).toBeNull();
  });
});
