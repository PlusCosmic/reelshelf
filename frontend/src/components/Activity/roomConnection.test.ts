import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  createRoomConnectionDriver,
  initialRoomConnectionState,
  refreshDelayMs,
  refreshLeadMs,
  startRetryDelaysMs,
  transitionRoomConnection,
  type RoomConnectionEvent,
  type RoomConnectionState,
} from "./roomConnection";

const minute = 60_000;

function run(
  events: RoomConnectionEvent["type"][],
  from: RoomConnectionState = initialRoomConnectionState,
): RoomConnectionState {
  return events.reduce(
    (state, type) =>
      transitionRoomConnection(state, { type } as RoomConnectionEvent),
    from,
  );
}

describe("transitionRoomConnection", () => {
  it("handles connecting, retry/failure, reconnect, and restart on close", () => {
    expect(run(["started"])).toEqual({ kind: "connected" });
    expect(run(["started", "lost"])).toEqual({ kind: "reconnecting" });
    expect(run(["started", "lost", "reconnected"])).toEqual({
      kind: "connected",
    });

    expect(run(["startFailed"])).toEqual({ kind: "connecting", attempt: 1 });
    const failures = startRetryDelaysMs.map(() => "startFailed" as const);
    expect(run(failures.slice(0, -1))).toEqual({
      kind: "connecting",
      attempt: startRetryDelaysMs.length - 1,
    });
    expect(run(failures)).toEqual({ kind: "failed" });
    expect(run([...failures, "retry"])).toEqual(initialRoomConnectionState);

    expect(run(["started", "closed"])).toEqual(initialRoomConnectionState);
    expect(run(["started", "lost", "closed"])).toEqual(
      initialRoomConnectionState,
    );
  });

  it("ignores invalid events for a state and stays expired from any state once tokenExpired", () => {
    const connecting = initialRoomConnectionState;
    expect(transitionRoomConnection(connecting, { type: "closed" })).toBe(
      connecting,
    );
    expect(transitionRoomConnection(connecting, { type: "retry" })).toBe(
      connecting,
    );
    const failed: RoomConnectionState = { kind: "failed" };
    expect(transitionRoomConnection(failed, { type: "started" })).toBe(failed);

    for (const from of [
      initialRoomConnectionState,
      { kind: "connected" },
      { kind: "reconnecting" },
      { kind: "failed" },
    ] as RoomConnectionState[]) {
      expect(
        run(
          ["tokenExpired", "started", "reconnected", "retry", "closed"],
          from,
        ),
      ).toEqual({ kind: "expired" });
    }
  });
});

describe("refreshDelayMs", () => {
  it("renews ahead of expiry and clamps short or zero remaining times", () => {
    expect(refreshDelayMs(60 * minute)).toBe(60 * minute - refreshLeadMs);
    expect(refreshDelayMs(refreshLeadMs)).toBe(10_000);
    expect(refreshDelayMs(4_000)).toBe(2_000);
    expect(refreshDelayMs(0)).toBe(0);
    expect(refreshDelayMs(-500)).toBe(0);
  });
});

