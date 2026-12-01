import { describe, expect, it, vi } from "vitest";
import type { UploadedPart } from "@/api-client";
import { uploadCopy } from "@/copy/upload";
import { ApiError } from "@/shared/services/api-error";
import {
  findStreamingPriorityParts,
  localResumeStore,
  MIN_STREAMING_PARTS,
  multipartResumeKey,
  resumeSavedMultipartUpload,
  S3MultipartUpload,
  type MultipartUploadApi,
  type ResumeStore,
  type SavedMultipartUpload,
} from "./s3MultipartUpload";

// 20 bytes in parts of 8: 8, 8 and 4.
const FILE_SIZE = 20;
const multipart = { uploadId: "upload-1", partSize: 8, partCount: 3 };
const resumeKey = multipartResumeKey("apex", "md5", FILE_SIZE);
const NOW = Date.parse("2026-10-18T12:00:00Z");

function memoryStore(initial?: SavedMultipartUpload): ResumeStore & {
  entries: Map<string, SavedMultipartUpload>;
} {
  const entries = new Map<string, SavedMultipartUpload>();
  if (initial) entries.set(resumeKey, initial);
  return {
    entries,
    load: (key) => entries.get(key) ?? null,
    save: (key, upload) => entries.set(key, structuredClone(upload)),
    remove: (key) => entries.delete(key),
  };
}

function fakeApi(listed: UploadedPart[] = []) {
  return {
    presignParts: vi.fn(
      async (_clipId: string, _uploadId: string, partNumbers: number[]) => ({
        parts: partNumbers.map((partNumber) => ({
          partNumber,
          url: `https://r2.example/uploads/clip-1?partNumber=${partNumber}`,
        })),
        expiresAt: new Date(NOW + 60 * 60 * 1000),
      }),
    ),
    listParts: vi.fn(async () => listed),
    complete: vi.fn(async () => undefined),
  } satisfies MultipartUploadApi;
}

/** Storage that answers each part's PUT with an ETag, a little later, counting how many are open at once. */
function fakeStorage(failures: Record<number, number> = {}) {
  const state = { open: 0, maxOpen: 0, sizes: new Map<number, number>() };
  const fetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const partNumber = Number(
      new URL(String(input)).searchParams.get("partNumber"),
    );
    state.open++;
    state.maxOpen = Math.max(state.maxOpen, state.open);
    await new Promise((resolve) => setTimeout(resolve, 1));
    state.open--;
    if (init?.signal?.aborted) throw new DOMException("Aborted", "AbortError");
    if ((failures[partNumber] ?? 0) > 0) {
      failures[partNumber]--;
      return new Response(null, { status: 500 });
    }
    state.sizes.set(partNumber, (init?.body as Blob).size);
    return new Response(null, {
      status: 200,
      headers: { ETag: `"etag-${partNumber}"` },
    });
  });
  return { fetch, state };
}

function run(options: {
  api: MultipartUploadApi;
  store: ResumeStore;
  fetch: typeof fetch;
  file?: File;
  multipart?: { uploadId: string; partSize: number; partCount: number };
  now?: () => number;
  sleep?: (ms: number) => Promise<void>;
  concurrency?: number;
  retryDelays?: number[];
  streaming?: boolean;
}) {
  const progress: [number, number][] = [];
  let upload!: S3MultipartUpload;
  const finished = new Promise<Error | null>((resolve) => {
    upload = new S3MultipartUpload({
      file: options.file ?? new File([new Uint8Array(FILE_SIZE)], "clip.mp4"),
      clipId: "clip-1",
      multipart: options.multipart ?? multipart,
      resumeKey,
      now: options.now ?? (() => NOW),
      sleep: options.sleep ?? (async () => undefined),
      retryDelays: options.retryDelays ?? [100, 200, 400],
      onProgress: (uploaded, total) => progress.push([uploaded, total]),
      onSuccess: () => resolve(null),
      onError: (error) => resolve(error),
      ...options,
    });
  });
  return { upload, finished, progress };
}

