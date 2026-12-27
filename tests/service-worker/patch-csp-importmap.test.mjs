import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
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

test("replaces the CSP placeholder with the SHA-256 hash of the generated import map", () => {
  const populated = indexHtml.replace(
    "<script type=\"importmap\"></script>",
    `<script type="importmap">${sampleImportMap.replaceAll("\n", "\r\n")}</script>`,
  );
  const patched = patchImportMapCsp(populated);

  assert.ok(patched.includes(`'${expectedHash}'`));
  assert.ok(!patched.includes("'sha256-IMPORTMAP_HASH'"));
});

test("is idempotent when the matching hash is already present in CSP", () => {
  const populated = indexHtml.replace(
    "<script type=\"importmap\"></script>",
    `<script type="importmap">${sampleImportMap}</script>`,
  );
  const once = patchImportMapCsp(populated);
  const twice = patchImportMapCsp(once);

  assert.equal(twice, once);
});

test("throws when the import map is missing or empty or the CSP placeholder is absent", () => {
  assert.throws(
    () => patchImportMapCsp(indexHtml.replace("<script type=\"importmap\"></script>", "")),
    /import map/i,
  );
  assert.throws(() => patchImportMapCsp(indexHtml), /import map/i);

  const withoutPlaceholder = indexHtml
    .replace("'sha256-IMPORTMAP_HASH'", "'sha256-WRONGHASH='")
    .replace("<script type=\"importmap\"></script>", `<script type="importmap">${sampleImportMap}</script>`);
  assert.throws(() => patchImportMapCsp(withoutPlaceholder), /placeholder/i);
});

test("CLI patches the given HTML file in place", async () => {
  const dir = await mkdtemp(path.join(tmpdir(), "patch-csp-importmap-"));
  try {
    const htmlPath = path.join(dir, "index.html");
    const populated = indexHtml.replace(
      "<script type=\"importmap\"></script>",
      `<script type="importmap">${sampleImportMap}</script>`,
    );
    await writeFile(htmlPath, populated, "utf8");

    await execFileAsync(process.execPath, [scriptPath, htmlPath]);
    const written = await readFile(htmlPath, "utf8");

    assert.ok(written.includes(`'${expectedHash}'`));
    assert.ok(!written.includes("'sha256-IMPORTMAP_HASH'"));
  } finally {
    await rm(dir, { recursive: true, force: true });
  }
});
