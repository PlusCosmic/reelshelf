import { describe, expect, it, vi } from "vitest";
import {
  reloadOnStaleChunk,
  staleChunkRetryWindowMs,
  type StaleChunkReloadTarget,
} from "./staleChunkReload";

function fakeTarget(storage: Map<string, string> | "broken" = new Map()) {
  const events = new EventTarget();
  const reload = vi.fn();
  const target: StaleChunkReloadTarget = {
    addEventListener: (type, listener) =>
      events.addEventListener(type, listener),
    location: { reload },
    sessionStorage: {
      getItem: (key) => {
        if (storage === "broken") throw new Error("blocked");
        return storage.get(key) ?? null;
      },
      setItem: (key, value) => {
        if (storage === "broken") throw new Error("blocked");
        storage.set(key, value);
      },
    },
  };
  const fail = () => {
    const event = new Event("vite:preloadError", { cancelable: true });
    events.dispatchEvent(event);
    return event.defaultPrevented;
  };
  return { target, reload, fail };
}

describe("reloadOnStaleChunk", () => {
  it("reloads once per retry window, lets an immediate repeat surface, and reloads again after the window", () => {
    const storage = new Map<string, string>();
    let now = 1_000_000;

    const first = fakeTarget(storage);
    reloadOnStaleChunk(first.target, () => now);
    expect(first.fail()).toBe(true);
    expect(first.reload).toHaveBeenCalledOnce();

    // Within the retry window on the reloaded page: do not loop.
    now += staleChunkRetryWindowMs - 1;
    const withinWindow = fakeTarget(storage);
    reloadOnStaleChunk(withinWindow.target, () => now);
    expect(withinWindow.fail()).toBe(false);
    expect(withinWindow.reload).not.toHaveBeenCalled();

    // Once the retry window has elapsed: reload again for a later deploy.
    now += 1;
    const afterWindow = fakeTarget(storage);
    reloadOnStaleChunk(afterWindow.target, () => now);
    expect(afterWindow.fail()).toBe(true);
    expect(afterWindow.reload).toHaveBeenCalledOnce();
  });

  it("doesn't reload without working session storage to guard against a loop", () => {
    const { target, reload, fail } = fakeTarget("broken");
    reloadOnStaleChunk(target, () => 1_000_000);

    expect(fail()).toBe(false);
    expect(reload).not.toHaveBeenCalled();
  });
});
