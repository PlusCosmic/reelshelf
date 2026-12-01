// @vitest-environment jsdom
import { act, renderHook } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  useInfiniteScroll,
  type InfiniteScrollTarget,
} from "./useInfiniteScroll";

type ObserverEntry = { target: Element; isIntersecting: boolean };

class FakeIntersectionObserver {
  static live: FakeIntersectionObserver[] = [];
  private elements = new Set<Element>();

  constructor(private callback: (entries: ObserverEntry[]) => void) {
    FakeIntersectionObserver.live.push(this);
  }

  observe(element: Element) {
    this.elements.add(element);
  }

  unobserve(element: Element) {
    this.elements.delete(element);
  }

  disconnect() {
    this.elements.clear();
    FakeIntersectionObserver.live = FakeIntersectionObserver.live.filter(
      (observer) => observer !== this,
    );
  }

  static emit(isIntersecting: boolean) {
    for (const observer of [...FakeIntersectionObserver.live]) {
      observer.callback(
        [...observer.elements].map((target) => ({
          target,
          isIntersecting,
        })),
      );
    }
  }
}

function target(overrides: Partial<InfiniteScrollTarget> = {}) {
  return {
    hasNextPage: true,
    isFetchingNextPage: false,
    isFetchNextPageError: false,
    fetchNextPage: vi.fn(),
    ...overrides,
  };
}

function mountSentinel(props: InfiniteScrollTarget) {
  vi.stubGlobal("IntersectionObserver", FakeIntersectionObserver);
  const view = renderHook(
    (next: InfiniteScrollTarget) => useInfiniteScroll(next),
    {
      initialProps: props,
    },
  );
  act(() => view.result.current.sentinelRef(document.createElement("div")));
  return view;
}

afterEach(() => {
  FakeIntersectionObserver.live = [];
  vi.unstubAllGlobals();
});

describe("useInfiniteScroll", () => {
  it("fetches when the sentinel enters view and keeps loading across short pages", () => {
    const props = target();
    const view = mountSentinel(props);

    act(() => FakeIntersectionObserver.emit(true));
    expect(props.fetchNextPage).toHaveBeenCalledTimes(1);

    // Short page arrives without pushing the sentinel off screen: observer rebuilds and loads again.
    view.rerender({ ...props, isFetchingNextPage: true });
    view.rerender({ ...props, isFetchingNextPage: false });
    act(() => FakeIntersectionObserver.emit(true));

    expect(props.fetchNextPage).toHaveBeenCalledTimes(2);
  });

  it("stops observing while fetching, after a page error, or once no more pages remain", () => {
    for (const overrides of [
      { isFetchingNextPage: true },
      { isFetchNextPageError: true },
      { hasNextPage: false },
    ]) {
      const props = target(overrides);
      const view = mountSentinel(props);
      act(() => FakeIntersectionObserver.emit(true));
      expect(props.fetchNextPage).not.toHaveBeenCalled();
      view.unmount();
    }
  });

  it("ignores non-intersecting entries and disconnects the observer on unmount", () => {
    const props = target();
    const view = mountSentinel(props);
    expect(FakeIntersectionObserver.live).toHaveLength(1);

    act(() => FakeIntersectionObserver.emit(false));
    expect(props.fetchNextPage).not.toHaveBeenCalled();

    view.unmount();
    expect(FakeIntersectionObserver.live).toHaveLength(0);
  });

  it("reports no auto-loading without IntersectionObserver", () => {
    vi.stubGlobal("IntersectionObserver", undefined);
    const { result } = renderHook(() => useInfiniteScroll(target()));

    expect(result.current.autoLoads).toBe(false);
  });
});
