// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from "vitest";
import type { PlaybackSource } from "@/api-client";
import { attachStream, canPlayProgressive, splitCodecs } from "./videoStream";

const av1Type = 'video/mp4; codecs="av01.0.08M.08"';
const av1Source: PlaybackSource = {
  url: "https://media.example/video.mp4",
  type: av1Type,
  height: 1080,
};
const hlsSource: PlaybackSource = {
  url: "https://stream.example/clips/a/v1/index.m3u8?exp=1&sig=s",
  type: "application/vnd.apple.mpegurl",
};
const h264Type = 'video/mp4; codecs="avc1.640028"';
const h264Source: PlaybackSource = {
  url: "https://media.example/video-h264.mp4",
  type: h264Type,
};

/** A `<video>` whose `canPlayType` answers yes to the given types. */
function video(...playable: string[]) {
  const element = document.createElement("video");
  vi.spyOn(element, "canPlayType").mockImplementation((type) =>
    playable.includes(type) ? "maybe" : "",
  );
  vi.spyOn(element, "load").mockImplementation(() => undefined);
  return element;
}

/** Stands in for `navigator.mediaCapabilities`; jsdom has none. */
function mockMediaCapabilities(
  decodingInfo: (
    config: MediaDecodingConfiguration,
  ) => Promise<{ supported: boolean }>,
) {
  const spy = vi.fn(decodingInfo);
  Object.defineProperty(navigator, "mediaCapabilities", {
    configurable: true,
    value: { decodingInfo: spy },
  });
  return spy;
}

