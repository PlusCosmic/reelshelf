import { readdirSync, readFileSync } from "node:fs";
import { basename, extname, resolve } from "node:path";
import { renderToStaticMarkup } from "react-dom/server";
import ts from "typescript";
import { afterEach, describe, expect, it, vi } from "vitest";
import { addGameCopy } from "./addGame";
import { binCopy } from "./bin";
import { clipCopy } from "./clip";
import { commonCopy } from "./common";
import { libraryCopy } from "./library";
import { plural } from "./plural";

const copyDir = resolve(__dirname);
const utilityModules = new Set(["planLimits.ts", "plural.ts"]);

function listCopySourceFiles(): string[] {
  return readdirSync(copyDir)
    .filter(
      (name) =>
        /\.(ts|tsx)$/.test(name) &&
        !name.endsWith(".test.ts") &&
        !name.endsWith(".test.tsx"),
    )
    .sort();
}

/** Collects user-facing string/template/JSX text literals from a copy module, skipping import specifiers. */
function collectCopyStrings(
  fileName: string,
): Array<{ line: number; text: string }> {
  const fullPath = resolve(copyDir, fileName);
  const content = readFileSync(fullPath, "utf8");
  const scriptKind = fileName.endsWith(".tsx")
    ? ts.ScriptKind.TSX
    : ts.ScriptKind.TS;
  const sourceFile = ts.createSourceFile(
    fileName,
    content,
    ts.ScriptTarget.Latest,
    true,
    scriptKind,
  );
  const results: Array<{ line: number; text: string }> = [];

  function visit(node: ts.Node) {
    if (ts.isImportDeclaration(node) || ts.isExportDeclaration(node)) {
      return;
    }

    if (
      ts.isStringLiteral(node) ||
      ts.isNoSubstitutionTemplateLiteral(node) ||
      ts.isTemplateHead(node) ||
      ts.isTemplateMiddle(node) ||
      ts.isTemplateTail(node) ||
      ts.isJsxText(node)
    ) {
      const parent = node.parent;
      // Skip object property names like { "foo": ... } and technical attributes like href/className/id/type.
      if (ts.isPropertyAssignment(parent) && parent.name === node) {
        return;
      }
      if (ts.isJsxAttribute(parent) && parent.initializer === node) {
        const attrName = parent.name.getText(sourceFile);
        if (
          [
            "href",
            "className",
            "id",
            "rel",
            "target",
            "type",
            "role",
            "name",
          ].includes(attrName)
        ) {
          return;
        }
      }
      const text = node.text;
      if (text.trim().length > 0) {
        const { line } = sourceFile.getLineAndCharacterOfPosition(
          node.getStart(sourceFile),
        );
        results.push({ line: line + 1, text });
      }
    }

    ts.forEachChild(node, visit);
  }

  visit(sourceFile);
  return results;
}

describe("frontend/src/copy conventions and house style", () => {
  const files = listCopySourceFiles();

  it("has no index barrel file so each chunk only pulls in the copy it uses", () => {
    expect(files).not.toContain("index.ts");
    expect(files).not.toContain("index.tsx");
  });

  it("exports <area>Copy from every copy module", () => {
    for (const fileName of files) {
      if (utilityModules.has(fileName)) continue;
      const area = basename(fileName, extname(fileName));
      const expectedExport = `${area}Copy`;
      const content = readFileSync(resolve(copyDir, fileName), "utf8");
      expect(
        content,
        `${fileName} should export const ${expectedExport}`,
      ).toMatch(new RegExp(`export const ${expectedExport}\\b`));
    }
  });

  it("uses straight apostrophes and quotes only (no curly quotes)", () => {
    const violations: string[] = [];
    for (const fileName of files) {
      for (const { line, text } of collectCopyStrings(fileName)) {
        if (/[‘’“”]/.test(text)) {
          violations.push(`${fileName}:${line}: ${text.trim()}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  it('uses the ellipsis character "…" instead of three ASCII dots', () => {
    const violations: string[] = [];
    for (const fileName of files) {
      for (const { line, text } of collectCopyStrings(fileName)) {
        if (text.includes("...")) {
          violations.push(`${fileName}:${line}: ${text.trim()}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });
});

describe("counts shown to people", () => {
  afterEach(() => vi.restoreAllMocks());

  /** Pins the reader's locale, so the separators asserted below don't depend on the machine running the test. */
  function readAsBritish() {
    const british = new Intl.NumberFormat("en-GB");
    vi.spyOn(Number.prototype, "toLocaleString").mockImplementation(function (
      this: number,
    ) {
      return british.format(this);
    });
  }

  it("writes a count with thousands separators wherever the plural helper is used", () => {
    readAsBritish();
    expect(plural(1, "clip", "clips")).toBe("1 clip");
    expect(plural(999, "clip", "clips")).toBe("999 clips");
    expect(plural(1189, "clip", "clips")).toBe("1,189 clips");
    expect(commonCopy.clips(1189)).toBe("1,189 clips");
    expect(libraryCopy.shelfBar.optionClips(1189)).toBe("1,189 clips");
    expect(libraryCopy.bookcase.tipClips(1189)).toBe("1,189 clips");
    expect(binCopy.sort.startLabel(1189)).toBe(
      "Sort through these 1,189 clips, keeping or binning each in turn",
    );
    expect(clipCopy.session.summary("Friday", 1189, "9pm", "1am")).toBe(
      "Friday · 1,189 clips, 9pm to 1am",
    );
  });

  it("writes the library's and the clip page's own counts the same way", () => {
    readAsBritish();
    expect(libraryCopy.statLine(1189, "14 h")).toBe("1,189\u00a0clips · 14 h");
    expect(libraryCopy.newCount(1794)).toBe("1,794 new");
    expect(libraryCopy.shelfBar.trigger("All games", 1794)).toBe(
      "Showing All games, 1,794 new. Change game",
    );
    expect(libraryCopy.bookcase.spine("Apex Legends", 1189, 1042, 0)).toBe(
      "Apex Legends, 1,189 clips, 1,042 new",
    );
    expect(renderToStaticMarkup(libraryCopy.greeting.title(1794))).toBe(
      "Welcome back. <em>1,794 new clips</em> are waiting.",
    );
    expect(addGameCopy.pendingTitle(1200)).toBe(
      "Which game are these 1,200 clips from?",
    );
    expect(clipCopy.strip.newCount(1794)).toBe("1,794 new");
    expect(clipCopy.allClips(1189)).toBe("All 1,189 clips");
    expect(clipCopy.allGameClips(1189, "Apex Legends")).toBe(
      "All 1,189 Apex Legends clips",
    );
  });
});
