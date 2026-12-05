import { afterEach, describe, expect, it, vi } from "vitest";
import {
  deviceFamily,
  fpsBucket,
  reportPlaybackFallback,
} from "./playbackFallback";

const api = vi.hoisted(() => ({
  reportPlaybackFallback: vi.fn(() => Promise.resolve()),
}));

vi.mock("./apiClients", () => ({ createPlaybackApi: () => api }));

afterEach(() => {
  api.reportPlaybackFallback.mockClear();
  vi.unstubAllGlobals();
});

const userAgents = {
  iphone:
    "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1",
  mac: "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15",
  android:
    "Mozilla/5.0 (Linux; Android 14; Pixel 6a) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0 Mobile Safari/537.36",
  windows:
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0 Safari/537.36",
};

describe("playback fallback", () => {
  it("buckets devices coarsely, telling an iPad from a Mac by touch", () => {
    expect(deviceFamily(userAgents.iphone, 5)).toBe("iphone_pre_15pro");
    expect(deviceFamily(userAgents.mac, 0)).toBe("mac_pre_m3");
    expect(deviceFamily(userAgents.mac, 5)).toBe("ipad");
    expect(deviceFamily(userAgents.android, 5)).toBe("android_sw");
    expect(deviceFamily(userAgents.windows, 0)).toBe("desktop_other");
    expect(deviceFamily("SomePhone Mobile", 1)).toBe("mobile_other");
    expect(deviceFamily("", 0)).toBe("other");
  });

  it("buckets the frame rate the API reported", () => {
    expect(fpsBucket(30)).toBe("<=30");
    expect(fpsBucket(24)).toBe("<=30");
    expect(fpsBucket(60)).toBe(">30");
    expect(fpsBucket(null)).toBe("unknown");
    expect(fpsBucket(undefined)).toBe("unknown");
    expect(fpsBucket(0)).toBe("unknown");
  });

  it("reports a web no-decoder fallback without letting a failure escape", async () => {
    vi.stubGlobal("navigator", {
      userAgent: userAgents.iphone,
      maxTouchPoints: 5,
    });
    api.reportPlaybackFallback.mockReturnValueOnce(
      Promise.reject(new Error("offline")),
    );

    reportPlaybackFallback({ url: "a.mp4", type: "video/mp4", fps: 60 });
    await Promise.resolve();

    expect(api.reportPlaybackFallback).toHaveBeenCalledExactlyOnceWith({
      playbackFallbackRequest: {
        platform: "web",
        deviceFamily: "iphone_pre_15pro",
        fpsBucket: ">30",
        reason: "no_decoder",
      },
    });
  });
});
