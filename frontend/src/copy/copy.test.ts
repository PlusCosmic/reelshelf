import { readdirSync, readFileSync } from "node:fs";
import { basename, extname, resolve } from "node:path";
import ts from "typescript";
import { describe, expect, it } from "vitest";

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

  it("never uses exclamation marks in copy", () => {
    const violations: string[] = [];
    for (const fileName of files) {
      for (const { line, text } of collectCopyStrings(fileName)) {
        if (text.includes("!")) {
          violations.push(`${fileName}:${line}: ${text.trim()}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  it('uses "sign in" / "sign out" instead of "log in" / "log out"', () => {
    const violations: string[] = [];
    for (const fileName of files) {
      for (const { line, text } of collectCopyStrings(fileName)) {
        if (/\blog[ -]?(?:in|out)\b/i.test(text)) {
          violations.push(`${fileName}:${line}: ${text.trim()}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });

  it("avoids banned hype words", () => {
    const violations: string[] = [];
    for (const fileName of files) {
      for (const { line, text } of collectCopyStrings(fileName)) {
        if (/\b(?:ultimate|epic|insane|magically)\b/i.test(text)) {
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

  it('uses "can\'t be undone" rather than "can\'t be restored" in destructive copy', () => {
    const violations: string[] = [];
    for (const fileName of files) {
      for (const { line, text } of collectCopyStrings(fileName)) {
        if (/\b(?:can't|cannot)\s+be\s+restored\b/i.test(text)) {
          violations.push(`${fileName}:${line}: ${text.trim()}`);
        }
      }
    }
    expect(violations).toEqual([]);
  });
});
