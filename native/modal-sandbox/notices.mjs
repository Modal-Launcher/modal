// Writes THIRD-PARTY-NOTICES.txt for modal-sandbox: every crate compiled into it (on any platform), with its licence
// and the licence and notice files it ships, plus what's inside the sandbox's Java agent (embedded in the helper).
// Run after changing Cargo.toml or Cargo.lock:  node native/modal-sandbox/notices.mjs
import { execFileSync } from "node:child_process";
import { readFileSync, readdirSync, writeFileSync, existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const cargo = (...args) => execFileSync("cargo", args, { cwd: here, encoding: "utf8", maxBuffer: 64 << 20 });

// What gets linked (normal dependencies, all targets): build scripts and dev tools aren't shipped.
const linked = new Set(
  cargo("tree", "--locked", "-e", "normal", "--target", "all", "--prefix", "none", "--no-dedupe", "-f", "{p}")
    .split("\n").map(l => l.replace(/ \(.*$/, "").trim()).filter(Boolean)
    .map(l => { const [name, version] = l.split(" "); return `${name} ${version.replace(/^v/, "")}`; }));

const meta = JSON.parse(cargo("metadata", "--locked", "--format-version", "1"));
const packages = meta.packages
  .filter(p => linked.has(`${p.name} ${p.version}`) && p.name !== "modal-sandbox")
  .sort((a, b) => a.name.localeCompare(b.name) || a.version.localeCompare(b.version));

const seen = new Map(); // licence text -> where it was first given in full
const licenceFile = /^(licen[cs]e|copying|notice|copyright|unlicense)([-_.].*)?$/i;
const rule = "=".repeat(80);
const out = [
  "modal-sandbox: third-party notices",
  "",
  "modal-sandbox runs Minecraft in an OS sandbox for Modal. It is built on modrinth-sandbox by Modrinth",
  "(https://github.com/modrinth/code/tree/main/packages/modrinth-sandbox), used under the MIT License (one of its",
  "two licences, MIT OR Apache-2.0), and on the works below, each under the terms of its own licence. Where a work",
  "offers a choice of licences, it is used under the MIT License, or else the Apache License 2.0. The source code of",
  "each work, the MPL-2.0 one (option-ext) included, is available unmodified at its Source address, except",
  "modrinth-sandbox: Modal ships it with security changes of its own, listed in native/modal-sandbox/vendor/",
  "modrinth-sandbox/MODAL-CHANGES.md in Modal's source code, which holds the changed copy.",
  "",
];

for (const p of packages) {
  out.push(rule, `${p.name} ${p.version}`);
  if (p.authors?.length) out.push(`Authors: ${p.authors.join(", ")}`);
  if (p.name === "modrinth-sandbox") out.push("Copyright 2026 Modrinth", "Source: https://github.com/modrinth/code/tree/7824492ad43c4dfdc131f89323708c8b42037a98/packages/modrinth-sandbox",
    "Changed by Modal: see native/modal-sandbox/vendor/modrinth-sandbox/MODAL-CHANGES.md in Modal's source code");
  if (p.repository) out.push(`Source: ${p.repository}`);
  out.push(`Licence: ${p.license ?? p.license_file ?? "see below"}`, rule, "");
  const dir = dirname(p.manifest_path);
  const files = readdirSync(dir).filter(f => licenceFile.test(f)).sort();
  if (p.license_file && !files.includes(p.license_file)) files.push(p.license_file);
  if (files.length === 0) out.push(`(The crate ships no licence file. It is licensed under ${p.license}; the standard texts are given in full above.)`, "");
  for (const f of files) {
    const path = join(dir, f);
    if (!existsSync(path)) continue;
    const text = readFileSync(path, "utf8").replace(/\r\n/g, "\n").trimEnd();
    const key = text.replace(/\s+/g, " ");
    if (seen.has(key)) {
      out.push(`---------------------------------------- ${f}: the same text as ${seen.get(key)}, given in full above`, "");
      continue;
    }
    seen.set(key, `${p.name} ${p.version}'s ${f}`);
    out.push(`---------------------------------------- ${f}`, text, "");
  }
}

// The sandbox's Java agent (com.modrinth.sandboxagent) is built from modrinth-sandbox and embedded in the helper. It
// carries ASM and Gson, shaded, and method tables derived from Fabric's and Legacy Fabric's intermediary mappings.
const sandbox = meta.packages.find(p => p.name === "modrinth-sandbox");
const agentLicences = join(dirname(sandbox.manifest_path), "agent", "obfuscation", "licenses");
out.push(rule, "ASM 9.10.1 (in the sandbox's Java agent)", "Source: https://asm.ow2.io/", "Licence: BSD-3-Clause", rule, "",
  readFileSync(join(here, "licences", "ASM-LICENSE.txt"), "utf8").replace(/\r\n/g, "\n").trimEnd(), "");
out.push(rule, "Gson 2.14.0 (in the sandbox's Java agent)", "Source: https://github.com/google/gson", "Licence: Apache-2.0",
  "Copyright 2008 Google LLC", rule, "",
  readFileSync(join(dirname(sandbox.manifest_path), "LICENSE-APACHE"), "utf8").replace(/\r\n/g, "\n").trimEnd(), "");
for (const [file, title] of [["Fabric-LICENSE", "Fabric intermediary mappings (FabricMC/intermediary)"],
                             ["LegacyFabric-LICENSE", "Legacy Fabric intermediary mappings (Legacy-Fabric/Legacy-Intermediaries)"]]) {
  out.push(rule, `${title} (in the sandbox's Java agent)`, "Licence: CC0-1.0", rule, "",
    readFileSync(join(agentLicences, file), "utf8").replace(/\r\n/g, "\n").trimEnd(), "");
}

writeFileSync(join(here, "THIRD-PARTY-NOTICES.txt"), out.join("\n") + "\n");
console.log(`${packages.length} crates, ${(out.join("\n").length / 1024).toFixed(0)} KB`);
