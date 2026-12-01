import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "./apiError";
import { fetchMe } from "./user";

const mocks = vi.hoisted(() => ({ getMe: vi.fn() }));

vi.mock("./apiClients", () => ({
  createUserApi: () => ({ getMe: mocks.getMe }),
}));

afterEach(() => {
  vi.clearAllMocks();
});

describe("fetchMe", () => {
  it("returns null on 401 and rethrows non-auth API or network errors", async () => {
    mocks.getMe.mockRejectedValueOnce(
      new ApiError("Unauthorized", 401, "auth"),
    );
    await expect(fetchMe()).resolves.toBeNull();

    mocks.getMe.mockRejectedValueOnce(
      new ApiError("Bad Gateway", 502, "unexpected"),
    );
    await expect(fetchMe()).rejects.toBeInstanceOf(ApiError);

    mocks.getMe.mockRejectedValueOnce(new TypeError("Failed to fetch"));
    await expect(fetchMe()).rejects.toBeInstanceOf(TypeError);
  });

  it("maps the signed-in account and falls back to stacks for an unknown colorScheme", async () => {
    const base = {
      id: "u1",
      username: "ash",
      globalName: null,
      avatar: null,
      email: "ash@example.com",
      needsOnboarding: false,
      needsUsername: false,
      canSetUsername: false,
      isAdmin: false,
    };

    mocks.getMe.mockResolvedValueOnce({ ...base, colorScheme: "walnut" });
    await expect(fetchMe()).resolves.toMatchObject({
      id: "u1",
      colorScheme: "walnut",
    });

    mocks.getMe.mockResolvedValueOnce({ ...base, colorScheme: "retired" });
    await expect(fetchMe()).resolves.toMatchObject({ colorScheme: "stacks" });
  });
});
