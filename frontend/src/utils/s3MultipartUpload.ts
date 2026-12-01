import type {
  CompletedUploadPart,
  CreateClipResponse,
  MultipartUploadInfo,
  PresignedUploadParts,
  UploadedPart,
} from "@/api-client";
import { ApiError } from "@/shared/services/api-error";
import { createMultipartUploadApi } from "@/shared/services/apiClients";
import { uploadCopy } from "@/copy/upload";

/** The API's side of a multipart upload (`api/Video/MultipartUploadEndpoints.cs`). */
export type MultipartUploadApi = {
  presignParts: (
    clipId: string,
    uploadId: string,
    partNumbers: number[],
  ) => Promise<PresignedUploadParts>;
  listParts: (clipId: string, uploadId: string) => Promise<UploadedPart[]>;
  startStreaming?: (clipId: string, uploadId: string) => Promise<void>;
  complete: (
    clipId: string,
    uploadId: string,
    parts: CompletedUploadPart[],
  ) => Promise<void>;
};

/** What a reload needs to pick an upload back up: the clip, the upload and the parts already sent. */
export type SavedMultipartUpload = {
  clipId: string;
  uploadId: string;
  partSize: number;
  partCount: number;
  /** ETags by part number. */
  parts: Record<number, string>;
  savedAt: number;
};

export type ResumeStore = {
  load: (key: string) => SavedMultipartUpload | null;
  save: (key: string, upload: SavedMultipartUpload) => void;
  remove: (key: string) => void;
};

export type S3MultipartUploadOptions = {
  file: File;
  clipId: string;
  multipart: MultipartUploadInfo;
  /** Where progress is kept for resuming after a reload; see `multipartResumeKey`. */
  resumeKey: string;
  onProgress: (uploaded: number, total: number) => void;
  onSuccess: () => void;
  onError: (error: Error) => void;
  api?: MultipartUploadApi;
  store?: ResumeStore;
  fetch?: typeof fetch;
  sleep?: (ms: number) => Promise<void>;
  now?: () => number;
  /** Parts sent at once. */
  concurrency?: number;
  /** Waits between attempts of one part, or of an API call that may pass on a second try. */
  retryDelays?: number[];
  /**
   * When true (gated on `streaming-transcode`) and the upload has at least `MIN_STREAMING_PARTS` parts, upload the
   * container header parts first and notify the API so a worker can start transcoding while the middle parts upload.
   */
  streaming?: boolean;
};

/** Smallest multipart upload worth streaming; matches `MultipartUploadParts.MinStreamingParts`. */
export const MIN_STREAMING_PARTS = 4;
const PART_URL_BATCH = 10;
/** A tail part smaller than this may split an MP4 `moov` box across the last two parts. */
const TAIL_MOOV_SAFETY_BYTES = 2 * 1024 * 1024;
const MAX_MP4_BOX_WALK = 64;
/** A part URL this close to expiring is asked for again rather than risked. */
const PART_URL_MARGIN_MS = 5 * 60 * 1000;
/** The bucket's lifecycle rule aborts unfinished uploads after a day; give up on one a little before that. */
const RESUME_MAX_AGE_MS = 23 * 60 * 60 * 1000;
const RESUME_PREFIX = "reelshelf:clip-upload:";

/** One file's upload in one book: the same file dropped on the same book after a reload resumes it. */
export function multipartResumeKey(
  categoryId: string,
  md5Hash: string,
  fileSize: number,
) {
  return `${RESUME_PREFIX}${categoryId}:${md5Hash}:${fileSize}`;
}

/** localStorage, which may be missing or refuse (private windows, full or blocked storage): then nothing resumes. */
export const localResumeStore: ResumeStore = {
  load(key) {
    try {
      const raw = window.localStorage.getItem(key);
      return raw ? (JSON.parse(raw) as SavedMultipartUpload) : null;
    } catch {
      return null;
    }
  },
  save(key, upload) {
    try {
      window.localStorage.setItem(key, JSON.stringify(upload));
    } catch {
      // Resuming is a convenience; the upload carries on without it.
    }
  },
  remove(key) {
    try {
      window.localStorage.removeItem(key);
    } catch {
      // As above.
    }
  },
};

