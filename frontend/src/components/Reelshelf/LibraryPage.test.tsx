// @vitest-environment jsdom
import { useImperativeHandle, type ReactNode, type Ref } from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { LibraryPage } from "./LibraryPage";

const mocks = vi.hoisted(() => ({
  navigate: vi.fn(),
  focusShelf: vi.fn(),
  features: [] as string[],
  drawn: { wooden: undefined as unknown, groupBy: undefined as unknown },
  location: {
    pathname: "/",
    search: {} as Record<string, unknown>,
    state: {} as Record<string, unknown>,
  },
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <a>{children}</a>,
  useNavigate: () => mocks.navigate,
  useRouterState: ({
    select,
  }: {
    select: (state: { location: typeof mocks.location }) => unknown;
  }) => select({ location: mocks.location }),
}));

vi.mock("@/components/AddCategoryModal", () => ({
  AddCategoryModal: () => null,
}));
vi.mock("@/components/AddClips/TwitchBookStrip", () => ({
  TwitchBookStrip: () => null,
}));
vi.mock("@/components/AddClips/twitchSuggestions", () => ({
  twitchSuggestionsKey: ["twitch"],
  useTwitchSuggestions: () => ({
    byCategory: new Map(),
    ghosts: [],
    dismissGame: vi.fn(),
  }),
}));
vi.mock("@/components/AddClips/UploadsProvider", () => ({
  useUploads: () => ({ addClips: () => [] }),
}));
vi.mock("@/hooks/queries", () => ({
  useAddGameFromIgdb: () => ({ mutate: vi.fn() }),
  useRemoveShelfBook: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useSetShelfOrder: () => ({ mutate: vi.fn() }),
}));
vi.mock("@/hooks/clips.queries", () => ({
  useClipLegends: () => ({ data: [] }),
  useClipsInfinite: () => ({ data: { pages: [{ clips: [], totalClips: 0 }] } }),
  useTopTags: () => ({ data: [] }),
}));
vi.mock("@/hooks/clipSearch.queries", () => ({
  useClipSearchAvailable: () => false,
}));
vi.mock("@/hooks/featureFlags.queries", () => ({
  useFeature: (key: string) => mocks.features.includes(key),
}));
vi.mock("./BinToast", () => ({
  useBin: () => ({
    bin: vi.fn(),
    pending: false,
    move: vi.fn(),
    moving: false,
  }),
}));
vi.mock("./useLibraryData", () => ({
  useLibraryData: () => ({
    categories: [
      { id: "warzone", name: "Call of Duty: Warzone", slug: "warzone" },
    ],
    categoryTotals: [
      {
        gameCategoryId: "warzone",
        clipCount: 424,
        unviewedCount: 142,
        durationSeconds: 0,
        storageBytes: 0,
      },
    ],
    totals: {
      clipCount: 1189,
      unviewedCount: 794,
      durationSeconds: 0,
      storageBytes: 0,
    },
    binnedCount: 0,
    isLoading: false,
    isError: false,
  }),
}));
vi.mock("./Bookcase", () => ({
  Bookcase: ({
    ref,
    wooden,
  }: {
    ref?: Ref<{ focus: () => void }>;
    wooden?: boolean;
  }) => {
    mocks.drawn.wooden = wooden;
    useImperativeHandle(ref, () => ({ focus: mocks.focusShelf }));
    return null;
  },
}));
vi.mock("./GameBanner", () => ({ GameBanner: () => null }));
vi.mock("./UploaderHint", () => ({ UploaderHint: () => null }));
vi.mock("./ReelshelfPrimitives", () => ({
  PagedClipGrid: ({ groupBy }: { groupBy?: string }) => {
    mocks.drawn.groupBy = groupBy;
    return null;
  },
  StatLine: () => null,
}));

function renderPage(selectedSlug: string | null = null) {
  const client = new QueryClient();
  const page = () => (
    <QueryClientProvider client={client}>
      <LibraryPage selectedSlug={selectedSlug} />
    </QueryClientProvider>
  );
  const view = render(page());
  return { ...view, redraw: () => view.rerender(page()) };
}

beforeEach(() => {
  vi.useFakeTimers();
  mocks.location = { pathname: "/", search: {}, state: {} };
  mocks.features = [];
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.clearAllMocks();
  // jsdom has no scrollIntoView; a test that needs one puts its own in place.
  delete (Element.prototype as { scrollIntoView?: unknown }).scrollIntoView;
});

describe("LibraryPage", () => {
  it("leaves <main> to the app shell and keeps its unseen file input out of the Tab order", () => {
    const { container } = renderPage("warzone");
    expect(container.querySelector("main")).toBeNull();
    expect(container.firstElementChild?.tagName).toBe("DIV");
    expect(container.firstElementChild?.className).toBe("rs-library-route");

    const picker =
      container.querySelector<HTMLInputElement>('input[type="file"]')!;
    expect(picker.getAttribute("aria-label")).toBe("Choose clips to add");
    expect(picker.tabIndex).toBe(-1);
  });

  it("has the wooden shelf and night headings only with the library refresh on", () => {
    renderPage();
    expect(mocks.drawn).toEqual({ wooden: false, groupBy: "month" });
    cleanup();

    mocks.features = ["library-refresh"];
    renderPage();
    expect(mocks.drawn).toEqual({ wooden: true, groupBy: "night" });
  });

  it("shows a search typed in the bar from the list's start, and leaves the page alone for one typed above the list", () => {
    const scrollIntoView = vi.fn();
    Element.prototype.scrollIntoView = scrollIntoView;
    const { container, getByPlaceholderText, redraw } = renderPage();
    const list = container.querySelector(".rs-clips")!;
    const barSearch = getByPlaceholderText("Search every clip");
    const listSearch = getByPlaceholderText("Search clips, games, tags…");

    /** Types, lets the typing settle into the address, and has the router show the new address. */
    const search = (box: HTMLElement, value: string) => {
      fireEvent.change(box, { target: { value } });
      act(() => vi.advanceTimersByTime(300));
      expect(mocks.navigate).toHaveBeenLastCalledWith(
        expect.objectContaining({
          search: value ? { q: value } : {},
          replace: true,
          resetScroll: false,
        }),
      );
      // Nothing moves until the list itself has changed.
      const before = scrollIntoView.mock.calls.length;
      mocks.location = {
        ...mocks.location,
        search: value ? { q: value } : {},
      };
      redraw();
      return scrollIntoView.mock.calls.length - before;
    };

    expect(search(barSearch, "clutch")).toBe(1);
    expect(scrollIntoView.mock.contexts[0]).toBe(list);
    expect(scrollIntoView).toHaveBeenLastCalledWith({ block: "start" });

    // Clearing it from the bar is a new list too, shown from its start.
    expect(search(barSearch, "")).toBe(1);

    // The box above the list is already at the list's start; searching there must not move the page.
    expect(search(listSearch, "ace")).toBe(0);
    expect(scrollIntoView).toHaveBeenCalledTimes(2);
  });

  it("sends focus ahead to the shelf when the bar's way back to it is used", () => {
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => {});
    const { getByRole } = renderPage();

    // The bar is out of reach in a page that hasn't scrolled, as jsdom's never has; its button still works.
    fireEvent.click(
      getByRole("button", { name: "Back to shelf", hidden: true }),
    );
    expect(mocks.focusShelf).toHaveBeenCalledTimes(1);
    expect(scrollTo).toHaveBeenCalledWith({ top: 0, behavior: "smooth" });
    scrollTo.mockRestore();
  });
});
