import { describe, expect, it } from "vitest";
import {
  clipListSearchFor,
  librarySearchOf,
  listFiltersFor,
  readClipListSearch,
  readLibrarySearch,
} from "./libraryList";

describe("libraryList", () => {
  it("reads library and clip-list URL params while dropping empty or unknown values", () => {
    expect(
      readLibrarySearch({ q: "clutch", tag: "", legend: 3, page: "2" }),
    ).toEqual({ q: "clutch" });
    expect(readLibrarySearch({})).toEqual({});

    expect(
      readClipListSearch({ legend: "Wraith", from: "library", sort: "true" }),
    ).toEqual({ legend: "Wraith", from: "library", sort: true });
    expect(readClipListSearch({ from: "elsewhere", sort: "no" })).toEqual({});
  });

  it("round-trips list context and scopes neighbour filters to either one book or the full library", () => {
    const inBook = clipListSearchFor({ tag: "whiff" }, true);
    expect(inBook).toEqual({ tag: "whiff" });
    const everyGame = clipListSearchFor({ q: "ace" }, false);
    expect(everyGame).toEqual({ q: "ace", from: "library" });
    expect(librarySearchOf({ ...everyGame, sort: true })).toEqual({ q: "ace" });

    expect(listFiltersFor({ tag: "ace" }, "apex")).toEqual({
      categoryId: "apex",
      search: undefined,
      tag: "ace",
      legend: null,
    });
    expect(listFiltersFor({ from: "library" }, "apex").categoryId).toBeNull();
  });
});
