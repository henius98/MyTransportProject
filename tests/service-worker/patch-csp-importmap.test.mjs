import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { mkdtemp, readFile, rm, symlink, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import { patchImportMapCsp } from "../../scripts/patch-csp-importmap.mjs";

const execFileAsync = promisify(execFile);
const scriptPath = fileURLToPath(new URL("../../scripts/patch-csp-importmap.mjs", import.meta.url));
const indexHtml = await readFile(new URL("../../MyTransportAppWASM/wwwroot/index.html", import.meta.url), "utf8");
const sampleImportMap = [
  "{",
  '  "imports": {',
  '    "./_framework/dotnet.js": "./_framework/dotnet.abc.js"',
  "  }",
  "}",
].join("\n");
// Independent digest verified with: printf '...' | openssl dgst -sha256 -binary | openssl base64
const expectedHash = "sha256-BUUSXL3F4d9sf57g/kbqlaILaUYX76Bheg+XH3yWwF4=";
const withImportMap = (content = sampleImportMap, html = indexHtml) =>
  html.replace('<script type="importmap"></script>', `<script type="importmap">${content}</script>`);

test("index.html CSP allows Google Identity Services stylesheets, endpoints, scripts, and frames", () => {
  const cspMatch = indexHtml.match(/<meta\s+http-equiv="Content-Security-Policy"\s+content="([^"]+)"/);
  assert.ok(cspMatch, "index.html must declare a Content-Security-Policy meta tag");
  const csp = cspMatch[1];

  assert.match(csp, /script-src[^;]*https:\/\/accounts\.google\.com\b/);
  assert.match(csp, /style-src[^;]*https:\/\/accounts\.google\.com\/gsi\/style(?:\s|;|$)/);
  assert.match(csp, /connect-src[^;]*https:\/\/accounts\.google\.com\/gsi\/(?:\s|;|$)/);
  assert.match(csp, /frame-src[^;]*https:\/\/accounts\.google\.com\b/);
});

test("replaces the CSP placeholder with the SHA-256 hash of the generated import map", () => {
  const patched = patchImportMapCsp(withImportMap(sampleImportMap.replaceAll("\n", "\r\n")));

  assert.ok(patched.includes(`'${expectedHash}'`));
  assert.ok(!patched.includes("'sha256-IMPORTMAP_HASH'"));
});

test("is idempotent when the matching hash is already present in CSP", () => {
  const once = patchImportMapCsp(withImportMap());
  const twice = patchImportMapCsp(once);

  assert.equal(twice, once);
});

test("throws when the import map is missing or empty or the CSP placeholder is absent", () => {
  assert.throws(
    () => patchImportMapCsp(indexHtml.replace('<script type="importmap"></script>', "")),
    /import map/i,
  );
  assert.throws(() => patchImportMapCsp(indexHtml), /import map/i);

  const withoutPlaceholder = withImportMap(
    sampleImportMap,
    indexHtml.replace("'sha256-IMPORTMAP_HASH'", "'sha256-WRONGHASH='"),
  );
  assert.throws(() => patchImportMapCsp(withoutPlaceholder), /placeholder/i);
});

test("CLI patches the given HTML file in place, including via a symlinked script path", async () => {
  const dir = await mkdtemp(path.join(tmpdir(), "patch-csp-importmap-"));
  try {
    const htmlPath = path.join(dir, "index.html");
    const symlinkScriptPath = path.join(dir, "patch-csp-importmap-link.mjs");
    await symlink(scriptPath, symlinkScriptPath);

    for (const entryPath of [scriptPath, symlinkScriptPath]) {
      await writeFile(htmlPath, withImportMap(), "utf8");
      await execFileAsync(process.execPath, [entryPath, htmlPath]);
      const written = await readFile(htmlPath, "utf8");

      assert.ok(written.includes(`'${expectedHash}'`), `Expected patched hash via ${entryPath}`);
      assert.ok(!written.includes("'sha256-IMPORTMAP_HASH'"));
    }
  } finally {
    await rm(dir, { recursive: true, force: true });
  }
});
