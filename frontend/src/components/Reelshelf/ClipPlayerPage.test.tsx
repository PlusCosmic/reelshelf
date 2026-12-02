// @vitest-environment jsdom
import type { ReactNode } from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, render } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Clip, PlaylistWithDetails } from "@/api-client";
import { ClipPlayerPage } from "./ClipPlayerPage";

const mocks = vi.hoisted(() => ({
  navigate: vi.fn(),
  back: vi.fn(),
  markViewed: vi.fn(),
  bin: vi.fn(async (target: { clipIds: string[] }) => target.clipIds),
  clips: new Map<string, unknown>(),
  playlist: null as unknown,
  neighbours: undefined as unknown,
  fromList: false,
  currentUserId: "owner",
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <a>{children}</a>,
  useNavigate: () => mocks.navigate,
  useRouter: () => ({ history: { back: mocks.back } }),
  useRouterState: ({
    select,
  }: {
    select: (state: { location: { state: object } }) => unknown;
  }) => select({ location: { state: { fromList: mocks.fromList } } }),
}));

vi.mock("./BinToast", () => ({
  useBin: () => ({ bin: mocks.bin, pending: false }),
}));

vi.mock("@/hooks/bin.queries", () => ({
  useRestoreClips: () => ({ mutate: vi.fn(), isPending: false }),
}));

vi.mock("@/hooks/queries", () => ({
  useClip: (clipId: string) => ({
    data: mocks.clips.get(clipId),
    isLoading: false,
    isError: false,
  }),
  useMarkAsViewed: () => ({ mutate: mocks.markViewed, isPending: false }),
  useCurrentUser: () => ({ data: { id: mocks.currentUserId } }),
}));

vi.mock("@/hooks/clips.queries", () => ({
  useClipNeighbours: () => ({
    data: mocks.neighbours,
    refetch: async () => ({ data: mocks.neighbours }),
  }),
  useClipSession: () => ({ data: undefined }),
  useClipsInfinite: () => ({ data: undefined }),
}));

vi.mock("@/shared/services/playlists", () => ({
  fetchPlaylistById: () => Promise.resolve(mocks.playlist),
}));

vi.mock("./useLibraryData", () => ({
  useLibraryData: () => ({ categories: [], categoryTotals: [] }),
}));

vi.mock("./ReelshelfPrimitives", () => ({
  ClipGrid: () => null,
  ClipThumb: () => null,
  LegendPlate: () => null,
  PlayerActions: () => null,
  SharedIndicator: () => null,
}));

vi.mock("@/shared/utils/videoStream", () => ({
  attachStream: () => () => undefined,
}));

function clip(
  clipId: string,
  isViewed = false,
  overrides: Partial<Clip> = {},
): Clip {
  return {
    clipId,
    ownerId: "owner",
    categorySlug: "apex-legends",
    gameCategoryId: "game",
    createdAt: new Date("2026-10-01T20:00:00Z"),
    tags: [],
    isViewed,
    binnedAt: null,
    share: { shared: false },
    video: {
      title: `Clip ${clipId}`,
      status: "ready",
      encodeProgress: 100,
      durationSeconds: 30,
      storageBytes: 1_000,
      thumbnailUrl: `https://media.example/clips/${clipId}/v1/thumbnail.jpg`,
      sources: [
        {
          url: `https://media.example/clips/${clipId}/v1/av1.mp4`,
          type: "video/mp4",
        },
      ],
    },
    ...overrides,
  } as unknown as Clip;
}

function collection(...clips: Clip[]): PlaylistWithDetails {
  return {
    id: "night",
    name: "Friday night",
    clips: clips.map((item, position) => ({
      id: `item-${position}`,
      clipId: item.clipId,
      position,
      clipDetails: item,
    })),
  } as unknown as PlaylistWithDetails;
}

function renderPage(
  clipId: string,
  collectionId?: string,
  list?: Record<string, unknown>,
) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  const view = render(
    <QueryClientProvider client={client}>
      <ClipPlayerPage
        slug="apex-legends"
        clipId={clipId}
        collectionId={collectionId}
        list={list}
      />
    </QueryClientProvider>,
  );
  const video = view.container.querySelector("video");
  if (!video) throw new Error("No video player");
  return { ...view, video };
}

beforeEach(() => {
  vi.stubGlobal(
    "ResizeObserver",
    class {
      observe() {}
      disconnect() {}
    },
  );
  mocks.currentUserId = "owner";
  mocks.clips = new Map(
    [clip("a"), clip("b"), clip("c", true)].map((item) => [item.clipId, item]),
  );
  mocks.playlist = collection(
    mocks.clips.get("a") as Clip,
    mocks.clips.get("b") as Clip,
  );
});

