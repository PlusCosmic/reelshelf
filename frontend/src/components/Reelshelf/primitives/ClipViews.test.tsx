// @vitest-environment jsdom
import { cleanup, fireEvent, render } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ReactNode } from "react";
import type { Clip } from "@/api-client";
import { emptySelection } from "../clipSelection";
import { ClipThumb } from "./ClipRowContent";
import { ClipGrid } from "./ClipViews";

vi.mock("@/components/AddClips/UploadsProvider", () => ({
  useUploadForClip: () => null,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({
    children,
    className,
  }: {
    children: ReactNode;
    className?: string;
  }) => <a className={className}>{children}</a>,
}));

afterEach(() => cleanup());

function clip(thumbnailUrl: string | null): Clip {
  return {
    clipId: "a",
    tags: [],
    share: { shared: false },
    video: {
      title: "Clip",
      status: "processing",
      encodeProgress: 0,
      durationSeconds: 0,
      thumbnailUrl,
      sources: [],
    },
  } as unknown as Clip;
}

describe("ClipThumb", () => {
  it("renders no image until a thumbnail exists and recovers when a new URL arrives after an error", () => {
    const view = render(<ClipThumb clip={clip(null)} />);
    expect(view.container.querySelector("img")).toBeNull();

    view.rerender(<ClipThumb clip={clip("https://cdn.example/old.jpg")} />);
    const failed = view.container.querySelector("img")!;
    fireEvent.error(failed);
    expect(failed.style.display).toBe("none");

    view.rerender(<ClipThumb clip={clip("https://cdn.example/new.jpg")} />);
    const fresh = view.container.querySelector("img")!;
    expect(fresh.getAttribute("src")).toBe("https://cdn.example/new.jpg");
    expect(fresh.style.display).toBe("");
  });
});

function rowClip(clipId: string, legend: string | null): Clip {
  return {
    ...clip(null),
    clipId,
    categorySlug: "apex-legends",
    isViewed: true,
    legend,
  } as Clip;
}

describe("ClipGrid legend column", () => {
  const clips = [
    rowClip("a", "Mad Maggie"),
    rowClip("w", "Wraith"),
    rowClip("b", null),
  ];

  it("shows the legend portrait in one game's list, keeping the column for a clip without one", () => {
    const view = render(
      <ClipGrid
        clips={clips}
        categories={[]}
        variant="filmstrip"
        showGame={false}
      />,
    );
    const cells = view.container.querySelectorAll(".rs-row-legend");
    expect(cells).toHaveLength(3);
    expect(cells[0].textContent).toContain("Mad Maggie");
    expect(cells[0].querySelector("img")?.getAttribute("src")).toBe(
      "/apex-legends/mad-maggie.png",
    );
    expect(cells[1].querySelector("img")?.getAttribute("src")).toBe(
      "/apex-legends/wraith.png",
    );
    expect(cells[2].textContent).toBe("");
  });

  it("leaves the legend out of a list that shows each clip's game", () => {
    const view = render(
      <ClipGrid clips={clips} categories={[]} variant="filmstrip" />,
    );
    expect(view.container.querySelector(".has-legend")).toBeNull();
    expect(view.container.textContent).not.toContain("Mad Maggie");
  });

  it("adds no column to a game whose clips have no legend", () => {
    const view = render(
      <ClipGrid
        clips={[rowClip("c", null)]}
        categories={[]}
        variant="filmstrip"
        showGame={false}
      />,
    );
    expect(view.container.querySelector(".rs-row-legend")).toBeNull();
  });
});

describe("ClipGrid headings", () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ["Date"] });
    vi.setSystemTime(new Date(2026, 11, 20, 12));
  });
  afterEach(() => vi.useRealTimers());

  const recorded = (clipId: string, ...at: [number, number, number, number]) =>
    ({ ...rowClip(clipId, null), createdAt: new Date(...at) }) as Clip;
  const clips = [
    recorded("late", 2026, 11, 19, 2),
    recorded("evening", 2026, 11, 18, 21),
    recorded("new-year", 2026, 0, 1, 1),
    recorded("older", 2025, 11, 30, 20),
  ];
  const nightTitle = (year: number, month: number, day: number) =>
    new Intl.DateTimeFormat(undefined, {
      weekday: "long",
      day: "numeric",
      month: "long",
    }).format(new Date(year, month, day));
  const headings = (container: HTMLElement) =>
    [...container.querySelectorAll("h3")].map((heading) =>
      [...heading.querySelectorAll("span")].map((part) => part.textContent),
    );

  it("heads each night with its date and count, keeping a clip from after midnight with the evening before", () => {
    const { container } = render(
      <ClipGrid
        clips={clips}
        categories={[]}
        variant="filmstrip"
        groupBy="night"
      />,
    );
    expect(headings(container)).toEqual([
      [nightTitle(2026, 11, 18), "2 clips"],
      // 1am on New Year's Day is still New Year's Eve, in last year.
      [nightTitle(2025, 11, 31), "2025", "1 clip"],
      [nightTitle(2025, 11, 30), "2025", "1 clip"],
    ]);
  });

  it("leaves the count off the last night while there may be more of it to load", () => {
    const { container } = render(
      <ClipGrid
        clips={clips}
        categories={[]}
        variant="filmstrip"
        groupBy="night"
        hasMore
      />,
    );
    expect(headings(container).map((parts) => parts.at(-1))).toEqual([
      "2 clips",
      "1 clip",
      "2025",
    ]);
  });

  it("chooses every clip from a night", () => {
    const onSet = vi.fn();
    const { getByRole } = render(
      <ClipGrid
        clips={clips}
        categories={[]}
        variant="filmstrip"
        groupBy="night"
        choosing={{ selection: emptySelection, onToggle: vi.fn(), onSet }}
      />,
    );
    fireEvent.click(
      getByRole("checkbox", {
        name: `Select every clip from ${nightTitle(2026, 11, 18)}`,
      }),
    );
    expect(onSet).toHaveBeenCalledWith(["late", "evening"], true);
  });

  it("heads months with their year and no count", () => {
    const { container } = render(
      <ClipGrid
        clips={clips}
        categories={[]}
        variant="filmstrip"
        groupBy="month"
      />,
    );
    const month = (at: Date) =>
      new Intl.DateTimeFormat(undefined, { month: "long" }).format(at);
    expect(headings(container)).toEqual([
      [month(new Date(2026, 11)), "2026"],
      [month(new Date(2026, 0)), "2026"],
      [month(new Date(2025, 11)), "2025"],
    ]);
  });
});
