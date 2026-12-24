// @vitest-environment jsdom
import { cleanup, render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Clip } from "@/api-client";
import { BinPage } from "./BinPage";

const mocks = vi.hoisted(() => ({
  clips: [] as Clip[],
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => (
    <a href={to}>{children}</a>
  ),
}));

vi.mock("@/hooks/bin.queries", () => ({
  useClipBin: () => ({
    data: {
      pages: [
        {
          clips: mocks.clips,
          totalClips: mocks.clips.length,
          totalPages: 1,
          retentionDays: 30,
        },
      ],
    },
    isLoading: false,
    isError: false,
    hasNextPage: false,
    isFetchingNextPage: false,
    fetchNextPage: vi.fn(),
  }),
  useRestoreClips: () => ({ mutate: vi.fn(), isPending: false }),
  useDeleteBinnedClips: () => ({ mutate: vi.fn(), isPending: false }),
}));

vi.mock("./BinToast", () => ({
  useBin: () => ({ announceRestored: vi.fn() }),
}));

vi.mock("./useLibraryData", () => ({
  useLibraryData: () => ({ categories: [] }),
}));

afterEach(() => {
  cleanup();
  mocks.clips = [];
});

function binned(clipId: string, title: string): Clip {
  return {
    clipId,
    ownerId: "owner",
    videoId: `video-${clipId}`,
    gameCategoryId: "valheim",
    categorySlug: "valheim",
    createdAt: new Date("2026-12-01T12:00:00Z"),
    video: {
      id: `video-${clipId}`,
      title,
      durationSeconds: 42,
      status: "ready",
      encodeProgress: 100,
      storageBytes: 1000,
      uploadedAt: new Date("2026-12-01T12:00:00Z"),
      thumbnailUrl: null,
      sources: [],
    },
    tags: [],
    isViewed: true,
    share: { shared: false },
    gameMetadata: null,
    legend: null,
    binnedAt: new Date("2026-12-20T12:00:00Z"),
  };
}

describe("BinPage", () => {
  // The app shell is the page's <main>; a second one inside it leaves two main landmarks.
  it("brings no <main> of its own, empty or not, and names the page in one level-one heading", () => {
    const empty = render(<BinPage />);
    expect(empty.container.querySelector("main")).toBeNull();
    expect(screen.getByText("The bin is empty.")).toBeTruthy();
    expect(
      screen
        .getAllByRole("heading", { level: 1 })
        .map((heading) => heading.textContent),
    ).toEqual(["Bin"]);
    empty.unmount();

    mocks.clips = [binned("a", "Troll ambush"), binned("b", "Boat trip")];
    const { container } = render(<BinPage />);
    expect(container.querySelector("main")).toBeNull();
    expect(container.querySelector(".rs-bin-page")).toBeTruthy();
    expect(screen.getByText("Troll ambush")).toBeTruthy();
    expect(screen.getAllByRole("heading", { level: 1 })).toHaveLength(1);
    expect(
      screen
        .getByRole("link", { name: "Back to your library" })
        .getAttribute("href"),
    ).toBe("/");
  });
});
