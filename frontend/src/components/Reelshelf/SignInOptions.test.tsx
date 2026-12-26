// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  confirmPendingProvider,
  lastProviderStorageKey,
  readLastProvider,
  rememberLastProvider,
} from "@/shared/services/auth";
import { SignInOptions } from "./SignInOptions";

const mocks = vi.hoisted(() => ({ startLogin: vi.fn() }));

vi.mock("@/shared/services/auth", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/shared/services/auth")>()),
  startLogin: mocks.startLogin,
}));

const returnUrl = "https://reelshelf.example/sign-in";
const allProviders = ["discord", "twitch", "google", "apple"] as const;

afterEach(() => {
  cleanup();
  mocks.startLogin.mockReset();
  window.localStorage.clear();
  window.sessionStorage.clear();
  vi.restoreAllMocks();
});

describe("SignInOptions", () => {
  it("offers every provider as a full-width button when it has no last provider, Apple last", () => {
    render(<SignInOptions returnUrl={returnUrl} providers={allProviders} />);

    expect(screen.getByText("Sign in")).toBeTruthy();
    expect(screen.queryByText("Welcome back")).toBeNull();
    expect(screen.queryByText("Last used")).toBeNull();
    expect(
      screen.getAllByRole("button").map((button) => button.textContent),
    ).toEqual([
      "Continue with Discord",
      "Continue with Twitch",
      "Continue with Google",
      "Continue with Apple",
    ]);

    fireEvent.click(
      screen.getByRole("button", { name: "Continue with Apple" }),
    );
    expect(mocks.startLogin).toHaveBeenCalledWith("apple", returnUrl);
  });

  it("welcomes a returning visitor with their last provider first and the others as labelled logos", () => {
    window.localStorage.setItem(lastProviderStorageKey, "google");
    render(<SignInOptions returnUrl={returnUrl} providers={allProviders} />);

    expect(screen.getByText("Welcome back")).toBeTruthy();
    const last = screen.getByRole("button", { name: /Continue with Google/ });
    expect(last.textContent).toBe("Continue with GoogleLast used");
    expect(screen.getByText("or use another account")).toBeTruthy();

    const others = screen
      .getAllByRole("button")
      .filter((button) => button !== last);
    expect(others.map((button) => button.getAttribute("aria-label"))).toEqual([
      "Continue with Discord",
      "Continue with Twitch",
      "Continue with Apple",
    ]);
    for (const button of others) {
      expect(button.getAttribute("title")).toBe(
        button.getAttribute("aria-label"),
      );
      expect(button.textContent).toBe("");
    }

    fireEvent.click(
      screen.getByRole("button", { name: "Continue with Apple" }),
    );
    expect(mocks.startLogin).toHaveBeenCalledWith("apple", returnUrl);
    fireEvent.click(last);
    expect(mocks.startLogin).toHaveBeenLastCalledWith("google", returnUrl);
  });

  it("keeps the last provider's name and badge in one label beside its logo, so the badge can drop under the name", () => {
    window.localStorage.setItem(lastProviderStorageKey, "discord");
    render(<SignInOptions returnUrl={returnUrl} />);

    const last = screen.getByRole("button", { name: /Continue with Discord/ });
    const [logo, label, ...rest] = Array.from(last.children);
    expect(rest).toEqual([]);
    expect(logo?.tagName.toLowerCase()).toBe("svg");
    expect(label?.className).toBe("rs-signin-provider-label");
    expect(
      Array.from(label?.children ?? []).map((part) => [
        part.className,
        part.textContent,
      ]),
    ).toEqual([
      ["rs-signin-provider-text", "Continue with Discord"],
      ["rs-signin-last-used", "Last used"],
    ]);
  });

  it("treats an unknown stored provider as none", () => {
    window.localStorage.setItem(lastProviderStorageKey, "myspace");
    render(<SignInOptions returnUrl={returnUrl} providers={allProviders} />);

    expect(screen.getByText("Sign in")).toBeTruthy();
    expect(screen.getAllByRole("button")).toHaveLength(4);
  });

  it("hides Apple by default and offers every provider equally if Apple was last used", () => {
    window.localStorage.setItem(lastProviderStorageKey, "apple");
    render(<SignInOptions returnUrl={returnUrl} />);

    expect(screen.getByText("Sign in")).toBeTruthy();
    expect(
      screen.getAllByRole("button").map((button) => button.textContent),
    ).toEqual([
      "Continue with Discord",
      "Continue with Twitch",
      "Continue with Google",
    ]);
  });

  it("shows the remaining two providers as logos when Apple is hidden for a returning visitor", () => {
    window.localStorage.setItem(lastProviderStorageKey, "google");
    render(<SignInOptions returnUrl={returnUrl} />);

    const last = screen.getByRole("button", { name: /Continue with Google/ });
    const others = screen
      .getAllByRole("button")
      .filter((button) => button !== last);
    expect(others.map((button) => button.getAttribute("aria-label"))).toEqual([
      "Continue with Discord",
      "Continue with Twitch",
    ]);
  });
});

describe("last provider storage", () => {
  it("round-trips known providers and ignores anything else", () => {
    expect(readLastProvider()).toBeNull();
    rememberLastProvider("apple");
    expect(window.localStorage.getItem(lastProviderStorageKey)).toBe("apple");
    expect(readLastProvider()).toBe("apple");
    window.localStorage.setItem(lastProviderStorageKey, "");
    expect(readLastProvider()).toBeNull();
  });

  it("remembers a provider only once its sign-in has worked", async () => {
    const { startLogin } = await vi.importActual<
      typeof import("@/shared/services/auth")
    >("@/shared/services/auth");
    // jsdom can't leave the page; it reports the attempt instead.
    vi.spyOn(console, "error").mockImplementation(() => {});

    rememberLastProvider("google");
    startLogin("discord", returnUrl);
    expect(readLastProvider()).toBe("google");

    confirmPendingProvider();
    expect(readLastProvider()).toBe("discord");

    // Nothing is left over for a later visit to confirm.
    rememberLastProvider("google");
    confirmPendingProvider();
    expect(readLastProvider()).toBe("google");
  });
});