const allParts = [
  { partNumber: 1, etag: '"etag-1"' },
  { partNumber: 2, etag: '"etag-2"' },
  { partNumber: 3, etag: '"etag-3"' },
];

describe("S3MultipartUpload", () => {
  it("sends parts in parallel, saves progress for reload, completes with ETags, and clears state", async () => {
    const api = fakeApi();
    const store = memoryStore();
    const saves: SavedMultipartUpload[] = [];
    const save = store.save;
    store.save = (key, value) => {
      saves.push(structuredClone(value));
      save(key, value);
    };
    const storage = fakeStorage();
    const { upload, finished, progress } = run({
      api,
      store,
      fetch: storage.fetch,
      concurrency: 2,
    });

    upload.start();

    expect(await finished).toBeNull();
    expect([...storage.state.sizes.entries()].sort()).toEqual([
      [1, 8],
      [2, 8],
      [3, 4],
    ]);
    expect(storage.state.maxOpen).toBe(2);
    expect(api.presignParts).toHaveBeenCalledTimes(1);
    expect(api.presignParts).toHaveBeenCalledWith(
      "clip-1",
      "upload-1",
      [1, 2, 3],
    );
    expect(api.listParts).not.toHaveBeenCalled();
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);
    expect(progress[0]).toEqual([0, FILE_SIZE]);
    expect(progress.at(-1)).toEqual([FILE_SIZE, FILE_SIZE]);
    expect(saves[0]).toEqual({
      clipId: "clip-1",
      uploadId: "upload-1",
      partSize: 8,
      partCount: 3,
      parts: {},
      savedAt: NOW,
    });
    expect(saves.at(-1)?.parts).toEqual({
      1: '"etag-1"',
      2: '"etag-2"',
      3: '"etag-3"',
    });
    expect(store.entries.size).toBe(0);
  });

  it("retries a failing part with backoff and gives up without completing when retries are exhausted", async () => {
    const sleep = vi.fn(async () => undefined);
    const api = fakeApi();
    const recoverable = run({
      api,
      store: memoryStore(),
      fetch: fakeStorage({ 2: 2 }).fetch,
      sleep,
    });
    recoverable.upload.start();

    expect(await recoverable.finished).toBeNull();
    expect(sleep.mock.calls).toEqual([[100], [200]]);
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);

    const failingApi = fakeApi();
    const exhausted = run({
      api: failingApi,
      store: memoryStore(),
      fetch: fakeStorage({ 3: 99 }).fetch,
    });
    exhausted.upload.start();

    expect((await exhausted.finished)?.message).toBe(
      uploadCopy.errors.partFailed,
    );
    expect(failingApi.complete).not.toHaveBeenCalled();
  });

  it("fails immediately on non-retryable 400/404 PUT and fails when storage omits ETag", async () => {
    for (const status of [400, 404]) {
      const api = fakeApi();
      const sleep = vi.fn(async () => undefined);
      const fetchMock = vi.fn(async () => new Response(null, { status }));
      const { upload, finished } = run({
        api,
        store: memoryStore(),
        fetch: fetchMock,
        sleep,
        concurrency: 1,
      });

      upload.start();
      expect((await finished)?.message).toBe(uploadCopy.errors.partFailed);
      expect(fetchMock).toHaveBeenCalledTimes(1);
      expect(sleep).not.toHaveBeenCalled();
      expect(api.complete).not.toHaveBeenCalled();
    }

    const corsApi = fakeApi();
    const corsSleep = vi.fn(async () => undefined);
    const corsFetch = vi.fn(async () => new Response(null, { status: 200 }));
    const { upload, finished } = run({
      api: corsApi,
      store: memoryStore(),
      fetch: corsFetch,
      sleep: corsSleep,
      concurrency: 1,
      retryDelays: [10],
    });

    upload.start();
    expect((await finished)?.message).toBe(uploadCopy.errors.partFailed);
    expect(corsFetch).toHaveBeenCalledTimes(2);
    expect(corsSleep).toHaveBeenCalledTimes(1);
    expect(corsApi.complete).not.toHaveBeenCalled();
  });

  it("batches part URL presigning to at most 10 parts per request", async () => {
    const api = fakeApi();
    const storage = fakeStorage();
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: storage.fetch,
      file: new File([new Uint8Array(24)], "clip.mp4"),
      multipart: { uploadId: "upload-12", partSize: 2, partCount: 12 },
      concurrency: 1,
    });

    upload.start();
    expect(await finished).toBeNull();
    expect(api.presignParts).toHaveBeenCalledTimes(2);
    expect(api.presignParts).toHaveBeenNthCalledWith(
      1,
      "clip-1",
      "upload-12",
      [1, 2, 3, 4, 5, 6, 7, 8, 9, 10],
    );
    expect(api.presignParts).toHaveBeenNthCalledWith(
      2,
      "clip-1",
      "upload-12",
      [11, 12],
    );
  });

  it("re-presigns a part URL on 403 refusal and when a cached URL is within the expiry margin", async () => {
    let clock = NOW;
    const api = fakeApi();
    api.presignParts.mockImplementation(
      async (_clipId: string, _uploadId: string, partNumbers: number[]) => ({
        parts: partNumbers.map((partNumber) => ({
          partNumber,
          url: `https://r2.example/uploads/clip-1?partNumber=${partNumber}`,
        })),
        expiresAt: new Date(clock + 10 * 60 * 1000),
      }),
    );
    let refused = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const partNumber = new URL(String(input)).searchParams.get("partNumber");
      if (partNumber === "1" && !refused) {
        refused = true;
        return new Response(null, { status: 403 });
      }
      // After part 2 succeeds, advance clock so part 3's cached URL is within PART_URL_MARGIN_MS (5 min).
      if (partNumber === "2") clock += 6 * 60 * 1000;
      return new Response(null, {
        status: 200,
        headers: { ETag: `"etag-${partNumber}"` },
      });
    });

    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: fetchMock,
      now: () => clock,
      concurrency: 1,
    });

    upload.start();
    expect(await finished).toBeNull();
    expect(api.presignParts).toHaveBeenNthCalledWith(
      1,
      "clip-1",
      "upload-1",
      [1, 2, 3],
    );
    expect(api.presignParts).toHaveBeenNthCalledWith(
      2,
      "clip-1",
      "upload-1",
      [1],
    );
    expect(api.presignParts).toHaveBeenNthCalledWith(
      3,
      "clip-1",
      "upload-1",
      [3],
    );
  });

  it("resumes after a reload, sending only parts storage doesn't have", async () => {
    // The browser saved part 1 only; storage also has part 2, and a part 3 cut short.
    const store = memoryStore({
      clipId: "clip-1",
      ...multipart,
      parts: { 1: '"etag-1"' },
      savedAt: NOW - 1000,
    });
    const api = fakeApi([
      { partNumber: 1, etag: '"etag-1"', size: 8 },
      { partNumber: 2, etag: '"etag-2"', size: 8 },
      { partNumber: 3, etag: '"etag-short"', size: 2 },
    ]);
    const storage = fakeStorage();
    const { upload, finished, progress } = run({
      api,
      store,
      fetch: storage.fetch,
    });

    upload.start();

    expect(await finished).toBeNull();
    expect(api.listParts).toHaveBeenCalledWith("clip-1", "upload-1");
    expect([...storage.state.sizes.keys()]).toEqual([3]);
    expect(api.presignParts).toHaveBeenCalledWith("clip-1", "upload-1", [3]);
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);
    expect(progress[0]).toEqual([16, FILE_SIZE]);
  });

  it("stops quietly on abort, resumes on start, and starts nothing more on abort-start-abort", async () => {
    const api = fakeApi();
    const storage = fakeStorage();
    const onError = vi.fn();
    let resolveDone!: () => void;
    const done = new Promise<void>((resolve) => (resolveDone = resolve));
    const upload = new S3MultipartUpload({
      file: new File([new Uint8Array(FILE_SIZE)], "clip.mp4"),
      clipId: "clip-1",
      multipart,
      resumeKey,
      api,
      store: memoryStore(),
      fetch: storage.fetch,
      now: () => NOW,
      sleep: async () => undefined,
      onProgress: () => undefined,
      onSuccess: resolveDone,
      onError,
    });

    upload.start();
    upload.abort();
    await new Promise((resolve) => setTimeout(resolve, 10));
    expect(api.complete).not.toHaveBeenCalled();

    upload.start();
    await done;
    expect(onError).not.toHaveBeenCalled();
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);

    // Aborted again before an unwinding run finishes: no extra PUTs or callbacks.
    const api2 = fakeApi();
    const held: (() => void)[] = [];
    const heldFetch = vi.fn(
      async (_input: RequestInfo | URL, init?: RequestInit) => {
        await new Promise<void>((resolve) => held.push(resolve));
        if (init?.signal?.aborted)
          throw new DOMException("Aborted", "AbortError");
        return new Response(null, { status: 200, headers: { ETag: '"e"' } });
      },
    ) as unknown as typeof globalThis.fetch;
    const onSuccess2 = vi.fn();
    const onError2 = vi.fn();
    const upload2 = new S3MultipartUpload({
      file: new File([new Uint8Array(FILE_SIZE)], "clip.mp4"),
      clipId: "clip-1",
      multipart,
      resumeKey,
      api: api2,
      store: memoryStore(),
      fetch: heldFetch,
      now: () => NOW,
      sleep: async () => undefined,
      onProgress: () => undefined,
      onSuccess: onSuccess2,
      onError: onError2,
    });

    upload2.start();
    await new Promise((resolve) => setTimeout(resolve, 0));
    upload2.abort();
    upload2.start();
    upload2.abort();
    held.splice(0).forEach((resolve) => resolve());
    await new Promise((resolve) => setTimeout(resolve, 10));

    expect(heldFetch).toHaveBeenCalledTimes(3);
    expect(api2.complete).not.toHaveBeenCalled();
    expect(onSuccess2).not.toHaveBeenCalled();
    expect(onError2).not.toHaveBeenCalled();
  });

  it("carries on when started again before an aborted run has unwound", async () => {
    const api = fakeApi();
    const store = memoryStore();
    const held: (() => void)[] = [];
    let open = 0;
    let maxOpen = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      open++;
      maxOpen = Math.max(maxOpen, open);
      await new Promise<void>((resolve) => held.push(resolve));
      open--;
      const partNumber = new URL(String(input)).searchParams.get("partNumber");
      return new Response(null, {
        status: 200,
        headers: { ETag: `"etag-${partNumber}"` },
      });
    }) as unknown as typeof globalThis.fetch;
    const { upload, finished } = run({ api, store, fetch: fetchMock });
    const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

    upload.start();
    await settle();
    expect(held).toHaveLength(3);

    upload.abort();
    upload.start();
    await settle();
    expect(held).toHaveLength(3);

    held.splice(0).forEach((resolve) => resolve());
    expect(await finished).toBeNull();
    expect(maxOpen).toBe(3);
    expect(api.complete).toHaveBeenCalledTimes(1);
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);
    expect(store.entries.has(resumeKey)).toBe(false);
  });

  it("cuts retry wait short on abort, and leaves resume state without onSuccess if aborted during complete()", async () => {
    const api = fakeApi();
    const sleep = vi.fn(() => new Promise<void>(() => undefined));
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: fakeStorage({ 1: 1 }).fetch,
      sleep,
    });

    upload.start();
    await vi.waitFor(() => expect(sleep).toHaveBeenCalled());
    upload.abort();
    sleep.mockImplementation(async () => undefined);
    upload.start();

    expect(await finished).toBeNull();
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);

    // Abort while complete() is in flight: resume key stays and onSuccess is suppressed.
    let resolveComplete!: () => void;
    const completeApi = fakeApi();
    completeApi.complete.mockImplementation(
      () =>
        new Promise<undefined>((resolve) => {
          resolveComplete = () => resolve(undefined);
        }),
    );
    const store = memoryStore();
    const onSuccess = vi.fn();
    const onError = vi.fn();
    const upload2 = new S3MultipartUpload({
      file: new File([new Uint8Array(FILE_SIZE)], "clip.mp4"),
      clipId: "clip-1",
      multipart,
      resumeKey,
      api: completeApi,
      store,
      fetch: fakeStorage().fetch,
      now: () => NOW,
      sleep: async () => undefined,
      onProgress: () => undefined,
      onSuccess,
      onError,
    });

    upload2.start();
    await vi.waitFor(() =>
      expect(completeApi.complete).toHaveBeenCalledTimes(1),
    );
    upload2.abort();
    resolveComplete();
    await new Promise((resolve) => setTimeout(resolve, 10));

    expect(onSuccess).not.toHaveBeenCalled();
    expect(onError).not.toHaveBeenCalled();
    expect(store.entries.has(resumeKey)).toBe(true);
  });

  it("retries transient complete() failures (503) and surfaces non-retryable ones (422) immediately", async () => {
    const retryApi = fakeApi();
    retryApi.complete
      .mockRejectedValueOnce(new ApiError("Try again", 503, "unexpected"))
      .mockResolvedValueOnce(undefined);
    const retried = run({
      api: retryApi,
      store: memoryStore(),
      fetch: fakeStorage().fetch,
    });
    retried.upload.start();
    expect(await retried.finished).toBeNull();
    expect(retryApi.complete).toHaveBeenCalledTimes(2);

    const validationApi = fakeApi();
    validationApi.complete.mockRejectedValue(
      new ApiError("The file has no video in it.", 422, "validation"),
    );
    const failed = run({
      api: validationApi,
      store: memoryStore(),
      fetch: fakeStorage().fetch,
    });
    failed.upload.start();
    expect((await failed.finished)?.message).toBe(
      "The file has no video in it.",
    );
    expect(validationApi.complete).toHaveBeenCalledTimes(1);
  });
});

