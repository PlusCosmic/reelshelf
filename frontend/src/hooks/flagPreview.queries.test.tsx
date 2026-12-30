// @vitest-environment jsdom
import {
  QueryClient,
  QueryClientProvider,
  focusManager,
} from "@tanstack/react-query";
import { act, cleanup, renderHook, waitFor } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  currentUserQueryKey,
  useAuthProviders,
  useLogout,
} from "./auth.queries";
import { useFeatures } from "./featureFlags.queries";
import {
  useClearFlagPreview,
  useFlagPreview,
  useSetFlagPreview,
} from "./flagPreview.queries";
import { useLandingShelf } from "./landingShelf.queries";

const api = vi.hoisted(() => ({
  getMyFeatures: vi.fn(),
  getAuthProviders: vi.fn(),
  getLandingShelf: vi.fn(),
  getFlagPreview: vi.fn(),
  setFlagPreview: vi.fn(),
  clearFlagPreview: vi.fn(),
}));

vi.mock("@/shared/services/apiClients", () => ({
  createUserApi: () => api,
  createAuthApi: () => api,
  createLandingShelfApi: () => api,
  createFlagPreviewApi: () => api,
}));

const reads = [
  api.getMyFeatures,
  api.getAuthProviders,
  api.getLandingShelf,
  api.getFlagPreview,
];

/** The app's own defaults (main.tsx), under which nothing is asked again on returning to the tab. */
function start() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: 1, refetchOnWindowFocus: false } },
  });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  const { result } = renderHook(
    () => ({
      features: useFeatures(),
      providers: useAuthProviders(),
      shelf: useLandingShelf(),
      preview: useFlagPreview(),
      set: useSetFlagPreview(),
      clear: useClearFlagPreview(),
      logout: useLogout(),
    }),
    { wrapper },
  );
  return { queryClient, result };
}

const askedEach = (times: number) =>
  waitFor(() => {
    for (const read of reads) expect(read).toHaveBeenCalledTimes(times);
  });

beforeEach(() => {
  api.getMyFeatures.mockResolvedValue({ enabled: ["clip-search"] });
  api.getAuthProviders.mockResolvedValue({ providers: ["discord"] });
  api.getLandingShelf.mockResolvedValue({ games: [], refreshedPage: false });
  api.getFlagPreview.mockResolvedValue({
    active: true,
    device: "laptop",
    overrides: {},
    expiresAt: null,
  });
  api.setFlagPreview.mockResolvedValue({ active: true });
  api.clearFlagPreview.mockResolvedValue(undefined);
});

afterEach(() => {
  cleanup();
  focusManager.setFocused(undefined);
  vi.unstubAllGlobals();
  vi.clearAllMocks();
});

describe("flags and what follows them", () => {
  it("are asked for again on returning to the tab, however fresh", async () => {
    start();
    await askedEach(1);

    act(() => focusManager.setFocused(false));
    act(() => focusManager.setFocused(true));

    await askedEach(2);
  });

  it("are asked for again once a preview is set or cleared", async () => {
    const { result } = start();
    await askedEach(1);

    await act(() =>
      result.current.set.mutateAsync({
        overrides: { "landing-refresh": true },
        device: "  ",
      }),
    );
    expect(api.setFlagPreview).toHaveBeenCalledWith({
      setFlagPreviewRequest: {
        overrides: { "landing-refresh": true },
        device: null,
      },
    });
    await askedEach(2);

    await act(() => result.current.clear.mutateAsync());
    await askedEach(3);
  });

  it("asks for the landing shelf past the browser's cache, which can't tell a preview's answer apart", async () => {
    start();
    await askedEach(1);
    expect(api.getLandingShelf).toHaveBeenCalledWith({ cache: "no-store" });
  });
});

describe("signing out", () => {
  it("keeps the browser's preview on screen while dropping what the account owned", async () => {
    vi.stubGlobal("fetch", vi.fn().mockResolvedValue({ ok: true }));
    const { queryClient, result } = start();
    await askedEach(1);
    queryClient.setQueryData(currentUserQueryKey, { id: "account-1" });

    await act(() => result.current.logout.mutateAsync());

    expect(queryClient.getQueryData(currentUserQueryKey)).toBeNull();
    expect(result.current.preview.data?.active).toBe(true);
    expect(api.getFlagPreview).toHaveBeenCalledTimes(1);
  });
});
