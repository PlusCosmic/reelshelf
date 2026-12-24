// @vitest-environment jsdom
import {
  act,
  cleanup,
  fireEvent,
  render,
  screen,
} from "@testing-library/react";
import { createRef, useState } from "react";
import { afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { Bookcase, type BookcaseHandle } from "./Bookcase";
import { bookHeight, tallestBook, type GameShelfItem } from "./reelshelf-model";

afterEach(() => cleanup());

beforeAll(() => {
  window.matchMedia ??= ((query: string) => ({
    matches: query.includes("reduce"),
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

function book(id: string, name: string, clipCount: number): GameShelfItem {
  return {
    id,
    name,
    slug: id,
    coverUrl: null,
    keyArtUrl: null,
    gameLogoUrl: null,
    isCustom: false,
    clothColor: null,
    clipCount,
    unviewedCount: 0,
    durationSeconds: 0,
    sizeBytes: 0,
  };
}

const shelf = [
  book("apex", "Apex Legends", 12),
  book("celeste", "Celeste", 0),
  book("doom", "Doom", 3),
];

function renderShelf(arranging: boolean) {
  const onReorder = vi.fn();
  const onRemoveBook = vi.fn();
  const onSelect = vi.fn();
  const view = render(
    <Bookcase
      shelf={shelf}
      selectedId="doom"
      onSelect={onSelect}
      onPutBack={() => {}}
      onAddGame={() => {}}
      arranging={arranging}
      onReorder={onReorder}
      onRemoveBook={onRemoveBook}
    />,
  );
  return { ...view, onReorder, onRemoveBook, onSelect };
}

describe("Bookcase height", () => {
  it("builds the case for the tallest book there can be, so pulling one out can't change its height", () => {
    const heights = Array.from({ length: 500 }, (_, seed) => bookHeight(seed));
    expect(Math.max(...heights)).toBe(tallestBook);

    const view = renderShelf(false);
    const bookcase = view.container.querySelector<HTMLElement>(".rs-bookcase");
    expect(bookcase?.style.getPropertyValue("--tallest-book")).toBe(
      `${tallestBook}px`,
    );
    const spines =
      view.container.querySelectorAll<HTMLElement>(".rs-book-spine");
    expect(spines.length).toBe(2);
    for (const spine of spines)
      expect(
        parseFloat(spine.style.getPropertyValue("--book-h")),
      ).toBeLessThanOrEqual(tallestBook);
  });
});

describe("Bookcase arranging", () => {
  it("shows face-out selection and Add button normally, and turns books spine-out with Remove on empty ones when arranging", () => {
    const view = renderShelf(false);
    expect(screen.queryByRole("button", { name: /^Remove / })).toBeNull();
    expect(screen.getByRole("button", { name: "Add a game or category" }));
    expect(screen.getByRole("button", { pressed: true }).textContent).toBe(
      "Doom",
    );
    view.unmount();

    renderShelf(true);
    expect(screen.queryByRole("button", { pressed: true })).toBeNull();
    expect(
      screen.queryByRole("button", { name: "Add a game or category" }),
    ).toBeNull();
    const removes = screen.getAllByRole("button", {
      name: /^Remove /,
    });
    expect(removes.map((button) => button.getAttribute("aria-label"))).toEqual([
      "Remove Celeste",
    ]);
  });

  it("moves a book with arrow/End keys, announces where it went, and ignores select clicks while arranging", () => {
    const { onReorder, onSelect } = renderShelf(true);
    const apex = screen.getByRole("button", {
      name: /^Apex Legends, 12 clips\. Book 1 of 3/,
    });

    fireEvent.keyDown(apex, { key: "ArrowRight" });
    expect(onReorder).toHaveBeenLastCalledWith(["celeste", "apex", "doom"]);
    expect(screen.getByText("Apex Legends moved to 2 of 3")).toBeTruthy();

    fireEvent.keyDown(
      screen.getByRole("button", { name: /^Apex Legends.*Book 2 of 3/ }),
      { key: "End" },
    );
    expect(onReorder).toHaveBeenLastCalledWith(["celeste", "doom", "apex"]);

    fireEvent.click(screen.getByRole("button", { name: /^Doom/ }));
    expect(onSelect).not.toHaveBeenCalled();
  });

  it("takes an empty book off with its button or Delete, never a full one", () => {
    const { onRemoveBook } = renderShelf(true);

    fireEvent.click(screen.getByRole("button", { name: "Remove Celeste" }));
    expect(onRemoveBook).toHaveBeenCalledWith(shelf[1]);

    fireEvent.keyDown(screen.getByRole("button", { name: /^Doom/ }), {
      key: "Delete",
    });
    expect(onRemoveBook).toHaveBeenCalledTimes(1);
  });
});

/** A library around the shelf: somewhere else to put focus, and a banner whose button leaves with the book. */
function Library({ pulledOut = null }: { pulledOut?: string | null }) {
  const [selectedId, setSelectedId] = useState(pulledOut);
  return (
    <>
      <button type="button">Elsewhere</button>
      <Bookcase
        shelf={shelf}
        selectedId={selectedId}
        onSelect={(game) => setSelectedId(game.id)}
        onPutBack={() => setSelectedId(null)}
        onAddGame={() => {}}
      />
      {selectedId ? (
        <button type="button" onClick={() => setSelectedId(null)}>
          Put it back
        </button>
      ) : null}
    </>
  );
}

const spineOf = (name: string) =>
  document.querySelector<HTMLElement>(`.rs-book-spine[aria-label^="${name},"]`);
const faceOut = () => screen.getByRole("button", { pressed: true });

describe("Bookcase focus", () => {
  it("keeps focus on a book as it is pulled out and put back, without scrolling to it", () => {
    render(<Library />);
    const focus = vi.spyOn(HTMLElement.prototype, "focus");

    spineOf("Celeste")!.focus();
    focus.mockClear();
    fireEvent.click(spineOf("Celeste")!);
    expect(faceOut().textContent).toBe("CelesteNo clips yet");
    expect(document.activeElement).toBe(faceOut());
    expect(focus).toHaveBeenLastCalledWith({ preventScroll: true });

    fireEvent.click(faceOut());
    expect(document.activeElement).toBe(spineOf("Celeste"));
    expect(focus).toHaveBeenLastCalledWith({ preventScroll: true });
    focus.mockRestore();
  });

  it("puts focus on the spine when a control that leaves with the book put it back", () => {
    render(<Library pulledOut="doom" />);
    const putBack = screen.getByRole("button", { name: "Put it back" });

    putBack.focus();
    fireEvent.click(putBack);
    expect(putBack.isConnected).toBe(false);
    expect(document.activeElement).toBe(spineOf("Doom"));
  });

  it("never takes focus from elsewhere, or from nowhere, when the pulled-out book changes", () => {
    const props = { shelf, onSelect: () => {}, onPutBack: () => {} };
    const view = render(
      <>
        <button type="button">Elsewhere</button>
        <Bookcase {...props} selectedId="doom" />
      </>,
    );
    const pullOut = (selectedId: string | null) =>
      view.rerender(
        <>
          <button type="button">Elsewhere</button>
          <Bookcase {...props} selectedId={selectedId} />
        </>,
      );
    const elsewhere = screen.getByRole("button", { name: "Elsewhere" });

    elsewhere.focus();
    pullOut("apex");
    pullOut(null);
    expect(document.activeElement).toBe(elsewhere);

    elsewhere.blur();
    pullOut("celeste");
    pullOut(null);
    expect(document.activeElement).toBe(document.body);

    // Focus on a book that isn't the one changing stays where it is.
    spineOf("Celeste")!.focus();
    pullOut("doom");
    expect(document.activeElement).toBe(spineOf("Celeste"));

    // And on one the page turns round without being asked, as the landing page's shelf does, it stays on
    // that book.
    pullOut("celeste");
    expect(document.activeElement).toBe(faceOut());
    pullOut("apex");
    expect(document.activeElement).toBe(spineOf("Celeste"));
  });

  it("takes focus when the page asks it to, on the pulled-out book or else the first one, without scrolling to it", () => {
    const ref = createRef<BookcaseHandle>();
    const props = { ref, shelf, onSelect: () => {}, onPutBack: () => {} };
    const view = render(<Bookcase {...props} selectedId={null} />);
    const focus = vi.spyOn(HTMLElement.prototype, "focus");

    act(() => ref.current!.focus());
    expect(document.activeElement).toBe(spineOf("Apex Legends"));
    expect(focus).toHaveBeenLastCalledWith({ preventScroll: true });

    view.rerender(<Bookcase {...props} selectedId="doom" />);
    act(() => ref.current!.focus());
    expect(faceOut().textContent).toContain("Doom");
    expect(document.activeElement).toBe(faceOut());
    expect(focus).toHaveBeenLastCalledWith({ preventScroll: true });

    // Being arranged, every book is back on its spine and the first of them takes it.
    view.rerender(<Bookcase {...props} selectedId="doom" arranging />);
    act(() => ref.current!.focus());
    expect(document.activeElement).toBe(
      view.container.querySelector(".rs-bookcase-row button"),
    );
    expect(document.activeElement?.textContent).toContain("Apex Legends");
    focus.mockRestore();
  });
});

/**
 * jsdom lays nothing out, so the shelf is given its measurements: everything on the row 100px wide, end to end
 * after the row's 20px of padding, in a case `caseWidth` wide scrolled to `scrollLeft`.
 */
function layOut(
  container: HTMLElement,
  { caseWidth, scrollLeft }: { caseWidth: number; scrollLeft: number },
) {
  const back = container.querySelector<HTMLElement>(".rs-bookcase-back")!;
  const row = container.querySelector<HTMLElement>(".rs-bookcase-row")!;
  [...row.children].forEach((item, index) => {
    Object.defineProperty(item, "offsetLeft", {
      configurable: true,
      value: 20 + index * 100,
    });
    Object.defineProperty(item, "offsetWidth", {
      configurable: true,
      value: 100,
    });
  });
  Object.defineProperty(back, "clientWidth", {
    configurable: true,
    value: caseWidth,
  });
  Object.defineProperty(back, "scrollLeft", {
    configurable: true,
    writable: true,
    value: scrollLeft,
  });
  fireEvent.scroll(back);
}

const scrollButton = (end: "left" | "right") =>
  screen.queryByRole("button", { name: `Scroll the shelf ${end}` });

describe("Bookcase scroll buttons", () => {
  // Three books and Add a game: the last of them ends 420px along a row 440px long.
  it("shows one only where something on the shelf is cut off, not where the row's padding runs past the case", () => {
    const { container } = renderShelf(false);

    layOut(container, { caseWidth: 421, scrollLeft: 0 });
    expect(scrollButton("left")).toBeNull();
    expect(scrollButton("right")).toBeNull();

    // Scrolled as far as that shelf goes, the first book is still whole.
    layOut(container, { caseWidth: 421, scrollLeft: 19 });
    expect(scrollButton("left")).toBeNull();
    expect(scrollButton("right")).toBeNull();

    layOut(container, { caseWidth: 400, scrollLeft: 0 });
    expect(scrollButton("left")).toBeNull();
    expect(scrollButton("right")).not.toBeNull();

    layOut(container, { caseWidth: 400, scrollLeft: 40 });
    expect(scrollButton("left")).not.toBeNull();
    expect(scrollButton("right")).toBeNull();
  });

  it("hands focus to the button at the other end when the focused one reaches its end of the shelf", () => {
    const { container } = renderShelf(false);

    layOut(container, { caseWidth: 300, scrollLeft: 0 });
    scrollButton("right")!.focus();
    layOut(container, { caseWidth: 300, scrollLeft: 140 });
    expect(scrollButton("right")).toBeNull();
    expect(document.activeElement).toBe(scrollButton("left"));

    layOut(container, { caseWidth: 300, scrollLeft: 0 });
    expect(document.activeElement).toBe(scrollButton("right"));
  });

  it("hands focus over even when the other button appears a moment later, as on a shelf barely too long", () => {
    const { container } = renderShelf(false);

    // The last item is cut off by 10px: the right button goes at 9px, the left one comes at 22px.
    layOut(container, { caseWidth: 410, scrollLeft: 0 });
    scrollButton("right")!.focus();
    layOut(container, { caseWidth: 410, scrollLeft: 15 });
    expect(scrollButton("right")).toBeNull();
    expect(scrollButton("left")).toBeNull();
    expect(document.activeElement).toBe(document.body);

    layOut(container, { caseWidth: 410, scrollLeft: 30 });
    expect(document.activeElement).toBe(scrollButton("left"));
  });
});
