// @vitest-environment jsdom
import { useState } from "react";
import { act, cleanup, fireEvent, render } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { GameShelfItem } from "./reelshelf-model";
import { ShelfBar } from "./ShelfBar";

/** Stands in for the browser's observer: the test says which marker is in the window. */
class FakeIntersectionObserver {
  static latest: FakeIntersectionObserver | null = null;
  constructor(private callback: IntersectionObserverCallback) {
    FakeIntersectionObserver.latest = this;
  }
  observe() {}
  disconnect() {}
  report(changes: Array<[target: Element, isIntersecting: boolean]>) {
    this.callback(
      changes.map(
        ([target, isIntersecting]) =>
          ({ target, isIntersecting }) as IntersectionObserverEntry,
      ),
      this as unknown as IntersectionObserver,
    );
  }
}

function game(name: string, clipCount: number, unviewedCount = 0) {
  return {
    id: name,
    name,
    slug: name.toLowerCase(),
    coverUrl: null,
    keyArtUrl: null,
    gameLogoUrl: null,
    isCustom: false,
    clothColor: null,
    clipCount,
    unviewedCount,
    durationSeconds: 0,
    sizeBytes: 0,
  } satisfies GameShelfItem;
}

const warzone = game("Call of Duty: Warzone", 424, 142);

function renderBar({
  initialQuery = "",
  takenOver = true,
}: { initialQuery?: string; takenOver?: boolean } = {}) {
  const onQueryChange = vi.fn();
  const onChoose = vi.fn();
  function Harness() {
    const [query, setQuery] = useState(initialQuery);
    return (
      <ShelfBar
        shelf={[warzone]}
        selected={null}
        unviewedTotal={794}
        clipTotal={1189}
        query={query}
        onQueryChange={(value) => {
          onQueryChange(value);
          setQuery(value);
        }}
        onChoose={onChoose}
        onBackToShelf={() => {}}
      />
    );
  }
  const view = render(<Harness />);
  const [underTopbar, underBar] = [
    ...view.container.querySelector(".rs-shelfbar-reach")!.children,
  ];
  /** Moves the page: whether any of the shelf shows below the topbar, and below the bar. */
  const scrollShelf = (belowTopbar: boolean, belowBar: boolean) =>
    act(() =>
      FakeIntersectionObserver.latest!.report([
        [underTopbar, belowTopbar],
        [underBar, belowBar],
      ]),
    );
  if (takenOver) scrollShelf(false, false);
  const bar = view.container.querySelector<HTMLElement>(".rs-shelfbar")!;
  const input = bar.querySelector("input")!;
  const toggle = bar.querySelector<HTMLButtonElement>(
    ".rs-shelfbar-search-toggle",
  )!;
  return { ...view, bar, input, toggle, onQueryChange, onChoose, scrollShelf };
}

beforeEach(() => {
  vi.stubGlobal("IntersectionObserver", FakeIntersectionObserver);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  FakeIntersectionObserver.latest = null;
});

