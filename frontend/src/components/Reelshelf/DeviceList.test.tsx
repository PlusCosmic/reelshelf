// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { deviceCopy } from "@/copy/device";
import { DeviceList } from "./DeviceList";

type Device = {
  id: string;
  name: string;
  createdAt: Date;
  lastUsedAt: Date;
  client: string;
};

const mocks = vi.hoisted(() => ({
  devices: {
    isLoading: false,
    isError: false,
    data: [] as Device[] | undefined,
  },
  remove: vi.fn(),
}));

vi.mock("@/hooks/devices.queries", () => ({
  useDevices: () => mocks.devices,
  useRemoveDevice: () => ({ mutate: mocks.remove, isPending: false }),
}));

afterEach(() => {
  cleanup();
  mocks.remove.mockReset();
  mocks.devices = { isLoading: false, isError: false, data: [] };
});

const now = new Date("2026-11-06T21:47:00Z");

describe("DeviceList", () => {
  it("lists uploader and monitor devices with their client labels, dates, and store link", () => {
    mocks.devices.data = [
      {
        id: "a",
        name: "Gaming PC",
        createdAt: new Date("2026-11-06T12:00:00Z"),
        lastUsedAt: new Date("2026-11-06T21:43:00Z"),
        client: "uploader",
      },
      {
        id: "b",
        name: "Studio Mac",
        createdAt: new Date("2026-10-02T12:00:00Z"),
        lastUsedAt: new Date("2026-10-12T12:00:00Z"),
        client: "monitor",
      },
    ];
    render(<DeviceList now={now} showUploaderLink />);

    expect(screen.getByText("Gaming PC")).toBeTruthy();
    expect(
      screen.getByText("Uploader · added 6 Nov 2026 · last used 4 minutes ago"),
    ).toBeTruthy();
    expect(screen.getByText("Studio Mac")).toBeTruthy();
    expect(
      screen.getByText("Monitor · added 2 Oct 2026 · last used 12 Oct 2026"),
    ).toBeTruthy();
    // Each Remove says which device it removes; what's written on it stays "Remove".
    expect(
      screen.getByRole("button", { name: "Remove Gaming PC" }).textContent,
    ).toBe("Remove");
    expect(
      screen.getByRole("button", { name: "Remove Studio Mac" }).textContent,
    ).toBe("Remove");
    expect(
      screen.getByRole("link", {
        name: "Get the Windows app from the Microsoft Store",
      }),
    ).toBeTruthy();
  });

  it("labels phones by their app, confirms signing them out, and can leave out the uploader link", () => {
    mocks.devices.data = [
      {
        id: "p",
        name: "Harry's iPhone",
        createdAt: new Date("2026-11-06T12:00:00Z"),
        lastUsedAt: new Date("2026-11-06T21:47:00Z"),
        client: "ios",
      },
      {
        id: "q",
        name: "Pixel 9",
        createdAt: new Date("2026-11-01T12:00:00Z"),
        lastUsedAt: new Date("2026-11-02T12:00:00Z"),
        client: "android",
      },
    ];
    render(<DeviceList now={now} showUploaderLink={false} />);

    expect(
      screen.getByText(
        "Reelshelf for iPhone · added 6 Nov 2026 · last used just now",
      ),
    ).toBeTruthy();
    expect(
      screen.getByText(
        "Reelshelf for Android · added 1 Nov 2026 · last used 2 Nov 2026",
      ),
    ).toBeTruthy();
    expect(
      screen.queryByRole("link", { name: deviceCopy.devices.storeLink }),
    ).toBeNull();

    fireEvent.click(
      screen.getByRole("button", { name: "Remove Harry's iPhone" }),
    );
    expect(
      screen.getByText("Remove Harry's iPhone? It's signed out at once."),
    ).toBeTruthy();
  });

  it("shows empty and error states while still offering the uploader link", () => {
    const emptyView = render(<DeviceList now={now} showUploaderLink />);
    expect(screen.getByText(deviceCopy.devices.empty)).toBeTruthy();
    expect(
      screen.getByRole("link", {
        name: deviceCopy.devices.storeLink,
      }),
    ).toBeTruthy();
    emptyView.unmount();

    mocks.devices = { isLoading: false, isError: true, data: undefined };
    render(<DeviceList now={now} showUploaderLink />);
    expect(screen.getByText(deviceCopy.devices.loadFailed)).toBeTruthy();
    expect(
      screen.getByRole("link", {
        name: deviceCopy.devices.storeLink,
      }),
    ).toBeTruthy();
  });

  it("confirms before removing a device and surfaces an error if removal fails", () => {
    mocks.devices.data = [
      {
        id: "a",
        name: "Gaming PC",
        createdAt: new Date("2026-11-06T12:00:00Z"),
        lastUsedAt: new Date("2026-11-06T21:43:00Z"),
        client: "uploader",
      },
    ];
    render(<DeviceList now={now} showUploaderLink />);

    fireEvent.click(screen.getByRole("button", { name: "Remove Gaming PC" }));
    expect(
      screen.getByText("Remove Gaming PC? It stops uploading at once."),
    ).toBeTruthy();
    expect(mocks.remove).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    expect(screen.queryByText(/It stops uploading at once/)).toBeNull();

    mocks.remove.mockImplementationOnce(
      (_id: string, options: { onError?: () => void }) => options.onError?.(),
    );
    fireEvent.click(screen.getByRole("button", { name: "Remove Gaming PC" }));
    fireEvent.click(screen.getByRole("button", { name: "Remove Gaming PC" }));
    expect(mocks.remove).toHaveBeenCalledWith("a", expect.anything());
    expect(
      screen.getByText(deviceCopy.devices.removeFailed("Gaming PC")),
    ).toBeTruthy();
  });
});
