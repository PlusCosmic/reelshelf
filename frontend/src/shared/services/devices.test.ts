import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "./apiError";
import {
  fetchDeviceAuthorization,
  formatDeviceCode,
  isWindowsDesktop,
  normalizeDeviceCode,
} from "./devices";

const mocks = vi.hoisted(() => ({
  getDeviceAuthorization: vi.fn(),
}));

vi.mock("./apiClients", () => ({
  createDeviceApi: () => ({
    getDeviceAuthorization: mocks.getDeviceAuthorization,
  }),
}));

afterEach(() => {
  vi.clearAllMocks();
});

describe("devices", () => {
  it("normalizes and formats device codes, returning null on 404 and rethrowing other API errors", async () => {
    expect(normalizeDeviceCode(" kdrw-tplm ")).toBe("KDRWTPLM");
    expect(formatDeviceCode("kdrwtplm")).toBe("KDRW-TPLM");
    expect(formatDeviceCode("KDRW TPLM")).toBe("KDRW-TPLM");

    const request = { userCode: "KDRWTPLM", client: "uploader" };
    mocks.getDeviceAuthorization.mockResolvedValueOnce(request);
    await expect(fetchDeviceAuthorization(" kdrw-tplm ")).resolves.toEqual(
      request,
    );
    expect(mocks.getDeviceAuthorization).toHaveBeenCalledWith({
      userCode: "KDRWTPLM",
    });

    mocks.getDeviceAuthorization.mockRejectedValueOnce(
      new ApiError("Not Found", 404, "not-found"),
    );
    await expect(fetchDeviceAuthorization("kdrw-tplm")).resolves.toBeNull();

    mocks.getDeviceAuthorization.mockRejectedValueOnce(
      new ApiError("Server Error", 500, "unexpected"),
    );
    await expect(fetchDeviceAuthorization("kdrw-tplm")).rejects.toBeInstanceOf(
      ApiError,
    );
  });

  it("offers the Windows uploader only on non-touch Windows desktops", () => {
    const nav = (platform: string, uaPlatform?: string) =>
      ({
        platform,
        userAgentData:
          uaPlatform === undefined ? undefined : { platform: uaPlatform },
      }) as unknown as Navigator;

    expect(isWindowsDesktop(nav("", "Windows"), false)).toBe(true);
    expect(isWindowsDesktop(nav("Win32"), false)).toBe(true);
    expect(isWindowsDesktop(nav("MacIntel", "macOS"), false)).toBe(false);
    expect(isWindowsDesktop(nav("Linux x86_64"), false)).toBe(false);
    expect(isWindowsDesktop(nav("Win32", "Windows"), true)).toBe(false);
    expect(isWindowsDesktop(undefined, false)).toBe(false);
  });
});