describe("resumeSavedMultipartUpload", () => {
  const saved: SavedMultipartUpload = {
    clipId: "clip-1",
    ...multipart,
    parts: { 1: '"etag-1"' },
    savedAt: NOW - 60_000,
  };

  it("resumes an open upload, and forgets expired, moved-on (409), or gone (404, deleting clip) ones", async () => {
    const deleteClip = vi.fn(async () => undefined);
    const open = await resumeSavedMultipartUpload({
      resumeKey,
      api: fakeApi(),
      store: memoryStore(saved),
      now: () => NOW,
      deleteClip,
    });
    expect(open?.clipId).toBe("clip-1");
    expect(open?.upload.protocol).toBe("s3-multipart");
    expect(open?.upload.multipart).toEqual(multipart);
    expect(deleteClip).not.toHaveBeenCalled();

    const api404 = fakeApi();
    api404.listParts.mockRejectedValue(new ApiError("Gone", 404, "not-found"));
    const store404 = memoryStore(saved);
    expect(
      await resumeSavedMultipartUpload({
        resumeKey,
        api: api404,
        store: store404,
        now: () => NOW,
        deleteClip,
      }),
    ).toBeNull();
    expect(deleteClip).toHaveBeenCalledWith("clip-1");
    expect(store404.entries.size).toBe(0);

    deleteClip.mockClear();
    const api409 = fakeApi();
    api409.listParts.mockRejectedValue(new ApiError("Done", 409, "conflict"));
    const store409 = memoryStore(saved);
    expect(
      await resumeSavedMultipartUpload({
        resumeKey,
        api: api409,
        store: store409,
        now: () => NOW,
        deleteClip,
      }),
    ).toBeNull();
    expect(deleteClip).not.toHaveBeenCalled();
    expect(store409.entries.size).toBe(0);

    const apiOld = fakeApi();
    const storeOld = memoryStore({
      ...saved,
      savedAt: NOW - 24 * 60 * 60 * 1000,
    });
    expect(
      await resumeSavedMultipartUpload({
        resumeKey,
        api: apiOld,
        store: storeOld,
        now: () => NOW,
        deleteClip,
      }),
    ).toBeNull();
    expect(storeOld.entries.size).toBe(0);
    expect(apiOld.listParts).not.toHaveBeenCalled();
  });

  it("preserves saved state and does not delete the clip on 5xx or network errors", async () => {
    for (const error of [
      new ApiError("Server error", 502, "unexpected"),
      new TypeError("Failed to fetch"),
    ]) {
      const api = fakeApi();
      api.listParts.mockRejectedValue(error);
      const store = memoryStore(saved);
      const deleteClip = vi.fn(async () => undefined);

      await expect(
        resumeSavedMultipartUpload({
          resumeKey,
          api,
          store,
          now: () => NOW,
          deleteClip,
        }),
      ).rejects.toBe(error);
      expect(store.entries.has(resumeKey)).toBe(true);
      expect(deleteClip).not.toHaveBeenCalled();
    }
  });
});