export const defaultMultipartUploadApi: MultipartUploadApi = {
  presignParts: (clipId, uploadId, partNumbers) =>
    createMultipartUploadApi().presignUploadParts({
      clipId,
      presignUploadPartsRequest: { uploadId, partNumbers },
    }),
  listParts: async (clipId, uploadId) =>
    (await createMultipartUploadApi().listUploadParts({ clipId, uploadId }))
      .parts,
  startStreaming: async (clipId, uploadId) => {
    await createMultipartUploadApi().startStreamingUpload({
      clipId,
      startStreamingUploadRequest: { uploadId },
    });
  },
  complete: async (clipId, uploadId, parts) => {
    await createMultipartUploadApi().completeUpload({
      clipId,
      completeUploadRequest: { uploadId, parts },
    });
  },
};

const wait = (ms: number) => new Promise<void>((r) => setTimeout(r, ms));

/** An API error worth one more try: the network, a 5xx (503 is a check that couldn't finish) or a 429. */
function isRetryableApiError(error: unknown) {
  if (!(error instanceof ApiError)) return true;
  return error.status === 0 || error.status === 429 || error.status >= 500;
}

class PartUploadError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

/**
 * A saved upload this browser can pick up again, as the prepared clip it belongs to, or null. The API is
 * asked first: a clip that moved on (409) or an upload that is gone (404) is forgotten, and for the latter the
 * clip waiting on it is deleted so the file can be prepared afresh.
 */
export async function resumeSavedMultipartUpload({
  resumeKey,
  api = defaultMultipartUploadApi,
  store = localResumeStore,
  now = Date.now,
  deleteClip,
}: {
  resumeKey: string;
  api?: MultipartUploadApi;
  store?: ResumeStore;
  now?: () => number;
  deleteClip: (clipId: string) => Promise<void>;
}): Promise<CreateClipResponse | null> {
  const saved = store.load(resumeKey);
  if (!saved) return null;
  if (
    typeof saved.clipId !== "string" ||
    typeof saved.uploadId !== "string" ||
    !(saved.partSize > 0) ||
    !(saved.partCount > 0) ||
    now() - saved.savedAt > RESUME_MAX_AGE_MS
  ) {
    store.remove(resumeKey);
    return null;
  }

  try {
    await api.listParts(saved.clipId, saved.uploadId);
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) {
      store.remove(resumeKey);
      await deleteClip(saved.clipId).catch(() => undefined);
      return null;
    }
    if (error instanceof ApiError && error.status === 409) {
      store.remove(resumeKey);
      return null;
    }
    throw error;
  }

  return {
    clipId: saved.clipId,
    videoId: saved.clipId,
    upload: {
      protocol: "s3-multipart",
      endpoint: "",
      headers: {},
      metadata: {},
      expiresAt: new Date(saved.savedAt + RESUME_MAX_AGE_MS),
      multipart: {
        uploadId: saved.uploadId,
        partSize: saved.partSize,
        partCount: saved.partCount,
      },
    },
  };
}

/**
 * Picks the 1-based parts that hold container headers so a worker can probe and decode from byte 0 while middle parts
 * are still uploading. For MP4/MOV files (`ftyp`), walks top-level ISO BMFF boxes (reading only 16-byte box headers)
 * to locate the `moov` box; if `moov` sits at the end (common for ShadowPlay/OBS recordings), returns part 1 plus the
 * exact `moov` part(s). For MKV/WebM (headers at byte 0), part 1 alone is enough.
 */
