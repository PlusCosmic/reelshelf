import { describe, expect, it } from "vitest";
import {
  bulkUploadInputsFromDataTransfer,
  dataTransferHasFiles,
} from "./bulkUploadDrop";

describe("bulkUploadDrop", () => {
  it("walks nested directories across multi-batch readEntries and falls back to dataTransfer.files", async () => {
    const first = new File(["a"], "a.mp4", { type: "video/mp4" });
    const second = new File(["b"], "b.mp4", { type: "video/mp4" });
    const nested = new File(["c"], "c.mp4", { type: "video/mp4" });

    // Multi-batch reader mimics Chromium's 100-entry readEntries pagination.
    const rootDir = directory("Apex Legends", [
      [fileEntry("/Apex Legends/a.mp4", first)],
      [
        fileEntry("/Apex Legends/b.mp4", second),
        directory("session", [
          [fileEntry("/Apex Legends/session/c.mp4", nested)],
        ]),
      ],
    ]);

    const directoryTransfer = {
      files: [] as unknown as FileList,
      items: [{ kind: "file", webkitGetAsEntry: () => rootDir }],
    } as unknown as DataTransfer;

    await expect(
      bulkUploadInputsFromDataTransfer(directoryTransfer),
    ).resolves.toEqual([
      { file: first, sourcePath: "Apex Legends/a.mp4" },
      { file: second, sourcePath: "Apex Legends/b.mp4" },
      { file: nested, sourcePath: "Apex Legends/session/c.mp4" },
    ]);

    // Fallback when webkitGetAsEntry is absent or returns null.
    const fallbackTransfer = {
      files: [first] as unknown as FileList,
      items: [{ kind: "file", webkitGetAsEntry: () => null }],
    } as unknown as DataTransfer;

    await expect(
      bulkUploadInputsFromDataTransfer(fallbackTransfer),
    ).resolves.toEqual([first]);
  });

  it("detects whether a DataTransfer carries files via types or items", () => {
    expect(
      dataTransferHasFiles({
        types: ["Files"],
        items: [],
      } as unknown as DataTransfer),
    ).toBe(true);
    expect(
      dataTransferHasFiles({
        types: [],
        items: [{ kind: "file" }],
      } as unknown as DataTransfer),
    ).toBe(true);
    expect(
      dataTransferHasFiles({
        types: ["text/plain"],
        items: [{ kind: "string" }],
      } as unknown as DataTransfer),
    ).toBe(false);
  });
});

type FakeFileEntry = {
  fullPath: string;
  isDirectory: false;
  isFile: true;
  name: string;
  file: (resolve: (file: File) => void) => void;
};

type FakeDirectoryEntry = {
  fullPath: string;
  isDirectory: true;
  isFile: false;
  name: string;
  createReader: () => {
    readEntries: (resolve: (entries: FakeEntry[]) => void) => void;
  };
};

type FakeEntry = FakeFileEntry | FakeDirectoryEntry;

function fileEntry(fullPath: string, file: File): FakeFileEntry {
  return {
    fullPath,
    isDirectory: false,
    isFile: true,
    name: file.name,
    file: (resolve) => resolve(file),
  };
}

function directory(name: string, batches: FakeEntry[][]): FakeDirectoryEntry {
  let index = 0;

  return {
    fullPath: `/${name}`,
    isDirectory: true,
    isFile: false,
    name,
    createReader: () => ({
      readEntries: (resolve) => {
        resolve(batches[index++] ?? []);
      },
    }),
  };
}
