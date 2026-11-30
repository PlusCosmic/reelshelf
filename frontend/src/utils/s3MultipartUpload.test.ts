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
  sleep?: (ms: number) => Promise<void>;
  concurrency?: number;
}) {
  const progress: [number, number][] = [];
  let upload!: S3MultipartUpload;
  const finished = new Promise<Error | null>((resolve) => {
    upload = new S3MultipartUpload({
      file: new File([new Uint8Array(FILE_SIZE)], "clip.mp4"),
      clipId: "clip-1",
      multipart,
      resumeKey,
      now: () => NOW,
      sleep: options.sleep ?? (async () => undefined),
      retryDelays: [100, 200, 400],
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
  it("sends every part in parallel, then completes with their ETags", async () => {
    const api = fakeApi();
    const store = memoryStore();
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
    // One batch of URLs for all three parts, and nothing to list for an upload this browser never saw.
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
    // Done, so nothing is left to resume.
    expect(store.entries.size).toBe(0);
  });

  it("keeps each finished part for a reload while it goes", async () => {
    const store = memoryStore();
    const saves: SavedMultipartUpload[] = [];
    const save = store.save;
    store.save = (key, value) => {
      saves.push(structuredClone(value));
      save(key, value);
    };
    const { upload, finished } = run({
      api: fakeApi(),
      store,
      fetch: fakeStorage().fetch,
      concurrency: 1,
    });

    upload.start();
    await finished;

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
  });

  it("retries a failing part with backoff", async () => {
    const sleep = vi.fn(async () => undefined);
    const storage = fakeStorage({ 2: 2 });
    const api = fakeApi();
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: storage.fetch,
      sleep,
    });

    upload.start();

    expect(await finished).toBeNull();
    expect(sleep.mock.calls).toEqual([[100], [200]]);
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);
  });

  it("gives up on a part that keeps failing, without completing", async () => {
    const api = fakeApi();
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: fakeStorage({ 3: 99 }).fetch,
    });

    upload.start();

    expect((await finished)?.message).toBe(uploadCopy.errors.partFailed);
    expect(api.complete).not.toHaveBeenCalled();
  });

  it("resumes after a reload, sending only the parts storage doesn't have", async () => {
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

  it("stops quietly on abort, and carries on from there on start", async () => {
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
  });

  it("carries on when started again before an aborted run has unwound", async () => {
    const api = fakeApi();
    const store = memoryStore();
    // Each PUT waits for the test to let it answer, so the aborted run is still waiting when start comes.
    const held: (() => void)[] = [];
    let open = 0;
    let maxOpen = 0;
    const fetch = vi.fn(async (input: RequestInfo | URL) => {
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
    const { upload, finished } = run({ api, store, fetch });
    const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

    upload.start();
    await settle();
    expect(held).toHaveLength(3);

    upload.abort();
    upload.start();
    await settle();
    // The new run waits for the aborted one rather than sending the same parts beside it.
    expect(held).toHaveLength(3);

    // The aborted run's parts land; their ETags are kept, and the new run completes with them.
    held.splice(0).forEach((resolve) => resolve());
    expect(await finished).toBeNull();
    expect(maxOpen).toBe(3);
    expect(api.complete).toHaveBeenCalledTimes(1);
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);
    expect(store.entries.has(resumeKey)).toBe(false);
  });

  it("starts nothing more when aborted again before the previous run unwound", async () => {
    const api = fakeApi();
    const store = memoryStore();
    const held: (() => void)[] = [];
    const fetch = vi.fn(
      async (_input: RequestInfo | URL, init?: RequestInit) => {
        await new Promise<void>((resolve) => held.push(resolve));
        if (init?.signal?.aborted)
          throw new DOMException("Aborted", "AbortError");
        return new Response(null, { status: 200, headers: { ETag: '"e"' } });
      },
    ) as unknown as typeof globalThis.fetch;
    const onSuccess = vi.fn();
    const onError = vi.fn();
    const upload = new S3MultipartUpload({
      file: new File([new Uint8Array(FILE_SIZE)], "clip.mp4"),
      clipId: "clip-1",
      multipart,
      resumeKey,
      api,
      store,
      fetch,
      now: () => NOW,
      sleep: async () => undefined,
      onProgress: () => undefined,
      onSuccess,
      onError,
    });

    upload.start();
    await new Promise((resolve) => setTimeout(resolve, 0));
    upload.abort();
    upload.start();
    upload.abort();
    held.splice(0).forEach((resolve) => resolve());
    await new Promise((resolve) => setTimeout(resolve, 10));

    expect(fetch).toHaveBeenCalledTimes(3);
    expect(api.complete).not.toHaveBeenCalled();
    expect(onSuccess).not.toHaveBeenCalled();
    expect(onError).not.toHaveBeenCalled();
  });

  it("cuts a retry's wait short on abort, so a resume isn't held up behind it", async () => {
    const api = fakeApi();
    const storage = fakeStorage({ 1: 1 });
    // A wait that never ends unless the upload stops waiting for it.
    const sleep = vi.fn(() => new Promise<void>(() => undefined));
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: storage.fetch,
      sleep,
    });

    upload.start();
    await vi.waitFor(() => expect(sleep).toHaveBeenCalled());
    upload.abort();
    sleep.mockImplementation(async () => undefined);
    upload.start();

    expect(await finished).toBeNull();
    expect(api.complete).toHaveBeenCalledWith("clip-1", "upload-1", allParts);
  });

  it("asks for a part's URL again when storage refuses the old one", async () => {
    const api = fakeApi();
    let refused = false;
    const fetch = vi.fn(async (input: RequestInfo | URL) => {
      const partNumber = new URL(String(input)).searchParams.get("partNumber");
      if (partNumber === "1" && !refused) {
        refused = true;
        return new Response(null, { status: 403 });
      }
      return new Response(null, {
        status: 200,
        headers: { ETag: `"etag-${partNumber}"` },
      });
    });
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch,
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
  });

  it("fails when the API won't complete the file, with the API's reason", async () => {
    const api = fakeApi();
    api.complete.mockRejectedValue(
      new ApiError("The file has no video in it.", 422, "validation"),
    );
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: fakeStorage().fetch,
    });

    upload.start();

    expect((await finished)?.message).toBe("The file has no video in it.");
    expect(api.complete).toHaveBeenCalledTimes(1);
  });

  it("tries completing again when the check couldn't finish", async () => {
    const api = fakeApi();
    api.complete
      .mockRejectedValueOnce(new ApiError("Try again", 503, "unexpected"))
      .mockResolvedValueOnce(undefined);
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: fakeStorage().fetch,
    });

    upload.start();

    expect(await finished).toBeNull();
    expect(api.complete).toHaveBeenCalledTimes(2);
  });
});