afterEach(() => {
  mocks.neighbours = undefined;
  mocks.fromList = false;
  cleanup();
  vi.clearAllMocks();
  vi.unstubAllGlobals();
});

describe("ClipPlayerPage", () => {
  it("plays the clip over its thumbnail and reuses the same video element across clip switches", () => {
    const view = renderPage("a");
    expect(view.video.getAttribute("poster")).toBe(
      "https://media.example/clips/a/v1/thumbnail.jpg",
    );
    expect(view.video.controls).toBe(true);
    expect(view.video.autoplay).toBe(true);

    view.rerender(
      <QueryClientProvider client={new QueryClient()}>
        <ClipPlayerPage slug="apex-legends" clipId="b" />
      </QueryClientProvider>,
    );
    expect(view.container.querySelector("video")).toBe(view.video);
  });

  it("advances through a collection on ended, and stops at the end or outside a collection", async () => {
    const first = renderPage("a", "night");
    await first.findAllByText("Clip 1 of 2");
    first.video.dispatchEvent(new Event("ended"));
    expect(mocks.navigate).toHaveBeenCalledWith({
      to: "/games/$slug/$clipId",
      params: { slug: "apex-legends", clipId: "b" },
      search: { collection: "night" },
    });
    cleanup();
    mocks.navigate.mockClear();

    const last = renderPage("b", "night");
    await last.findAllByText("Clip 2 of 2");
    last.video.dispatchEvent(new Event("ended"));
    cleanup();

    const alone = renderPage("a");
    alone.video.dispatchEvent(new Event("ended"));
    expect(mocks.navigate).not.toHaveBeenCalled();
  });

  it("marks unviewed clips watched once on loadedmetadata and skips already-watched clips", () => {
    const view = renderPage("a");
    expect(mocks.markViewed).not.toHaveBeenCalled();

    view.video.dispatchEvent(new Event("loadedmetadata"));
    view.video.dispatchEvent(new Event("loadedmetadata"));
    expect(mocks.markViewed).toHaveBeenCalledTimes(1);
    expect(mocks.markViewed).toHaveBeenCalledWith("a");

    view.rerender(
      <QueryClientProvider client={new QueryClient()}>
        <ClipPlayerPage slug="apex-legends" clipId="b" />
      </QueryClientProvider>,
    );
    view.video.dispatchEvent(new Event("loadedmetadata"));
    expect(mocks.markViewed.mock.calls).toEqual([["a"], ["b"]]);

    cleanup();
    mocks.markViewed.mockClear();
    const watched = renderPage("c");
    watched.video.dispatchEvent(new Event("loadedmetadata"));
    expect(mocks.markViewed).not.toHaveBeenCalled();
  });

  it("shows processing progress without mounting video, then transitions to the player when ready", () => {
    const processing = clip("p");
    processing.video = {
      ...processing.video,
      status: "processing",
      encodeProgress: 42,
      thumbnailUrl: null,
      sources: [],
    };
    mocks.clips.set("p", processing);
    const client = new QueryClient();
    const page = () => (
      <QueryClientProvider client={client}>
        <ClipPlayerPage slug="apex-legends" clipId="p" />
      </QueryClientProvider>
    );
    const view = render(page());

    expect(view.container.querySelector("video")).toBeNull();
    expect(view.getByRole("status").textContent).toContain("Processing 42%");
    expect(view.queryByText("This clip can't play on this device.")).toBeNull();
    expect(view.container.querySelector(".rs-player img")).toBeNull();
    expect(
      (view.container.querySelector(".rs-player") as HTMLElement).style
        .backgroundImage,
    ).not.toContain("url(");

    // Thumbnail arrives while still processing, then clip becomes ready.
    mocks.clips.set("p", clip("p"));
    view.rerender(page());
    expect(view.container.querySelector("video")).not.toBeNull();
    expect(view.queryByRole("status")).toBeNull();
  });

  it("bins the clip with X, steps down its list, and navigates back to it when undone", async () => {
    mocks.fromList = true;
    mocks.neighbours = { older: mocks.clips.get("b"), newer: null };
    renderPage("a", undefined, { tag: "whiff" });

    window.dispatchEvent(new KeyboardEvent("keydown", { key: "x" }));
    await vi.waitFor(() => expect(mocks.navigate).toHaveBeenCalled());

    expect(mocks.bin).toHaveBeenCalledWith(
      { clipIds: ["a"] },
      expect.objectContaining({ onUndone: expect.any(Function) }),
    );
    expect(mocks.navigate).toHaveBeenCalledWith({
      to: "/games/$slug/$clipId",
      params: { slug: "apex-legends", clipId: "b" },
      search: { tag: "whiff" },
      replace: true,
      state: { fromList: true },
    });

    mocks.navigate.mockClear();
    const options = (mocks.bin.mock.calls[0] as unknown[])[1] as {
      onUndone: (clipIds: string[]) => void;
    };
    act(() => options.onUndone(["a"]));
    expect(mocks.navigate).toHaveBeenCalledWith({
      to: "/games/$slug/$clipId",
      params: { slug: "apex-legends", clipId: "a" },
      search: { tag: "whiff" },
      replace: true,
      state: { fromList: true },
    });
  });

  it("goes back to the list once the last clip in it is binned", async () => {
    mocks.fromList = true;
    mocks.neighbours = { older: null, newer: null };
    renderPage("a");

    window.dispatchEvent(new KeyboardEvent("keydown", { key: "x" }));

    await vi.waitFor(() => expect(mocks.back).toHaveBeenCalled());
    expect(mocks.navigate).not.toHaveBeenCalled();
  });

  it("ignores X and Delete for non-owners, already-binned clips, or while typing in an input", () => {
    // Non-owner
    mocks.currentUserId = "other-user";
    renderPage("a");
    window.dispatchEvent(new KeyboardEvent("keydown", { key: "x" }));
    window.dispatchEvent(new KeyboardEvent("keydown", { key: "Delete" }));
    expect(mocks.bin).not.toHaveBeenCalled();
    cleanup();

    // Already binned
    mocks.currentUserId = "owner";
    mocks.clips.set(
      "binned",
      clip("binned", false, { binnedAt: new Date("2026-10-02T00:00:00Z") }),
    );
    renderPage("binned");
    window.dispatchEvent(new KeyboardEvent("keydown", { key: "x" }));
    window.dispatchEvent(new KeyboardEvent("keydown", { key: "Delete" }));
    expect(mocks.bin).not.toHaveBeenCalled();
    cleanup();

    // Typing inside an <input>
    const view = renderPage("a");
    const input = document.createElement("input");
    view.container.appendChild(input);
    input.dispatchEvent(
      new KeyboardEvent("keydown", { key: "x", bubbles: true }),
    );
    input.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Delete", bubbles: true }),
    );
    expect(mocks.bin).not.toHaveBeenCalled();
  });

  it("keeps with K while sorting (counting rapid presses once) and ends with That's the lot.", async () => {
    window.sessionStorage.clear();
    mocks.neighbours = { older: mocks.clips.get("b"), newer: null };
    const view = renderPage("a", undefined, { sort: true });

    for (let press = 0; press < 3; press++)
      window.dispatchEvent(new KeyboardEvent("keydown", { key: "k" }));

    expect(mocks.navigate).toHaveBeenCalledTimes(1);
    expect(mocks.navigate).toHaveBeenCalledWith(
      expect.objectContaining({
        params: { slug: "apex-legends", clipId: "b" },
        search: { sort: true },
      }),
    );
    await vi.waitFor(() =>
      expect(view.container.textContent).toContain("1 kept · 0 binned"),
    );

    mocks.navigate.mockClear();
    mocks.neighbours = { older: null, newer: mocks.clips.get("c") };
    view.rerender(
      <QueryClientProvider client={new QueryClient()}>
        <ClipPlayerPage slug="apex-legends" clipId="b" list={{ sort: true }} />
      </QueryClientProvider>,
    );
    window.dispatchEvent(new KeyboardEvent("keydown", { key: "k" }));

    expect(mocks.navigate).not.toHaveBeenCalled();
    expect(await view.findByText("That's the lot.")).toBeTruthy();
  });

  it("takes an undone bin off the sort tally and carries on sorting", async () => {
    window.sessionStorage.clear();
    mocks.neighbours = { older: null, newer: null };
    const view = renderPage("a", undefined, { sort: true });

    window.dispatchEvent(new KeyboardEvent("keydown", { key: "x" }));
    expect(await view.findByText("That's the lot.")).toBeTruthy();
    expect(view.container.textContent).toContain("binned 1 clip");

    const options = (mocks.bin.mock.calls[0] as unknown[])[1] as {
      onUndone: (clipIds: string[]) => void;
    };
    act(() => options.onUndone(["a"]));

    await vi.waitFor(() =>
      expect(view.container.textContent).toContain("0 kept · 0 binned"),
    );
    expect(view.queryByText("That's the lot.")).toBeNull();
  });
});