export async function findStreamingPriorityParts(
  file: Blob,
  partSize: number,
  partCount: number,
): Promise<number[]> {
  if (partCount <= 1 || partSize <= 0 || file.size <= 0) return [1];

  const priority = new Set<number>([1]);
  const addTailFallback = () => {
    priority.add(partCount);
    const lastPartSize = file.size - (partCount - 1) * partSize;
    if (lastPartSize < TAIL_MOOV_SAFETY_BYTES && partCount >= 3) {
      priority.add(partCount - 1);
    }
  };

  try {
    let pos = 0;
    let isIsoBmff = false;
    for (
      let step = 0;
      step < MAX_MP4_BOX_WALK && pos + 8 <= file.size;
      step++
    ) {
      const header = new DataView(
        await file.slice(pos, Math.min(pos + 16, file.size)).arrayBuffer(),
      );
      if (header.byteLength < 8) break;
      let size = header.getUint32(0);
      const type = String.fromCharCode(
        header.getUint8(4),
        header.getUint8(5),
        header.getUint8(6),
        header.getUint8(7),
      );
      let headerSize = 8;
      if (size === 1) {
        if (header.byteLength < 16) break;
        const high = header.getUint32(8);
        const low = header.getUint32(12);
        size = high * 0x1_0000_0000 + low;
        headerSize = 16;
      } else if (size === 0) {
        size = file.size - pos;
      }

      if (step === 0) {
        // Non-MP4 containers (e.g. MKV/WebM) keep headers at the start, so part 1 alone suffices.
        if (type !== "ftyp") return [1];
        isIsoBmff = true;
      }

      if (size < headerSize || pos + size > file.size) {
        if (isIsoBmff) addTailFallback();
        break;
      }

      if (type === "moov") {
        const firstPart = Math.floor(pos / partSize) + 1;
        const lastPart = Math.min(
          partCount,
          Math.floor((pos + size - 1) / partSize) + 1,
        );
        if (lastPart - firstPart + 1 <= 3) {
          for (let p = firstPart; p <= lastPart; p++) priority.add(p);
        } else {
          addTailFallback();
        }
        return [...priority].sort((a, b) => a - b);
      }

      pos += size;
    }

    if (isIsoBmff) addTailFallback();
  } catch {
    // If reading headers fails for any reason, upload part 1 and the last part first as a safe default.
    addTailFallback();
  }

  return [...priority].sort((a, b) => a - b);
}

/**
 * A presigned S3 multipart upload straight to storage: the file is cut into the API's part size, a few parts go
 * up at once to URLs the API presigns in small batches, each part is retried with backoff, and the API joins and
 * checks the file at the end. Finished parts and their ETags are kept under `resumeKey`, so after a reload the
 * same file picks up where it stopped (the API's part list is the truth). `abort` stops it like a pause, and
 * `start` carries on; cancelling for good is deleting the clip, which aborts the upload server-side.
 */
export class S3MultipartUpload {
  private readonly options: Required<
    Omit<S3MultipartUploadOptions, "onProgress" | "onSuccess" | "onError">
  > &
    Pick<S3MultipartUploadOptions, "onProgress" | "onSuccess" | "onError">;
  private readonly done = new Map<number, string>();
  private readonly urls = new Map<number, { url: string; expiresAt: number }>();
  private batch: Promise<void> | null = null;
  /** The latest run's: aborted once it is paused, replaced when it is started again. */
  private controller: AbortController | null = null;
  /** The latest run, settled once it has unwound (an aborted one too). */
  private current: Promise<void> = Promise.resolve();
  private reconciled = false;

  constructor(options: S3MultipartUploadOptions) {
    this.options = {
      api: defaultMultipartUploadApi,
      store: localResumeStore,
      fetch: (input, init) => fetch(input, init),
      sleep: wait,
      now: Date.now,
      concurrency: 4,
      retryDelays: [1000, 3000, 5000, 10000, 20000],
      streaming: false,
      ...options,
    };
  }

  /**
   * Starts the upload, or carries on after `abort`. Each run has its own signal, and a run started while an
   * aborted one is still unwinding (waiting on a part or a URL) begins once that one has settled, so the two
   * never send parts at once and only the latest run can report success or failure.
   */
  start() {
    if (this.controller && !this.controller.signal.aborted) return;
    const controller = new AbortController();
    this.controller = controller;
    const { signal } = controller;
    this.current = this.current.then(() =>
      signal.aborted ? undefined : this.run(signal),
    );
  }

  abort() {
    this.controller?.abort();
  }

  private get uploadId() {
    return this.options.multipart.uploadId;
  }

  private partRange(partNumber: number) {
    const { partSize } = this.options.multipart;
    const start = (partNumber - 1) * partSize;
    return { start, end: Math.min(start + partSize, this.options.file.size) };
  }

