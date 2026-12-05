import type { StreamSource } from "@/shared/utils/videoStream";
import { createPlaybackApi } from "./apiClients";

/**
 * Coarse device buckets the API accepts for the fallback counter (`PlaybackFallbackValues.DeviceFamilies`), so it
 * can tell which devices lean on the stream service without recording anything finer.
 */
export type DeviceFamily =
  | "iphone_pre_15pro"
  | "ipad"
  | "mac_pre_m3"
  | "android_sw"
  | "desktop_other"
  | "mobile_other"
  | "other";

export type FpsBucket = "<=30" | ">30" | "unknown";

/**
 * The bucket for a browser that fell back from the AV1 file: an iPhone without AV1 is one before the 15 Pro, and a
 * Mac whose Safari can't decode it is one before M3. iPadOS asks for desktop pages, so it reads as a Mac with touch.
 */
export function deviceFamily(
  userAgent: string,
  maxTouchPoints: number,
): DeviceFamily {
  if (/iPhone|iPod/.test(userAgent)) return "iphone_pre_15pro";
  if (/iPad/.test(userAgent)) return "ipad";
  if (/Macintosh/.test(userAgent))
    return maxTouchPoints > 1 ? "ipad" : "mac_pre_m3";
  if (/Android/.test(userAgent)) return "android_sw";
  if (/Mobi/.test(userAgent)) return "mobile_other";
  if (/Windows|Linux|CrOS|X11/.test(userAgent)) return "desktop_other";
  return "other";
}

export function fpsBucket(fps: number | null | undefined): FpsBucket {
  if (fps == null || !(fps > 0)) return "unknown";
  return fps <= 30 ? "<=30" : ">30";
}

/**
 * Counts a play that fell back from `skipped` (the AV1 file this browser can't decode) to the stream service. Fire
 * and forget: nothing waits on it, and a failed report changes nothing for the viewer.
 */
export function reportPlaybackFallback(skipped: StreamSource): void {
  const nav = typeof navigator === "undefined" ? undefined : navigator;
  void createPlaybackApi()
    .reportPlaybackFallback({
      playbackFallbackRequest: {
        platform: "web",
        deviceFamily: deviceFamily(
          nav?.userAgent ?? "",
          nav?.maxTouchPoints ?? 0,
        ),
        fpsBucket: fpsBucket(skipped.fps),
        reason: "no_decoder",
      },
    })
    .catch(() => undefined);
}
