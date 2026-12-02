// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { deviceCopy } from "@/copy/device";
import { ApiError } from "@/shared/services/apiError";
import { DeviceApproval } from "./DeviceApproval";

type Decide = (
  variables: { code: string; decision: "allow" | "deny" },
  options: { onSuccess: () => void; onError: (error: unknown) => void },
) => void;

const mocks = vi.hoisted(() => ({
  request: {
    isLoading: false,
    isError: false,
    data: null as {
      deviceName: string;
      expiresAt: Date;
      client: string;
    } | null,
  },
  decide: vi.fn<Decide>(),
}));

vi.mock("@/hooks/devices.queries", () => ({
  useDeviceAuthorization: () => mocks.request,
  useDecideDeviceAuthorization: () => ({
    mutate: mocks.decide,
    isPending: false,
    variables: undefined,
  }),
}));

afterEach(() => {
  cleanup();
  mocks.decide.mockReset();
  mocks.request = { isLoading: false, isError: false, data: null };
});

function pending(client = "uploader", deviceName = "Gaming PC") {
  mocks.request = {
    isLoading: false,
    isError: false,
    data: { deviceName, expiresAt: new Date(), client },
  };
}

describe("DeviceApproval", () => {
  it("shows waiting sign-in details tailored for Windows uploader and Mac monitor apps", () => {
    pending("uploader", "Gaming PC");
    const first = render(<DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />);

    expect(screen.getByText("Sign in a device")).toBeTruthy();
    expect(screen.getByText("Reelshelf uploader for Windows")).toBeTruthy();
    expect(
      screen.getByRole("heading", {
        name: 'Let "Gaming PC" add clips to your library?',
      }),
    ).toBeTruthy();
    expect(screen.getByText("KDRW-TPLM")).toBeTruthy();
    expect(screen.getByText(/Check this matches the code/)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Allow" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Don't allow" })).toBeTruthy();
    first.unmount();

    pending("monitor", "Studio Mac");
    render(<DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />);
    expect(screen.getByText("Reelshelf Monitor for Mac")).toBeTruthy();
    expect(
      screen.getByRole("heading", {
        name: 'Let "Studio Mac" see Reelshelf\'s admin pages?',
      }),
    ).toBeTruthy();
    expect(screen.getByText(/While your account is an Admin/)).toBeTruthy();
    expect(screen.queryByText(/add clips to your library/)).toBeNull();
  });

  it("says when a code matches no sign-in", () => {
    render(<DeviceApproval code="BBBB-BBBB" onCode={vi.fn()} />);

    expect(screen.getByText(deviceCopy.approve.unknown)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Allow" })).toBeNull();
  });

  it("signs the device in on Allow and turns it away on Don't allow", () => {
    pending();
    mocks.decide.mockImplementation((_, options) => options.onSuccess());
    const allowView = render(
      <DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />,
    );
    fireEvent.click(screen.getByRole("button", { name: "Allow" }));
    expect(mocks.decide).toHaveBeenCalledWith(
      { code: "KDRW-TPLM", decision: "allow" },
      expect.anything(),
    );
    expect(
      screen.getByText("Gaming PC is signed in. You can close this tab."),
    ).toBeTruthy();
    allowView.unmount();

    mocks.decide.mockClear();
    render(<DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "Don't allow" }));
    expect(mocks.decide).toHaveBeenCalledWith(
      { code: "KDRW-TPLM", decision: "deny" },
      expect.anything(),
    );
    expect(
      screen.getByText("Gaming PC wasn't signed in. Nothing changed."),
    ).toBeTruthy();
  });

  it("treats 404/409 decision errors as unknown and keeps actions retryable on 500 errors", () => {
    for (const status of [404, 409]) {
      pending();
      mocks.decide.mockImplementationOnce((_, options) =>
        options.onError(new ApiError("Gone", status, "conflict")),
      );
      const view = render(<DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />);
      fireEvent.click(screen.getByRole("button", { name: "Allow" }));
      expect(screen.getByText(deviceCopy.approve.unknown)).toBeTruthy();
      expect(screen.queryByRole("button", { name: "Allow" })).toBeNull();
      view.unmount();
    }

    pending();
    mocks.decide.mockImplementationOnce((_, options) =>
      options.onError(new ApiError("Server error", 500, "unexpected")),
    );
    render(<DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "Allow" }));
    expect(screen.getByText(deviceCopy.approve.failed)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Allow" })).toBeTruthy();
  });

  it("asks for the code when the address has none and formats it on submit", () => {
    const onCode = vi.fn();
    render(<DeviceApproval code={undefined} onCode={onCode} />);

    fireEvent.change(
      screen.getByLabelText("Enter the code shown in the Reelshelf app"),
      { target: { value: "kdrwtplm" } },
    );
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));

    expect(onCode).toHaveBeenCalledWith("KDRW-TPLM");
  });
});