describe("localResumeStore", () => {
  it("does without storage it can't reach", () => {
    expect(() =>
      localResumeStore.save(resumeKey, {
        clipId: "clip-1",
        ...multipart,
        parts: {},
        savedAt: NOW,
      }),
    ).not.toThrow();
    expect(localResumeStore.load(resumeKey)).toBeNull();
    expect(() => localResumeStore.remove(resumeKey)).not.toThrow();
  });
});

function mp4Box(type: string, payloadBytes: number): Uint8Array<ArrayBuffer> {
  const size = 8 + payloadBytes;
  const buf = new Uint8Array(new ArrayBuffer(size));
  const view = new DataView(buf.buffer);
  view.setUint32(0, size);
  for (let i = 0; i < 4; i++) buf[4 + i] = type.charCodeAt(i);
  return buf;
}

function mp4Box64(type: string, payloadBytes: number): Uint8Array<ArrayBuffer> {
  const size = 16 + payloadBytes;
  const buf = new Uint8Array(new ArrayBuffer(size));
  const view = new DataView(buf.buffer);
  view.setUint32(0, 1);
  for (let i = 0; i < 4; i++) buf[4 + i] = type.charCodeAt(i);
  view.setUint32(8, Math.floor(size / 0x1_0000_0000));
  view.setUint32(12, size >>> 0);
  return buf;
}

