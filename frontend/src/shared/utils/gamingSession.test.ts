import { describe, expect, it } from "vitest";
import { gamingSessionBounds, gamingSessionDate } from "./gamingSession";

describe("gaming sessions", () => {
  it("uses a 5am day boundary so pre-5am moments belong to the previous evening's 5am-to-5am session", () => {
    expect(gamingSessionDate(new Date(2026, 0, 11, 2, 30))).toBe("2026-01-10");
    expect(gamingSessionDate(new Date(2026, 0, 11, 4, 59))).toBe("2026-01-10");
    expect(gamingSessionDate(new Date(2026, 0, 11, 5, 0))).toBe("2026-01-11");

    const lateNight = gamingSessionBounds(new Date(2026, 0, 11, 4, 59));
    expect(lateNight.day).toEqual(new Date(2026, 0, 10));
    expect(lateNight.start).toEqual(new Date(2026, 0, 10, 5));
    expect(lateNight.end).toEqual(new Date(2026, 0, 11, 5));

    const evening = gamingSessionBounds(new Date(2026, 0, 10, 21, 50));
    expect(evening.start).toEqual(new Date(2026, 0, 10, 5));
    expect(evening.end).toEqual(new Date(2026, 0, 11, 5));
  });
});
