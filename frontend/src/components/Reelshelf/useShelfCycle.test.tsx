// @vitest-environment jsdom
import {
  act,
  cleanup,
  fireEvent,
  render,
  screen,
} from "@testing-library/react";
import {
  afterAll,
  afterEach,
  beforeAll,
  beforeEach,
  describe,
  expect,
  it,
  vi,
} from "vitest";
import { useShelfCycle } from "./useShelfCycle";

const DWELL = 1000;
const STEP = 50;
// Five books, so a rest of three turns can't pass for a lap of the shelf.
const ids = ["apex", "celeste", "doom", "hades", "rust"];

beforeAll(() => {
  // The shelf is on screen, and nobody has asked for less motion.
  vi.stubGlobal("matchMedia", (query: string) => ({
    matches: false,
    media: query,
    addEventListener: () => {},
    removeEventListener: () => {},
  }));
  vi.stubGlobal(
    "IntersectionObserver",
    class {
      constructor(private readonly seen: IntersectionObserverCallback) {}
      observe() {
        this.seen(
          [{ isIntersecting: true } as IntersectionObserverEntry],
          this as unknown as IntersectionObserver,
        );
      }
      disconnect() {}
    },
  );
});

afterAll(() => vi.unstubAllGlobals());

beforeEach(() => {
  vi.useFakeTimers();
  // jsdom can't tell a keyboard's focus from a click's. Here every focus is the keyboard's.
  const matches = Element.prototype.matches;
  vi.spyOn(Element.prototype, "matches").mockImplementation(function (
    this: Element,
    selector: string,
  ) {
    return selector === ":focus-visible"
      ? this === document.activeElement
      : matches.call(this, selector);
  });
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.useRealTimers();
});

/** A shelf that only says which book is out, with one book to put focus on. */
function Shelf({ withBook = true }: { withBook?: boolean }) {
  const cycle = useShelfCycle(ids, DWELL);
  return (
    <>
      <div data-testid="shelf" {...cycle.holdProps}>
        <output>{cycle.selectedId}</output>
        {withBook ? <button type="button">A book</button> : null}
      </div>
      <button type="button">Elsewhere</button>
    </>
  );
}

const out = () => screen.getByRole("status").textContent;
/** Lets time pass a step at a time, so each timer the shelf sets is set when the one before it went off. */
const wait = (ms: number) => {
  for (let passed = 0; passed < ms; passed += STEP)
    act(() => vi.advanceTimersByTime(STEP));
};

describe("useShelfCycle", () => {
  it("pulls the next book out every dwell, round and round", () => {
    render(<Shelf />);
    expect(out()).toBe("apex");
    wait(DWELL);
    expect(out()).toBe("celeste");
    wait(DWELL * 3);
    expect(out()).toBe("rust");
    wait(DWELL);
    expect(out()).toBe("apex");
  });

  it("holds while keyboard focus is on the shelf, and goes on a dwell after it leaves", () => {
    render(<Shelf />);
    act(() => screen.getByRole("button", { name: "A book" }).focus());
    wait(DWELL * 5);
    expect(out()).toBe("apex");

    act(() => screen.getByRole("button", { name: "Elsewhere" }).focus());
    wait(DWELL - STEP);
    expect(out()).toBe("apex");
    wait(STEP);
    expect(out()).toBe("celeste");
  });

  it("lets go when the focused element is taken off the page, which raises no blur", () => {
    const view = render(<Shelf />);
    act(() => screen.getByRole("button", { name: "A book" }).focus());
    wait(DWELL * 5);
    expect(out()).toBe("apex");

    view.rerender(<Shelf withBook={false} />);
    expect(document.activeElement).toBe(document.body);
    // Within a second it notices focus has gone, and a dwell later it moves on.
    wait(1000 + DWELL);
    expect(out()).toBe("celeste");
    wait(DWELL);
    expect(out()).toBe("doom");
  });

  it("keeps a pointer's hold when focus leaves, and focus's hold when the pointer leaves", () => {
    render(<Shelf />);
    const shelf = screen.getByTestId("shelf");
    const book = screen.getByRole("button", { name: "A book" });

    fireEvent.pointerEnter(shelf);
    act(() => book.focus());
    act(() => book.blur());
    wait(DWELL * 3);
    expect(out()).toBe("apex");

    act(() => book.focus());
    fireEvent.pointerLeave(shelf);
    wait(DWELL * 3);
    expect(out()).toBe("apex");

    act(() => book.blur());
    wait(DWELL);
    expect(out()).toBe("celeste");
  });

  it("rests three turns after a touch on the shelf, counted from the last one", () => {
    render(<Shelf />);
    const shelf = screen.getByTestId("shelf");

    fireEvent.touchStart(shelf);
    wait(DWELL * 2);
    expect(out()).toBe("apex");
    // Still handling it: the rest starts again.
    fireEvent.touchMove(shelf);
    wait(DWELL * 3 + DWELL - STEP);
    expect(out()).toBe("apex");
    wait(STEP);
    expect(out()).toBe("celeste");
  });

  it("rests when the shelf is scrolled sideways, not when the page scrolls by under the pointer", () => {
    render(<Shelf />);
    const shelf = screen.getByTestId("shelf");

    fireEvent.wheel(shelf, { deltaX: 2, deltaY: 120 });
    wait(DWELL);
    expect(out()).toBe("celeste");

    fireEvent.wheel(shelf, { deltaX: 80, deltaY: 3 });
    wait(DWELL * 3 + DWELL - STEP);
    expect(out()).toBe("celeste");
    wait(STEP);
    expect(out()).toBe("doom");

    fireEvent.wheel(shelf, { deltaY: 120, shiftKey: true });
    wait(DWELL * 3);
    expect(out()).toBe("doom");
  });
});