function mp4BoxToEof(
  type: string,
  payloadBytes: number,
): Uint8Array<ArrayBuffer> {
  const buf = new Uint8Array(new ArrayBuffer(8 + payloadBytes));
  const view = new DataView(buf.buffer);
  view.setUint32(0, 0);
  for (let i = 0; i < 4; i++) buf[4 + i] = type.charCodeAt(i);
  return buf;
}

describe("findStreamingPriorityParts", () => {
  it("locates moov across standard, straddling, faststart, 64-bit, and to-EOF MP4 boxes, and returns [1] for non-MP4", async () => {
    // Trailing moov (part 5)
    const trailing = new Blob([
      mp4Box("ftyp", 12),
      mp4Box("mdat", 432),
      mp4Box("moov", 32),
    ]);
    await expect(findStreamingPriorityParts(trailing, 100, 5)).resolves.toEqual(
      [1, 5],
    );

    // Straddling moov (parts 4 & 5)
    const straddling = new Blob([
      mp4Box("ftyp", 12),
      mp4Box("mdat", 352),
      mp4Box("moov", 112),
    ]);
    await expect(
      findStreamingPriorityParts(straddling, 100, 5),
    ).resolves.toEqual([1, 4, 5]);

    // Faststart moov (part 1 only)
    const faststart = new Blob([
      mp4Box("ftyp", 12),
      mp4Box("moov", 32),
      mp4Box("mdat", 432),
    ]);
    await expect(
      findStreamingPriorityParts(faststart, 100, 5),
    ).resolves.toEqual([1]);

    // 64-bit extended-size mdat (size === 1) followed by to-EOF moov (size === 0)
    const extended = new Blob([
      mp4Box("ftyp", 12),
      mp4Box64("mdat", 424),
      mp4BoxToEof("moov", 32),
    ]);
    expect(extended.size).toBe(500);
    await expect(findStreamingPriorityParts(extended, 100, 5)).resolves.toEqual(
      [1, 5],
    );

    // Non-MP4 container (MKV/WebM EBML header)
    const mkv = new Uint8Array(500);
    mkv.set([0x1a, 0x45, 0xdf, 0xa3], 0);
    await expect(
      findStreamingPriorityParts(new Blob([mkv]), 100, 5),
    ).resolves.toEqual([1]);
  });

  it("falls back to tail parts on corrupt, truncated, or moov-less MP4 headers", async () => {
    // Truncated box declaring a size beyond EOF; last part is 100B (< TAIL_MOOV_SAFETY_BYTES), so parts 4 & 5.
    const corruptHeader = new Uint8Array(16);
    const view = new DataView(corruptHeader.buffer);
    view.setUint32(0, 9999);
    for (let i = 0; i < 4; i++) corruptHeader[4 + i] = "mdat".charCodeAt(i);
    const truncated = new Blob([
      mp4Box("ftyp", 12),
      corruptHeader,
      new Uint8Array(464),
    ]);
    await expect(
      findStreamingPriorityParts(truncated, 100, 5),
    ).resolves.toEqual([1, 4, 5]);

    // Valid boxes with no moov at all
    const noMoov = new Blob([mp4Box("ftyp", 12), mp4Box("mdat", 472)]);
    await expect(findStreamingPriorityParts(noMoov, 100, 5)).resolves.toEqual([
      1, 4, 5,
    ]);
  });
});

