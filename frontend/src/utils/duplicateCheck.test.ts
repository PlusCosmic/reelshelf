import { afterEach, describe, expect, it, vi } from "vitest";
import { createDuplicateChecker } from "./duplicateCheck";

afterEach(() => {
  vi.useRealTimers();
});

describe("createDuplicateChecker", () => {
  it("coalesces and deduplicates hashes per book after delayMs and flushes immediately on maxBatch", async () => {
    vi.useFakeTimers();
    const find = vi.fn(async (_categoryId: string, hashes: string[]) =>
      hashes.filter((hash) => hash === "b"),
    );
    const check = createDuplicateChecker(find, { delayMs: 50, maxBatch: 3 });

    const coalesced = Promise.all([
      check("book", "a"),
      check("book", "b"),
      check("book", "b"),
      check("other", "b"),
    ]);
    expect(find).not.toHaveBeenCalled();

    await vi.advanceTimersByTimeAsync(50);
    expect(await coalesced).toEqual([false, true, true, true]);
    expect(find).toHaveBeenCalledTimes(2);
    expect(find).toHaveBeenCalledWith("book", ["a", "b"]);
    expect(find).toHaveBeenCalledWith("other", ["b"]);

    // Reaching maxBatch flushes immediately without waiting for delayMs.
    find.mockClear();
    const immediate = Promise.all([
      check("book", "x"),
      check("book", "y"),
      check("book", "z"),
    ]);
    expect(find).toHaveBeenCalledTimes(1);
    expect(find).toHaveBeenCalledWith("book", ["x", "y", "z"]);
    expect(await immediate).toEqual([false, false, false]);
  });

  it("answers false when the check fails and still flushes a subsequent batch cleanly", async () => {
    vi.useFakeTimers();
    const find = vi
      .fn<(categoryId: string, hashes: string[]) => Promise<string[]>>()
      .mockRejectedValueOnce(new Error("offline"))
      .mockResolvedValueOnce(["b"]);
    const check = createDuplicateChecker(find, { delayMs: 20 });

    const first = check("book", "a");
    await vi.advanceTimersByTimeAsync(20);
    expect(await first).toBe(false);

    const second = check("book", "b");
    await vi.advanceTimersByTimeAsync(20);
    expect(await second).toBe(true);
    expect(find).toHaveBeenCalledTimes(2);
  });
});