describe("resumeSavedMultipartUpload", () => {
  const saved: SavedMultipartUpload = {
    clipId: "clip-1",
    ...multipart,
    parts: { 1: '"etag-1"' },
    savedAt: NOW - 60_000,
  };

  it("picks up an upload the API still has open", async () => {
    const deleteClip = vi.fn(async () => undefined);

    const response = await resumeSavedMultipartUpload({
      resumeKey,
      api: fakeApi(),
      store: memoryStore(saved),
      now: () => NOW,
      deleteClip,
    });

    expect(response?.clipId).toBe("clip-1");
    expect(response?.upload.protocol).toBe("s3-multipart");
    expect(response?.upload.multipart).toEqual(multipart);
    expect(deleteClip).not.toHaveBeenCalled();
  });

  it("forgets an upload that is gone and deletes the clip waiting on it", async () => {
    const api = fakeApi();
    api.listParts.mockRejectedValue(new ApiError("Gone", 404, "not-found"));
    const store = memoryStore(saved);
    const deleteClip = vi.fn(async () => undefined);

    const response = await resumeSavedMultipartUpload({
      resumeKey,
      api,
      store,
      now: () => NOW,
      deleteClip,
    });

    expect(response).toBeNull();
    expect(deleteClip).toHaveBeenCalledWith("clip-1");
    expect(store.entries.size).toBe(0);
  });

  it("forgets a clip that has moved on, without deleting it", async () => {
    const api = fakeApi();
    api.listParts.mockRejectedValue(new ApiError("Done", 409, "conflict"));
    const store = memoryStore(saved);
    const deleteClip = vi.fn(async () => undefined);

    const response = await resumeSavedMultipartUpload({
      resumeKey,
      api,
      store,
      now: () => NOW,
      deleteClip,
    });

    expect(response).toBeNull();
    expect(deleteClip).not.toHaveBeenCalled();
    expect(store.entries.size).toBe(0);
  });

  it("ignores an upload older than the bucket keeps them", async () => {
    const api = fakeApi();
    const old = memoryStore({ ...saved, savedAt: NOW - 24 * 60 * 60 * 1000 });

    expect(
      await resumeSavedMultipartUpload({
        resumeKey,
        api,
        store: old,
        now: () => NOW,
        deleteClip: vi.fn(),
      }),
    ).toBeNull();
    expect(old.entries.size).toBe(0);
    expect(api.listParts).not.toHaveBeenCalled();
  });
});