describe("S3MultipartUpload streaming", () => {
  it("uploads header and moov parts first, triggers startStreaming (tolerating failure), and skips below MIN_STREAMING_PARTS", async () => {
    const partSize = 100;
    const partCount = 5;
    expect(partCount).toBeGreaterThanOrEqual(MIN_STREAMING_PARTS);
    const file = new File(
      [mp4Box("ftyp", 12), mp4Box("mdat", 432), mp4Box("moov", 32)],
      "clip.mp4",
    );

    const events: string[] = [];
    const api: MultipartUploadApi = {
      ...fakeApi(),
      startStreaming: vi.fn(async () => {
        events.push("startStreaming");
        throw new ApiError("Flag off", 404, "not-found");
      }),
      complete: vi.fn(async () => {
        events.push("complete");
      }),
    };
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const partNumber = Number(
        new URL(String(input)).searchParams.get("partNumber"),
      );
      events.push(`put:${partNumber}`);
      return new Response(null, {
        status: 200,
        headers: { ETag: `"etag-${partNumber}"` },
      });
    });

    const streamed = run({
      file,
      multipart: { uploadId: "upload-stream", partSize, partCount },
      streaming: true,
      concurrency: 1,
      api,
      store: memoryStore(),
      fetch: fetchMock,
    });
    streamed.upload.start();

    expect(await streamed.finished).toBeNull();
    expect(events).toEqual([
      "put:1",
      "put:5",
      "startStreaming",
      "put:2",
      "put:3",
      "put:4",
      "complete",
    ]);
    expect(api.startStreaming).toHaveBeenCalledWith("clip-1", "upload-stream");

    // Below MIN_STREAMING_PARTS: startStreaming is never called.
    const smallApi: MultipartUploadApi = {
      ...fakeApi(),
      startStreaming: vi.fn(async () => undefined),
    };
    const small = run({
      streaming: true,
      api: smallApi,
      store: memoryStore(),
      fetch: fakeStorage().fetch,
    });
    small.upload.start();

    expect(await small.finished).toBeNull();
    expect(smallApi.startStreaming).not.toHaveBeenCalled();
  });
});
