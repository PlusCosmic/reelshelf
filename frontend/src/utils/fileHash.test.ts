import { afterEach, describe, expect, it, vi } from "vitest";
import { calculateFileMD5, hashFileMd5 } from "./fileHash";

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("fileHash", () => {
  it("calculates MD5 for empty files and matches across chunk boundaries", async () => {
    expect(await calculateFileMD5(new Blob([]))).toBe(
      "d41d8cd98f00b204e9800998ecf8427e",
    );
    const blob = new Blob(["The quick brown fox jumps over the lazy dog"]);
    expect(await calculateFileMD5(blob, 5)).toBe(
      "9e107d9d372bb6826bd81d3542a419d6",
    );
  });

  it("falls back to main thread when Worker is missing, throws on construction, or errors at runtime", async () => {
    const file = new File(["The quick brown fox jumps over the lazy dog"], "a");
    const expected = "9e107d9d372bb6826bd81d3542a419d6";

    // Worker undefined
    vi.stubGlobal("Worker", undefined);
    expect(await hashFileMd5(file)).toBe(expected);

    // Worker constructor throws
    vi.stubGlobal(
      "Worker",
      class {
        constructor() {
          throw new Error("Worker blocked");
        }
      },
    );
    expect(await hashFileMd5(file)).toBe(expected);

    // Worker fires onerror after postMessage
    const terminate = vi.fn();
    const preventDefault = vi.fn();
    vi.stubGlobal(
      "Worker",
      class {
        onmessage: ((event: MessageEvent) => void) | null = null;
        onerror: ((event: { preventDefault: () => void }) => void) | null =
          null;
        terminate = terminate;
        postMessage() {
          queueMicrotask(() => {
            this.onerror?.({ preventDefault });
          });
        }
      },
    );
    expect(await hashFileMd5(file)).toBe(expected);
    expect(preventDefault).toHaveBeenCalledTimes(1);
    expect(terminate).toHaveBeenCalledTimes(1);
  });
});