describe("createRoomConnectionDriver", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2026-11-04T12:00:00Z"));
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  function setup(
    overrides: {
      start?: () => Promise<void>;
      refreshToken?: () => Promise<Date>;
      expiresInMs?: number;
    } = {},
  ) {
    const states: RoomConnectionState["kind"][] = [];
    const start = vi.fn(overrides.start ?? (() => Promise.resolve()));
    const stop = vi.fn(() => Promise.resolve());
    const refreshToken = vi.fn(
      overrides.refreshToken ??
        (() => Promise.resolve(new Date(Date.now() + 60 * minute))),
    );
    const driver = createRoomConnectionDriver({
      start,
      stop,
      refreshToken,
      expiresAt: new Date(Date.now() + (overrides.expiresInMs ?? 60 * minute)),
      onChange: (state) => states.push(state.kind),
    });
    return { driver, start, stop, refreshToken, states };
  }

  it("connects immediately and restarts when an established connection closes", async () => {
    const { driver, start, states } = setup();
    driver.begin();
    await vi.advanceTimersByTimeAsync(0);
    expect(start).toHaveBeenCalledTimes(1);
    expect(states).toEqual(["connected"]);

    driver.dispatch({ type: "closed" });
    await vi.advanceTimersByTimeAsync(0);
    expect(start).toHaveBeenCalledTimes(2);
    expect(states).toEqual(["connected", "connecting", "connected"]);
    driver.dispose();
  });

  it("retries a failed first connection with backoff, then fails until retried", async () => {
    const { driver, start, states } = setup({
      start: () => Promise.reject(new Error("down")),
    });
    driver.begin();
    await vi.advanceTimersByTimeAsync(0);
    expect(start).toHaveBeenCalledTimes(1);

    await vi.advanceTimersByTimeAsync(startRetryDelaysMs[1] - 1);
    expect(start).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(1);
    expect(start).toHaveBeenCalledTimes(2);

    await vi.advanceTimersByTimeAsync(startRetryDelaysMs[2]);
    expect(start).toHaveBeenCalledTimes(3);
    await vi.advanceTimersByTimeAsync(startRetryDelaysMs[3]);
    expect(start).toHaveBeenCalledTimes(4);
    expect(states.at(-1)).toBe("failed");

    await vi.advanceTimersByTimeAsync(5 * minute);
    expect(start).toHaveBeenCalledTimes(4);

    start.mockImplementation(() => Promise.resolve());
    driver.dispatch({ type: "retry" });
    await vi.advanceTimersByTimeAsync(0);
    expect(start).toHaveBeenCalledTimes(5);
    expect(states.at(-1)).toBe("connected");
    driver.dispose();
  });

  it("renews the token ahead of expiry and retries transient renewal failures", async () => {
    let attempts = 0;
    const { driver, refreshToken, states } = setup({
      refreshToken: () => {
        attempts += 1;
        if (attempts <= 2) return Promise.reject(new Error("blip"));
        return Promise.resolve(new Date(Date.now() + 60 * minute));
      },
    });
    driver.begin();

    await vi.advanceTimersByTimeAsync(60 * minute - refreshLeadMs - 1);
    expect(refreshToken).not.toHaveBeenCalled();

    // Attempt 1 fails, retries every 15s, attempt 3 succeeds and schedules next renewal.
    await vi.advanceTimersByTimeAsync(1);
    expect(refreshToken).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(15_000);
    expect(refreshToken).toHaveBeenCalledTimes(2);
    await vi.advanceTimersByTimeAsync(15_000);
    expect(refreshToken).toHaveBeenCalledTimes(3);
    expect(states).toEqual(["connected"]);

    await vi.advanceTimersByTimeAsync(60 * minute - refreshLeadMs);
    expect(refreshToken).toHaveBeenCalledTimes(4);
    driver.dispose();
  });

  it("expires immediately when already expired or stops at expiry when renewals keep failing", async () => {
    const alreadyExpired = setup({ expiresInMs: -1 });
    alreadyExpired.driver.begin();
    await vi.advanceTimersByTimeAsync(0);
    expect(alreadyExpired.refreshToken).not.toHaveBeenCalled();
    expect(alreadyExpired.states.at(-1)).toBe("expired");
    alreadyExpired.driver.dispose();

    const { driver, refreshToken, stop, start, states } = setup({
      refreshToken: () => Promise.reject(new Error("down")),
    });
    driver.begin();
    await vi.advanceTimersByTimeAsync(60 * minute - 1);
    expect(states).toEqual(["connected"]);
    const tries = refreshToken.mock.calls.length;
    expect(tries).toBe(1 + Math.floor((refreshLeadMs - 1) / 15_000));

    await vi.advanceTimersByTimeAsync(1);
    expect(states).toEqual(["connected", "expired"]);
    expect(stop).toHaveBeenCalledTimes(1);

    driver.dispatch({ type: "closed" });
    await vi.advanceTimersByTimeAsync(60 * minute);
    expect(refreshToken).toHaveBeenCalledTimes(tries);
    expect(start).toHaveBeenCalledTimes(1);
    expect(states).toEqual(["connected", "expired"]);
    driver.dispose();
  });

  it("ignores in-flight start/refresh after dispose or expiry and cancels startTimer when expiring while connecting", async () => {
    // Case 1: in-flight start() and refreshToken() settle after dispose() -> no state updates or extra timers.
    let resolveStart!: () => void;
    let rejectRefresh!: (error: Error) => void;
    const disposedRun = setup({
      start: () => new Promise<void>((resolve) => (resolveStart = resolve)),
      refreshToken: () =>
        new Promise<Date>((_resolve, reject) => (rejectRefresh = reject)),
      expiresInMs: 1000,
    });
    disposedRun.driver.begin();
    await vi.advanceTimersByTimeAsync(500);
    expect(disposedRun.start).toHaveBeenCalledTimes(1);
    expect(disposedRun.refreshToken).toHaveBeenCalledTimes(1);

    disposedRun.driver.dispose();
    resolveStart();
    rejectRefresh(new Error("late"));
    await vi.advanceTimersByTimeAsync(2 * 60 * minute);
    expect(disposedRun.states).toEqual([]);
    expect(disposedRun.start).toHaveBeenCalledTimes(1);
    expect(disposedRun.refreshToken).toHaveBeenCalledTimes(1);

    // Case 2: token expires during connecting backoff -> cancels pending startTimer and ignores late refresh resolve.
    let resolveLateRefresh!: (date: Date) => void;
    const expiringRun = setup({
      start: () => Promise.reject(new Error("down")),
      refreshToken: () =>
        new Promise<Date>((resolve) => (resolveLateRefresh = resolve)),
      expiresInMs: 1_000,
    });
    expiringRun.driver.begin();
    // Initial start fails at t=0 -> schedules attempt 1 retry at t=2000ms.
    await vi.advanceTimersByTimeAsync(0);
    expect(expiringRun.start).toHaveBeenCalledTimes(1);
    expect(expiringRun.states).toEqual(["connecting"]);

    // Token refresh starts at t=500ms; before it finishes, tokenExpired arrives -> cancels startTimer at t=2000ms.
    await vi.advanceTimersByTimeAsync(500);
    expiringRun.driver.dispatch({ type: "tokenExpired" });
    expect(expiringRun.states).toEqual(["connecting", "expired"]);
    expect(expiringRun.stop).toHaveBeenCalledTimes(1);

    // Late refresh resolves after expiry, and clock advances past the cancelled retry timer.
    resolveLateRefresh(new Date(Date.now() + 60 * minute));
    await vi.advanceTimersByTimeAsync(60 * minute);
    expect(expiringRun.start).toHaveBeenCalledTimes(1);
    expect(expiringRun.refreshToken).toHaveBeenCalledTimes(1);
    expect(expiringRun.states).toEqual(["connecting", "expired"]);
    expiringRun.driver.dispose();
  });
});