  private uploadedBytes() {
    let bytes = 0;
    for (const partNumber of this.done.keys()) {
      const { start, end } = this.partRange(partNumber);
      bytes += end - start;
    }
    return bytes;
  }

  private reportProgress() {
    this.options.onProgress(this.uploadedBytes(), this.options.file.size);
  }

  private save() {
    const { clipId, multipart, resumeKey, store, now } = this.options;
    store.save(resumeKey, {
      clipId,
      uploadId: multipart.uploadId,
      partSize: multipart.partSize,
      partCount: multipart.partCount,
      parts: Object.fromEntries(this.done),
      savedAt: store.load(resumeKey)?.savedAt ?? now(),
    });
  }

  private async run(signal: AbortSignal) {
    try {
      if (!this.reconciled) {
        await this.reconcile(signal);
        this.reconciled = true;
      }
      this.reportProgress();

      const useStreaming =
        this.options.streaming &&
        this.options.multipart.partCount >= MIN_STREAMING_PARTS &&
        typeof this.options.api.startStreaming === "function";

      if (useStreaming) {
        const priority = await findStreamingPriorityParts(
          this.options.file,
          this.options.multipart.partSize,
          this.options.multipart.partCount,
        );
        if (signal.aborted) return;

        const pendingPriority = priority.filter((n) => !this.done.has(n));
        if (pendingPriority.length > 0) {
          await this.uploadParts(pendingPriority, signal);
          if (signal.aborted) return;
        }

        // Streaming is best-effort: never fail or stall the upload if triggering it fails.
        void this.options.api.startStreaming!(
          this.options.clipId,
          this.uploadId,
        ).catch(() => undefined);
      }

      const pending: number[] = [];
      for (let n = 1; n <= this.options.multipart.partCount; n++) {
        if (!this.done.has(n)) pending.push(n);
      }
      await this.uploadParts(pending, signal);
      if (signal.aborted) return;

      const parts = [...this.done.entries()]
        .sort(([a], [b]) => a - b)
        .map(([partNumber, etag]) => ({ partNumber, etag }));
      await this.withApiRetries(
        () =>
          this.options.api.complete(this.options.clipId, this.uploadId, parts),
        signal,
      );
      // Paused while completing: the next run completes again (the API accepts a repeat) and reports it.
      if (signal.aborted) return;
      this.options.store.remove(this.options.resumeKey);
      this.reportProgress();
      this.options.onSuccess();
    } catch (error) {
      if (signal.aborted) return;
      this.options.onError(
        error instanceof Error ? error : new Error(uploadCopy.errors.failed),
      );
    }
  }

  /**
   * Takes the parts storage already holds as done, when this upload was saved before (a reload, or a retry in
   * this tab), and records the upload so a reload from here on finds it.
   */
  private async reconcile(signal: AbortSignal) {
    const { store, resumeKey, clipId } = this.options;
    const saved = store.load(resumeKey);
    if (saved?.uploadId === this.uploadId) {
      const listed = await this.withApiRetries(
        () => this.options.api.listParts(clipId, this.uploadId),
        signal,
      );
      for (const part of listed) {
        if (
          part.partNumber < 1 ||
          part.partNumber > this.options.multipart.partCount
        ) {
          continue;
        }
        // A part cut short (a PUT that died half way never lands, but be sure) is sent again.
        const { start, end } = this.partRange(part.partNumber);
        if (part.size === end - start)
          this.done.set(part.partNumber, part.etag);
      }
    }
    this.save();
  }

  /** Sends the parts with a few at a time, stopping the rest when one fails for good. */
  private async uploadParts(partNumbers: number[], signal: AbortSignal) {
    const queue = [...partNumbers];
    let failure: unknown = null;
    const worker = async () => {
      while (queue.length && !signal.aborted && failure === null) {
        const partNumber = queue.shift()!;
        try {
          await this.uploadPart(partNumber, queue, signal);
        } catch (error) {
          failure ??= error;
        }
      }
    };
    await Promise.all(
      Array.from(
        { length: Math.min(this.options.concurrency, queue.length) },
        worker,
      ),
    );
    if (failure !== null) throw failure;
  }

