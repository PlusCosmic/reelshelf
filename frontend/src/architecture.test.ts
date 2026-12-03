import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, resolve } from "node:path";
import ts from "typescript";
import { describe, expect, it } from "vitest";

const frontendRoot = resolve(__dirname, "..");

function parseSource(relativePath: string): ts.SourceFile {
  const fullPath = resolve(frontendRoot, relativePath);
  const content = readFileSync(fullPath, "utf8");
  const scriptKind = relativePath.endsWith(".tsx")
    ? ts.ScriptKind.TSX
    : ts.ScriptKind.TS;
  return ts.createSourceFile(
    relativePath,
    content,
    ts.ScriptTarget.Latest,
    true,
    scriptKind,
  );
}

function staticImportSpecifiers(sourceFile: ts.SourceFile): string[] {
  const imports: string[] = [];
  for (const statement of sourceFile.statements) {
    if (
      ts.isImportDeclaration(statement) &&
      ts.isStringLiteral(statement.moduleSpecifier)
    ) {
      imports.push(statement.moduleSpecifier.text);
    }
  }
  return imports;
}

describe("frontend architectural invariants", () => {
  it("does not hard-code a local dev hostname in vite.config.ts", () => {
    const sourceFile = parseSource("vite.config.ts");
    let hasServerHost = false;

    function visit(node: ts.Node) {
      if (
        ts.isPropertyAssignment(node) &&
        ts.isIdentifier(node.name) &&
        node.name.text === "server" &&
        ts.isObjectLiteralExpression(node.initializer)
      ) {
        for (const prop of node.initializer.properties) {
          if (
            ts.isPropertyAssignment(prop) &&
            ts.isIdentifier(prop.name) &&
            prop.name.text === "host"
          ) {
            hasServerHost = true;
          }
        }
      }
      ts.forEachChild(node, visit);
    }

    visit(sourceFile);
    expect(hasServerHost).toBe(false);
  });

  it("keeps shared/theme/storageKey.ts import-free so vite.config.ts can bundle it cleanly", () => {
    const sourceFile = parseSource("src/shared/theme/storageKey.ts");
    expect(staticImportSpecifiers(sourceFile)).toEqual([]);
  });

  it("keeps the signed-in shell and upload clients off the root route's static import graph", () => {
    const rootImports = staticImportSpecifiers(
      parseSource("src/routes/__root.tsx"),
    );
    const landingImports = staticImportSpecifiers(
      parseSource("src/components/Reelshelf/LandingPage.tsx"),
    );

    for (const specifier of [...rootImports, ...landingImports]) {
      expect(specifier).not.toContain("AppShell");
      expect(specifier).not.toContain("s3MultipartUpload");
      expect(specifier).not.toContain("hash-wasm");
      expect(specifier).not.toContain("fileHash");
    }
  });

  it('never hard-codes "en-US" locale formatting in frontend source', () => {
    const srcDir = resolve(frontendRoot, "src");
    const violations: string[] = [];

    function walk(dir: string) {
      for (const entry of readdirSync(dir)) {
        if (entry === "api-client") continue;
        const full = join(dir, entry);
        if (statSync(full).isDirectory()) {
          walk(full);
          continue;
        }
        if (!/\.(ts|tsx)$/.test(entry) || /\.test\.(ts|tsx)$/.test(entry)) {
          continue;
        }
        const content = readFileSync(full, "utf8");
        if (/["']en-US["']/.test(content)) {
          violations.push(full.slice(srcDir.length + 1));
        }
      }
    }

    walk(srcDir);
    expect(violations).toEqual([]);
  });
});