function callbacks() {
  return { onFatal: vi.fn(), onUnsupported: vi.fn(), onFallback: vi.fn() };
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

afterEach(() => {
  Reflect.deleteProperty(navigator, "mediaCapabilities");
});

describe("splitCodecs", () => {
  it("splits one video and one audio codec into separate types, leaving ambiguous or single-codec types unchanged", () => {
    expect(splitCodecs('video/mp4; codecs="av01.0.08M.08,opus"')).toEqual({
      video: 'video/mp4; codecs="av01.0.08M.08"',
      audio: 'audio/mp4; codecs="opus"',
    });
    expect(splitCodecs('video/mp4; codecs="avc1.640028, mp4a.40.2"')).toEqual({
      video: 'video/mp4; codecs="avc1.640028"',
      audio: 'audio/mp4; codecs="mp4a.40.2"',
    });

    for (const type of [
      av1Type,
      "video/mp4",
      'video/mp4; codecs="av01.0.08M.08,avc1.640028"',
    ]) {
      expect(splitCodecs(type)).toEqual({ video: type });
    }
  });
});

describe("canPlayProgressive", () => {
  it("prefers MediaCapabilities (splitting audio codecs and sizing to source height) and falls back to canPlayType", async () => {
    const decodingInfo = mockMediaCapabilities(() =>
      Promise.resolve({ supported: true }),
    );
    expect(
      await canPlayProgressive(video(), { ...av1Source, height: 720 }),
    ).toBe(true);
    expect(decodingInfo).toHaveBeenCalledWith({
      type: "file",
      video: expect.objectContaining({
        contentType: av1Type,
        width: 1280,
        height: 720,
      }) as unknown,
    });

    expect(
      await canPlayProgressive(video(), {
        ...av1Source,
        type: 'video/mp4; codecs="av01.0.08M.08,opus"',
      }),
    ).toBe(true);
    expect(decodingInfo).toHaveBeenLastCalledWith({
      type: "file",
      video: expect.objectContaining({ contentType: av1Type }) as unknown,
      audio: { contentType: 'audio/mp4; codecs="opus"' },
    });

    // The source's own size and frame rate, when the API gives them.
    await canPlayProgressive(video(), {
      ...av1Source,
      width: 1080,
      height: 1920,
      fps: 30,
    });
    expect(decodingInfo).toHaveBeenLastCalledWith({
      type: "file",
      video: expect.objectContaining({
        width: 1080,
        height: 1920,
        framerate: 30,
      }) as unknown,
    });

    // Rejecting MediaCapabilities falls back to canPlayType.
    mockMediaCapabilities(() => Promise.reject(new TypeError("bad type")));
    expect(await canPlayProgressive(video(av1Type), av1Source)).toBe(true);

    // Absent MediaCapabilities uses canPlayType directly.
    Reflect.deleteProperty(navigator, "mediaCapabilities");
    expect(await canPlayProgressive(video(av1Type), av1Source)).toBe(true);
    expect(await canPlayProgressive(video(), av1Source)).toBe(false);
  });
});

describe("attachStream", () => {
  it("plays a playable MP4 as the video's own src, wires onFatal, and clears on detach", async () => {
    mockMediaCapabilities(() => Promise.resolve({ supported: true }));
    const element = video();
    const handlers = callbacks();
    const detach = attachStream(element, [av1Source], handlers);

    await vi.waitFor(() =>
      expect(element.getAttribute("src")).toBe(av1Source.url),
    );
    element.dispatchEvent(new Event("error"));
    expect(handlers.onFatal).toHaveBeenCalledTimes(1);

    detach();
    expect(element.hasAttribute("src")).toBe(false);
    element.dispatchEvent(new Event("error"));
    expect(handlers.onFatal).toHaveBeenCalledTimes(1);
    expect(handlers.onUnsupported).not.toHaveBeenCalled();
  });

  it("reports onUnsupported without attaching when sources are empty or none can decode", async () => {
    const emptyHandlers = callbacks();
    attachStream(video(), [], emptyHandlers);
    expect(emptyHandlers.onUnsupported).toHaveBeenCalledTimes(1);

    mockMediaCapabilities(() => Promise.resolve({ supported: false }));
    const element = video();
    const handlers = callbacks();
    attachStream(element, [av1Source], handlers);

    await vi.waitFor(() => expect(handlers.onUnsupported).toHaveBeenCalled());
    expect(element.hasAttribute("src")).toBe(false);
    expect(handlers.onFatal).not.toHaveBeenCalled();
  });

  it("attaches the first playable source in order", async () => {
    const playsAv1 = video(av1Type, h264Type);
    attachStream(playsAv1, [av1Source, h264Source], callbacks());
    await vi.waitFor(() =>
      expect(playsAv1.getAttribute("src")).toBe(av1Source.url),
    );

    const noAv1 = video(h264Type);
    const handlers = callbacks();
    attachStream(noAv1, [av1Source, h264Source], handlers);
    await vi.waitFor(() =>
      expect(noAv1.getAttribute("src")).toBe(h264Source.url),
    );
    expect(handlers.onUnsupported).not.toHaveBeenCalled();
  });

  it("leaves the video alone when detached before source 1 answers or between source 1 failing and source 2 resolving", async () => {
    // Case 1: detached before first source check resolves
    let answer1: (info: { supported: boolean }) => void = () => undefined;
    mockMediaCapabilities(
      () =>
        new Promise((resolve) => {
          answer1 = resolve;
        }),
    );
    const element1 = video();
    const handlers1 = callbacks();
    const detach1 = attachStream(element1, [av1Source], handlers1);
    detach1();
    answer1({ supported: true });
    await settle();

    expect(element1.hasAttribute("src")).toBe(false);
    expect(handlers1.onFatal).not.toHaveBeenCalled();
    expect(handlers1.onUnsupported).not.toHaveBeenCalled();

    // Case 2: source 1 returns unsupported, detached while source 2 check is in flight
    const resolvers: ((info: { supported: boolean }) => void)[] = [];
    mockMediaCapabilities(
      () =>
        new Promise((resolve) => {
          resolvers.push(resolve);
        }),
    );
    const element2 = video();
    const handlers2 = callbacks();
    const detach2 = attachStream(element2, [av1Source, h264Source], handlers2);

    resolvers[0]({ supported: false });
    await vi.waitFor(() => expect(resolvers).toHaveLength(2));
    detach2();
    resolvers[1]({ supported: true });
    await settle();

    expect(element2.hasAttribute("src")).toBe(false);
    expect(handlers2.onFatal).not.toHaveBeenCalled();
    expect(handlers2.onUnsupported).not.toHaveBeenCalled();
  });

  it("falls back to HLS only where the browser plays it natively, without asking MediaCapabilities, and says so", async () => {
    const decodingInfo = mockMediaCapabilities((config) =>
      Promise.resolve({
        supported: config.video?.contentType !== av1Type,
      }),
    );

    // Safari without AV1 (an older iPhone, a Mac before M3).
    const safari = video("application/vnd.apple.mpegurl");
    const safariHandlers = callbacks();
    attachStream(safari, [av1Source, hlsSource], safariHandlers);
    await vi.waitFor(() =>
      expect(safari.getAttribute("src")).toBe(hlsSource.url),
    );
    expect(safariHandlers.onFallback).toHaveBeenCalledExactlyOnceWith(
      av1Source,
      hlsSource,
    );
    expect(decodingInfo).toHaveBeenCalledTimes(1);
    expect(safariHandlers.onUnsupported).not.toHaveBeenCalled();

    // Chrome or Firefox without AV1: no native HLS, so nothing plays and nothing is counted.
    const chrome = video();
    const chromeHandlers = callbacks();
    attachStream(chrome, [av1Source, hlsSource], chromeHandlers);
    await vi.waitFor(() =>
      expect(chromeHandlers.onUnsupported).toHaveBeenCalled(),
    );
    expect(chrome.hasAttribute("src")).toBe(false);
    expect(chromeHandlers.onFallback).not.toHaveBeenCalled();

    // A device that decodes AV1 never gets to HLS.
    mockMediaCapabilities(() => Promise.resolve({ supported: true }));
    const capable = video("application/vnd.apple.mpegurl");
    const capableHandlers = callbacks();
    attachStream(capable, [av1Source, hlsSource], capableHandlers);
    await vi.waitFor(() =>
      expect(capable.getAttribute("src")).toBe(av1Source.url),
    );
    expect(capableHandlers.onFallback).not.toHaveBeenCalled();

    // HLS alone isn't a fallback from anything.
    const hlsOnly = video("application/vnd.apple.mpegurl");
    const hlsOnlyHandlers = callbacks();
    attachStream(hlsOnly, [hlsSource], hlsOnlyHandlers);
    await vi.waitFor(() =>
      expect(hlsOnly.getAttribute("src")).toBe(hlsSource.url),
    );
    expect(hlsOnlyHandlers.onFallback).not.toHaveBeenCalled();
  });
});
