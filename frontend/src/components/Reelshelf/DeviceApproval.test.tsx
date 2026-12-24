// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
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
  refetch: vi.fn(),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => (
    <a href={to}>{children}</a>
  ),
}));

vi.mock("@/hooks/devices.queries", () => ({
  useDeviceAuthorization: () => ({
    ...mocks.request,
    isFetching: false,
    refetch: mocks.refetch,
  }),
  useDecideDeviceAuthorization: () => ({
    mutate: mocks.decide,
    isPending: false,
    variables: undefined,
  }),
}));

afterEach(() => {
  cleanup();
  mocks.decide.mockReset();
  mocks.refetch.mockReset();
  mocks.request = { isLoading: false, isError: false, data: null };
});

/** Every level-one heading on the page, by name: there should only ever be one. */
function pageHeadings() {
  return screen
    .getAllByRole("heading", { level: 1 })
    .map((heading) => heading.textContent);
}

/** The way on from a code that led nowhere: back to the library. */
function libraryLink() {
  return screen
    .getByRole("link", { name: "Back to your library" })
    .getAttribute("href");
}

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

  it("says when a code matches no sign-in, and takes another code or goes back to the library", () => {
    const onCode = vi.fn();
    render(<DeviceApproval code="BBBB-BBBB" onCode={onCode} />);

    expect(screen.getByText(deviceCopy.approve.unknown)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Allow" })).toBeNull();
    expect(libraryLink()).toBe("/");

    fireEvent.change(
      screen.getByLabelText("Enter the code shown in the Reelshelf app"),
      { target: { value: "kdrw tplm" } },
    );
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    expect(onCode).toHaveBeenCalledWith("KDRW-TPLM");
  });

  it("offers to try again, or the library, when the sign-in doesn't load", () => {
    mocks.request = { isLoading: false, isError: true, data: null };
    render(<DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />);

    expect(screen.getByText(deviceCopy.approve.loadFailed)).toBeTruthy();
    expect(libraryLink()).toBe("/");
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(mocks.refetch).toHaveBeenCalledTimes(1);
  });

  it("has one level-one heading whatever it shows: the page's name, or the waiting sign-in's question", () => {
    const named = ["Sign in a device"];

    const form = render(<DeviceApproval code={undefined} onCode={vi.fn()} />);
    expect(pageHeadings()).toEqual(named);
    expect(screen.getByText("Devices")).toBeTruthy();
    form.unmount();

    mocks.request = { isLoading: true, isError: false, data: null };
    const loading = render(
      <DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />,
    );
    expect(pageHeadings()).toEqual(named);
    loading.unmount();

    mocks.request = { isLoading: false, isError: true, data: null };
    const failed = render(<DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />);
    expect(pageHeadings()).toEqual(named);
    failed.unmount();

    mocks.request = { isLoading: false, isError: false, data: null };
    const unknown = render(
      <DeviceApproval code="BBBB-BBBB" onCode={vi.fn()} />,
    );
    expect(pageHeadings()).toEqual(named);
    unknown.unmount();

    pending();
    mocks.decide.mockImplementation((_, options) => options.onSuccess());
    render(<DeviceApproval code="KDRW-TPLM" onCode={vi.fn()} />);
    expect(pageHeadings()).toEqual([
      'Let "Gaming PC" add clips to your library?',
    ]);
    fireEvent.click(screen.getByRole("button", { name: "Allow" }));
    expect(pageHeadings()).toEqual(named);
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
      expect(screen.getByRole("button", { name: "Continue" })).toBeTruthy();
      expect(libraryLink()).toBe("/");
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
