import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import path from "node:path";
import vm from "node:vm";

const wwwrootDir = path.resolve(process.argv[2] ?? "release/wwwroot");
const manifestPath = path.join(wwwrootDir, "service-worker-assets.js");
const manifestSource = await readFile(manifestPath, "utf8");

const sandbox = { self: {} };
vm.runInNewContext(manifestSource, sandbox);

const assets = sandbox.self.assetsManifest?.assets;
if (!Array.isArray(assets) || assets.length === 0) {
  throw new Error(`No assets found in ${manifestPath}`);
}

const mismatches = [];
for (const asset of assets) {
  const filePath = path.join(wwwrootDir, asset.url);
  const content = await readFile(filePath);
  const actualHash = `sha256-${createHash("sha256").update(content).digest("base64")}`;
  if (actualHash !== asset.hash) {
    mismatches.push({ url: asset.url, expected: asset.hash, actual: actualHash });
  }
}

if (mismatches.length > 0) {
  console.error(`Service worker SRI mismatch in ${mismatches.length} asset(s):`);
  for (const mismatch of mismatches) {
    console.error(`  - ${mismatch.url}: manifest=${mismatch.expected} actual=${mismatch.actual}`);
  }
  process.exit(1);
}

console.log(`Verified ${assets.length} service worker asset hashes in ${wwwrootDir}.`);
