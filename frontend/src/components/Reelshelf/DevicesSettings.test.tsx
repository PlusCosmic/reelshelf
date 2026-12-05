// @vitest-environment jsdom
import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { deviceCopy } from "@/copy/device";
import { settingsCopy } from "@/copy/settings";
import type { FeatureFlagKey } from "@/shared/services/featureFlags";
import { DevicesSettings } from "./DevicesSettings";

const mocks = vi.hoisted(() => ({
  enabled: [] as string[],
}));

vi.mock("@/hooks/featureFlags.queries", () => ({
  useFeature: (key: FeatureFlagKey) => mocks.enabled.includes(key),
}));

vi.mock("@/hooks/devices.queries", () => ({
  useDevices: () => ({ isLoading: false, isError: false, data: [] }),
  useRemoveDevice: () => ({ mutate: vi.fn(), isPending: false }),
}));

afterEach(() => {
  cleanup();
  mocks.enabled = [];
});

const copy = settingsCopy.sections.devices;
const storeLink = () =>
  screen.queryByRole("link", { name: deviceCopy.devices.storeLink });

describe("DevicesSettings", () => {
  it("is hidden with neither the uploader nor the mobile app flag", () => {
    const { container } = render(<DevicesSettings />);
    expect(container.innerHTML).toBe("");
  });

  it("shows the uploader's devices and its Store link with desktop-uploader", () => {
    mocks.enabled = ["desktop-uploader"];
    render(<DevicesSettings />);
    expect(screen.getByRole("heading", { name: copy.title })).toBeTruthy();
    expect(screen.getByText(copy.copy(false))).toBeTruthy();
    expect(storeLink()).toBeTruthy();
  });

  it("shows phones without the Store link with mobile-app alone", () => {
    mocks.enabled = ["mobile-app"];
    render(<DevicesSettings />);
    expect(screen.getByRole("heading", { name: copy.title })).toBeTruthy();
    expect(screen.getByText(copy.copy(true))).toBeTruthy();
    expect(storeLink()).toBeNull();
  });

  it("offers the Store link beside phones when both flags are on", () => {
    mocks.enabled = ["desktop-uploader", "mobile-app"];
    render(<DevicesSettings />);
    expect(screen.getByText(copy.copy(true))).toBeTruthy();
    expect(storeLink()).toBeTruthy();
  });
});
