import { createHash } from "node:crypto";
import { realpathSync } from "node:fs";
import { readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const PLACEHOLDER = "'sha256-IMPORTMAP_HASH'";
const IMPORT_MAP_PATTERN = /<script\s+type="importmap">([\s\S]*?)<\/script>/;
const CSP_META_PATTERN = /(<meta\s+http-equiv="Content-Security-Policy"\s+content=")([^"]+)(")/;

export function patchImportMapCsp(html) {
  const importMap = html.match(IMPORT_MAP_PATTERN);
  if (!importMap || !importMap[1].trim()) {
    throw new Error("Generated .NET import map was not found.");
  }

  const cspMeta = html.match(CSP_META_PATTERN);
  if (!cspMeta) {
    throw new Error("Content-Security-Policy meta tag was not found.");
  }

  const hash = createHash("sha256")
    .update(importMap[1].replace(/\r\n?/g, "\n"), "utf8")
    .digest("base64");
  const hashToken = `'sha256-${hash}'`;
  const csp = cspMeta[2];

  if (csp.includes(PLACEHOLDER)) {
    const updatedCsp = csp.replace(PLACEHOLDER, () => hashToken);
    return html.replace(cspMeta[0], () => `${cspMeta[1]}${updatedCsp}${cspMeta[3]}`);
  }

  if (csp.includes(hashToken)) {
    return html;
  }

  throw new Error("CSP import map hash placeholder was not found.");
}

function isMainModule(entryPath, moduleUrl) {
  if (!entryPath) return false;
  const modulePath = fileURLToPath(moduleUrl);
  try {
    return realpathSync.native(entryPath) === realpathSync.native(modulePath);
  } catch {
    return path.resolve(entryPath) === modulePath;
  }
}

if (isMainModule(process.argv[1], import.meta.url)) {
  const files = process.argv.slice(2);
  if (files.length === 0) {
    throw new Error("Usage: node scripts/patch-csp-importmap.mjs <html-file>...");
  }
  for (const file of files) {
    const html = await readFile(file, "utf8");
    const updated = patchImportMapCsp(html);
    if (updated !== html) {
      await writeFile(file, updated, "utf8");
    }
  }
}
