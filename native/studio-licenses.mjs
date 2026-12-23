// Collects the licenses of everything in the studio engine into src/MintMic/Assets/Studio/LICENSES.txt.
// Usage:  node native/studio-licenses.mjs     (after changing what the studio engine is built with)
import { execFileSync } from "node:child_process";
import { mkdirSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const manifest = join(here, "mintmic-engine", "Cargo.toml");
const run = (...a) => execFileSync("cargo", a, { encoding: "utf8", maxBuffer: 1 << 28 });
const meta = JSON.parse(run("metadata", "--format-version", "1", "--manifest-path", manifest, "--features", "studio", "--filter-platform", "x86_64-pc-windows-msvc"));
// Only what ends up in the program, not what builds or tests it.
const used = new Set(run("tree", "--manifest-path", manifest, "--features", "studio", "--target", "x86_64-pc-windows-msvc", "-e", "normal", "--prefix", "none", "-f", "{p}")
  .split("\n").map((l) => l.trim().split(" ").slice(0, 2).join(" ")).filter(Boolean));

const texts = new Map();
const without = [];
for (const p of meta.packages.filter((p) => used.has(`${p.name} v${p.version}`) && !p.name.startsWith("mintmic"))) {
  let dir = dirname(p.manifest_path), files = [];
  // A library from a bigger repository keeps its license further up.
  for (let up = 0; up < 3 && !files.length; up++, dir = dirname(dir)) {
    files = readdirSync(dir).filter((f) => /^(licen[sc]e|copying|unlicense|notice)/i.test(f) && !/\.(rs|toml)$/i.test(f)).map((f) => join(dir, f));
    if (!p.source?.startsWith("git")) break;
  }
  // One license is enough where the library lets people choose; MIT is the shortest.
  const pick = files.filter((f) => /mit/i.test(f));
  const text = (pick.length ? pick : files).map((f) => readFileSync(f, "utf8").replaceAll("\r\n", "\n").trim()).join("\n\n");
  const name = `${p.name} ${p.version} (${p.license ?? "see below"}) ${p.repository ?? ""}`.trim();
  if (!text) { without.push(name); continue; }
  texts.set(text, [...(texts.get(text) ?? []), name]);
}
const line = "=".repeat(78);
let out = "The studio noise removal is DeepFilterNet 3 by Hendrik Schroeter and others. It contains these open source libraries.\n";
for (const [text, names] of texts) out += `\n${line}\n${names.join("\n")}\n${"-".repeat(78)}\n${text}\n`;
if (without.length) out += `\n${line}\nUnder the licenses named here, published without their text:\n${without.join("\n")}\n`;
const to = join(here, "..", "src", "MintMic", "Assets", "Studio");
mkdirSync(to, { recursive: true });
writeFileSync(join(to, "LICENSES.txt"), out);
console.log(`${[...texts.values()].flat().length} with their text, ${without.length} without:\n${without.join("\n")}`);