describe("ShelfBar", () => {
  it("takes over once the shelf is under the topbar, and keeps the bar while the last of the shelf is behind it", () => {
    const { bar, scrollShelf } = renderBar({ takenOver: false });
    const shown = () =>
      !bar.inert && bar.getAttribute("aria-hidden") !== "true";

    // At the top of the page the shelf is the control.
    scrollShelf(true, true);
    expect(shown()).toBe(false);

    // Scrolling down: the shelf slips behind where the bar will be, but is not yet under the topbar.
    scrollShelf(true, false);
    expect(shown()).toBe(false);
    scrollShelf(false, false);
    expect(shown()).toBe(true);

    // A list shown from its start (a search that found little) leaves a sliver of the shelf under the topbar's
    // edge, behind the bar. The bar stays, so the search box being typed in keeps its focus.
    scrollShelf(true, false);
    expect(shown()).toBe(true);

    // Scrolling back up until the shelf shows beneath the bar hands control back to it.
    scrollShelf(true, true);
    expect(shown()).toBe(false);
  });

  it("names the way back to the shelf whether or not its words are showing", () => {
    const { getByRole } = renderBar();
    expect(
      getByRole("button", { name: "Back to shelf" }).getAttribute("aria-label"),
    ).toBe("Back to shelf");
  });

  it("opens the phone's search with focus in the box, and closing it clears the search and returns focus", () => {
    const { input, toggle, onQueryChange } = renderBar();
    expect(toggle.getAttribute("aria-label")).toBe("Search clips");
    expect(toggle.getAttribute("aria-expanded")).toBe("false");

    fireEvent.click(toggle);
    expect(document.activeElement).toBe(input);
    expect(toggle.getAttribute("aria-label")).toBe("Close search");
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    expect(input.closest(".rs-shelfbar-search")!.className).toContain("open");

    fireEvent.change(input, { target: { value: "clutch" } });
    expect(onQueryChange).toHaveBeenLastCalledWith("clutch");

    fireEvent.click(toggle);
    expect(onQueryChange).toHaveBeenLastCalledWith("");
    expect(input.value).toBe("");
    expect(document.activeElement).toBe(toggle);
    expect(toggle.getAttribute("aria-label")).toBe("Search clips");
    expect(input.closest(".rs-shelfbar-search")!.className).not.toContain(
      "open",
    );
  });

  it("shows a search that is still applied, so a narrowed list says so, and stays open while the box is emptied", () => {
    const { input, toggle, onQueryChange } = renderBar({
      initialQuery: "clutch",
    });
    // Nobody opened the search here (the query came from the address), but it is narrowing the list.
    expect(toggle.getAttribute("aria-label")).toBe("Close search");
    expect(input.closest(".rs-shelfbar-search")!.className).toContain("open");

    // Emptying the box by hand leaves it open and in focus to type the next search.
    act(() => input.focus());
    fireEvent.change(input, { target: { value: "" } });
    expect(input.closest(".rs-shelfbar-search")!.className).toContain("open");
    expect(document.activeElement).toBe(input);

    fireEvent.click(toggle);
    expect(input.closest(".rs-shelfbar-search")!.className).not.toContain(
      "open",
    );
    expect(onQueryChange).toHaveBeenCalledTimes(1);
  });

  it("hands focus back to the button that opened the list of games when it is closed from inside", () => {
    const { getByRole, queryByRole, bar, onChoose } = renderBar();
    const trigger = getByRole("button", { name: /^Showing All games/ });
    const games = () => queryByRole("group", { name: "Choose a game" });
    /** Presses something in the list as a keyboard would: with focus on it. */
    const press = (control: HTMLElement) => {
      control.focus();
      fireEvent.click(control);
    };

    // Choosing a game takes the list, and the option that had focus, off the page.
    fireEvent.click(trigger);
    press(getByRole("button", { name: /^Call of Duty: Warzone/ }));
    expect(onChoose).toHaveBeenLastCalledWith(warzone);
    expect(games()).toBeNull();
    expect(document.activeElement).toBe(trigger);

    fireEvent.click(trigger);
    press(getByRole("button", { name: /^All games/ }));
    expect(onChoose).toHaveBeenLastCalledWith(null);
    expect(document.activeElement).toBe(trigger);

    // So does closing it without choosing, by its button or by the backdrop behind a phone's sheet.
    fireEvent.click(trigger);
    press(getByRole("button", { name: "Close game list" }));
    expect(games()).toBeNull();
    expect(document.activeElement).toBe(trigger);

    fireEvent.click(trigger);
    trigger.blur();
    fireEvent.click(bar.querySelector(".rs-shelfbar-backdrop")!);
    expect(games()).toBeNull();
    expect(document.activeElement).toBe(trigger);
    expect(onChoose).toHaveBeenCalledTimes(2);
  });

  it("leaves focus where a press outside the list of games put it", () => {
    const { getByRole, queryByRole, input } = renderBar();
    fireEvent.click(getByRole("button", { name: /^Showing All games/ }));

    input.focus();
    fireEvent.pointerDown(input);
    expect(queryByRole("group", { name: "Choose a game" })).toBeNull();
    expect(document.activeElement).toBe(input);
  });

  it("writes counts in the switcher with thousands separators", () => {
    const { getByRole } = renderBar();
    fireEvent.click(
      getByRole("button", { name: /^Showing All games, 794 new/ }),
    );
    expect(getByRole("button", { name: /^All games/ }).textContent).toContain(
      `${(1189).toLocaleString()} clips`,
    );
  });

  it("uses the Reelshelf logo mark without its tile background for All games", () => {
    const { getByRole } = renderBar();
    const trigger = getByRole("button", { name: /^Showing All games/ });
    const triggerMark = trigger.querySelector("svg.rs-shelfbar-mark");
    expect(triggerMark).not.toBeNull();
    expect(triggerMark!.classList.contains("rs-brand-logo-mark")).toBe(true);
    expect(triggerMark!.classList.contains("bare")).toBe(true);
    expect(triggerMark!.querySelector(".tile")).toBeNull();
    expect(triggerMark!.querySelector(".shelf")).not.toBeNull();
    expect(triggerMark!.querySelectorAll(".band").length).toBeGreaterThan(0);

    fireEvent.click(trigger);
    const option = getByRole("button", { name: /^All games/ });
    const optionMark = option.querySelector("svg.rs-shelfbar-mark");
    expect(optionMark).not.toBeNull();
    expect(optionMark!.classList.contains("bare")).toBe(true);
    expect(optionMark!.querySelector(".tile")).toBeNull();
  });
});
