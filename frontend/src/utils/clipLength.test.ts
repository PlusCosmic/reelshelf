// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from "vitest";
import { clipLengthProblem, readVideoDuration } from "./clipLength";

afterEach(() => {
  vi.restoreAllMocks();
  vi.useRealTimers();
});

describe("clipLength", () => {
  it("reports clip length problems according to plan cap, tolerance, and upgrade eligibility", () => {
    expect(clipLengthProblem(60, 60, true)).toBeNull();
    expect(clipLengthProblem(60.9, 60, true)).toBeNull();
    expect(clipLengthProblem(61, 60, true)).toBeNull();
    expect(clipLengthProblem(null, 60, true)).toBeNull();
    expect(clipLengthProblem(3600, null, true)).toBeNull();

    expect(clipLengthProblem(95.4, 60, true)).toBe(
      "This clip is 95 s. Your plan keeps clips up to 1 min, so trim it or upgrade for clips up to 2 min.",
    );
    expect(clipLengthProblem(150, 120, true)).toBe(
      "This clip is 150 s, and clips can be up to 2 min. Trim it, then add it again.",
    );
    expect(clipLengthProblem(95.4, 60, false)).toBe(
      "This clip is 95 s, and clips can be up to 1 min. Trim it, then add it again.",
    );
  });

  it("reads finite video duration, returns null on Infinity/error/timeout, and revokes object URLs", async () => {
    vi.useFakeTimers();
    let seq = 0;
    const createObjectURL = vi.fn(() => `blob:video-${++seq}`);
    const revokeObjectURL = vi.fn();
    vi.stubGlobal("URL", { ...URL, createObjectURL, revokeObjectURL });

    const created: HTMLVideoElement[] = [];
    const origCreate = document.createElement.bind(document);
    vi.spyOn(document, "createElement").mockImplementation(((tag: string) => {
      const el = origCreate(tag);
      if (tag === "video") {
        (el as HTMLVideoElement).load = vi.fn();
        created.push(el as HTMLVideoElement);
      }
      return el;
    }) as typeof document.createElement);

    const file = new File(["bytes"], "clip.mp4", { type: "video/mp4" });

    // Finite duration
    const p1 = readVideoDuration(file);
    Object.defineProperty(created[0], "duration", { value: 42.5 });
    created[0].onloadedmetadata?.(new Event("loadedmetadata"));
    await expect(p1).resolves.toBe(42.5);
    expect(revokeObjectURL).toHaveBeenLastCalledWith("blob:video-1");

    // Non-finite (Infinity) duration -> null
    const p2 = readVideoDuration(file);
    Object.defineProperty(created[1], "duration", {
      value: Number.POSITIVE_INFINITY,
    });
    created[1].onloadedmetadata?.(new Event("loadedmetadata"));
    await expect(p2).resolves.toBeNull();
    expect(revokeObjectURL).toHaveBeenLastCalledWith("blob:video-2");

    // Media error -> null
    const p3 = readVideoDuration(file);
    created[2].onerror?.(new Event("error"));
    await expect(p3).resolves.toBeNull();
    expect(revokeObjectURL).toHaveBeenLastCalledWith("blob:video-3");

    // Timeout -> null
    const p4 = readVideoDuration(file, 500);
    vi.advanceTimersByTime(500);
    await expect(p4).resolves.toBeNull();
    expect(revokeObjectURL).toHaveBeenLastCalledWith("blob:video-4");
  });
});