  private async uploadPart(
    partNumber: number,
    upcoming: number[],
    signal: AbortSignal,
  ) {
    const { retryDelays, file } = this.options;
    const { start, end } = this.partRange(partNumber);
    for (let attempt = 0; ; attempt++) {
      try {
        const url = await this.partUrl(partNumber, upcoming);
        const response = await this.options.fetch(url, {
          method: "PUT",
          body: file.slice(start, end),
          signal,
        });
        if (!response.ok) {
          console.warn(
            `Upload part ${partNumber} was refused (${response.status})`,
          );
          throw new PartUploadError(
            uploadCopy.errors.partFailed,
            response.status,
          );
        }
        const etag = response.headers.get("ETag");
        if (!etag) {
          // The bucket's CORS must expose ETag; without it the upload can't be completed.
          console.warn(`Storage sent no ETag for upload part ${partNumber}`);
          throw new PartUploadError(uploadCopy.errors.partFailed, 0);
        }
        this.done.set(partNumber, etag);
        this.save();
        this.reportProgress();
        return;
      } catch (error) {
        if (signal.aborted) throw error;
        // An expired or refused URL is asked for afresh on the next attempt.
        if (error instanceof PartUploadError && error.status === 403) {
          this.urls.delete(partNumber);
        }
        if (
          attempt >= retryDelays.length ||
          (error instanceof ApiError && !isRetryableApiError(error)) ||
          // The upload itself is gone or the request is wrong; another try won't change that.
          (error instanceof PartUploadError &&
            (error.status === 400 || error.status === 404))
        ) {
          throw error;
        }
        await this.pause(retryDelays[attempt], signal);
        if (signal.aborted) throw error;
      }
    }
  }

  /** The part's URL, asking for it with the next few parts' when there is none still fresh. */
  private async partUrl(partNumber: number, upcoming: number[]) {
    for (;;) {
      const cached = this.urls.get(partNumber);
      if (
        cached &&
        cached.expiresAt - this.options.now() > PART_URL_MARGIN_MS
      ) {
        return cached.url;
      }
      if (this.batch) {
        await this.batch.catch(() => undefined);
        continue;
      }
      const numbers = [
        partNumber,
        ...upcoming.filter((n) => n !== partNumber && !this.hasFreshUrl(n)),
      ].slice(0, PART_URL_BATCH);
      this.batch = this.presign(numbers);
      try {
        await this.batch;
      } finally {
        this.batch = null;
      }
      const fresh = this.urls.get(partNumber);
      if (!fresh) {
        console.warn(`No URL came back for upload part ${partNumber}`);
        throw new Error(uploadCopy.errors.partFailed);
      }
      return fresh.url;
    }
  }

  private hasFreshUrl(partNumber: number) {
    const cached = this.urls.get(partNumber);
    return (
      !!cached && cached.expiresAt - this.options.now() > PART_URL_MARGIN_MS
    );
  }

  private async presign(partNumbers: number[]) {
    const presigned = await this.options.api.presignParts(
      this.options.clipId,
      this.uploadId,
      partNumbers,
    );
    const expiresAt = new Date(presigned.expiresAt).getTime();
    for (const part of presigned.parts) {
      this.urls.set(part.partNumber, { url: part.url, expiresAt });
    }
  }

  /** Waits out a retry delay, cut short by a pause so a resume isn't held up behind it. */
  private pause(ms: number, signal?: AbortSignal) {
    if (!signal) return this.options.sleep(ms);
    if (signal.aborted) return Promise.resolve();
    return new Promise<void>((resolve) => {
      const done = () => {
        signal.removeEventListener("abort", done);
        resolve();
      };
      signal.addEventListener("abort", done);
      void this.options.sleep(ms).then(done, done);
    });
  }

  private async withApiRetries<T>(
    call: () => Promise<T>,
    signal?: AbortSignal,
  ): Promise<T> {
    const { retryDelays } = this.options;
    for (let attempt = 0; ; attempt++) {
      try {
        return await call();
      } catch (error) {
        if (
          signal?.aborted ||
          attempt >= retryDelays.length ||
          !isRetryableApiError(error)
        ) {
          throw error;
        }
        await this.pause(retryDelays[attempt], signal);
        if (signal?.aborted) throw error;
      }
    }
  }
}