describe("localResumeStore", () => {
  it("does without storage it can't reach", () => {
    // No window.localStorage here, as in some private windows: nothing is kept, and nothing throws.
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

describe("findStreamingPriorityParts", () => {
  it("picks part 1 and the trailing moov part for a non-faststart MP4", async () => {
    // 5 parts of 100 bytes = 500 bytes: ftyp (20B) + mdat (440B) + moov (40B at bytes 460..500 -> part 5)
    const blob = new Blob([
      mp4Box("ftyp", 12),
      mp4Box("mdat", 432),
      mp4Box("moov", 32),
    ]);
    expect(blob.size).toBe(500);

    await expect(findStreamingPriorityParts(blob, 100, 5)).resolves.toEqual([
      1, 5,
    ]);
  });

  it("includes both parts when moov straddles the last two parts", async () => {
    // 5 parts of 100 bytes: ftyp (20B) + mdat (360B) + moov (120B at bytes 380..500 -> parts 4 & 5)
    const blob = new Blob([
      mp4Box("ftyp", 12),
      mp4Box("mdat", 352),
      mp4Box("moov", 112),
    ]);
    expect(blob.size).toBe(500);

    await expect(findStreamingPriorityParts(blob, 100, 5)).resolves.toEqual([
      1, 4, 5,
    ]);
  });

  it("picks only part 1 for a faststart MP4 whose moov is at the beginning", async () => {
    const blob = new Blob([
      mp4Box("ftyp", 12),
      mp4Box("moov", 32),
      mp4Box("mdat", 432),
    ]);
    await expect(findStreamingPriorityParts(blob, 100, 5)).resolves.toEqual([
      1,
    ]);
  });

  it("picks only part 1 for non-MP4 containers like MKV/WebM", async () => {
    const mkv = new Uint8Array(500);
    mkv.set([0x1a, 0x45, 0xdf, 0xa3], 0); // EBML header
    await expect(
      findStreamingPriorityParts(new Blob([mkv]), 100, 5),
    ).resolves.toEqual([1]);
  });
});

describe("S3MultipartUpload streaming", () => {
  it("uploads header and moov parts first, triggers startStreaming, then uploads remaining parts in order", async () => {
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

    const store = memoryStore();
    const finished = new Promise<Error | null>((resolve) => {
      const upload = new S3MultipartUpload({
        file,
        clipId: "clip-1",
        multipart: { uploadId: "upload-stream", partSize, partCount },
        resumeKey,
        streaming: true,
        concurrency: 1,
        api,
        store,
        fetch: fetchMock,
        now: () => NOW,
        sleep: async () => undefined,
        onProgress: () => undefined,
        onSuccess: () => resolve(null),
        onError: (err) => resolve(err),
      });
      upload.start();
    });

    expect(await finished).toBeNull();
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
  });

  it("ignores startStreaming failures and still completes the upload", async () => {
    const file = new File([new Uint8Array(500)], "clip.mkv");
    const api: MultipartUploadApi = {
      ...fakeApi(),
      startStreaming: vi.fn(async () => {
        throw new ApiError("Flag off", 404, "not-found");
      }),
    };
    const storage = fakeStorage();

    const finished = new Promise<Error | null>((resolve) => {
      const upload = new S3MultipartUpload({
        file,
        clipId: "clip-1",
        multipart: { uploadId: "upload-stream", partSize: 100, partCount: 5 },
        resumeKey,
        streaming: true,
        api,
        store: memoryStore(),
        fetch: storage.fetch,
        now: () => NOW,
        sleep: async () => undefined,
        onProgress: () => undefined,
        onSuccess: () => resolve(null),
        onError: (err) => resolve(err),
      });
      upload.start();
    });

    expect(await finished).toBeNull();
    expect(api.startStreaming).toHaveBeenCalledTimes(1);
    expect(api.complete).toHaveBeenCalledTimes(1);
  });

  it("skips streaming when partCount is below MIN_STREAMING_PARTS", async () => {
    const api: MultipartUploadApi = {
      ...fakeApi(),
      startStreaming: vi.fn(async () => undefined),
    };
    const storage = fakeStorage();
    const { upload, finished } = run({
      api,
      store: memoryStore(),
      fetch: storage.fetch,
    });
    // Override with streaming: true on a 3-part upload (< MIN_STREAMING_PARTS).
    void upload;
    const smallDone = new Promise<Error | null>((resolve) => {
      const small = new S3MultipartUpload({
        file: new File([new Uint8Array(FILE_SIZE)], "small.mp4"),
        clipId: "clip-1",
        multipart,
        resumeKey,
        streaming: true,
        api,
        store: memoryStore(),
        fetch: storage.fetch,
        now: () => NOW,
        sleep: async () => undefined,
        onProgress: () => undefined,
        onSuccess: () => resolve(null),
        onError: (err) => resolve(err),
      });
      small.start();
    });
    void finished;

    expect(await smallDone).toBeNull();
    expect(api.startStreaming).not.toHaveBeenCalled();
  });
});
