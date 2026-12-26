import { describe, expect, it } from "vitest";
import { safeNextPath } from "./nextPath";

describe("safeNextPath", () => {
  it("keeps a path on this site", () => {
    expect(safeNextPath("/device?code=KDRW-TPLM")).toBe(
      "/device?code=KDRW-TPLM",
    );
  });

  it.each(["https://evil.example", "//evil.example", "/\\evil.example", "", 1])(
    "refuses %s",
    (next) => {
      expect(safeNextPath(next)).toBeUndefined();
    },
  );
});
