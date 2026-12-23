// "node test/make-vector.js <vectors.json>": the JavaScript half of the fixed examples. The other half is the launcher's
// ("share vectors" in tests/Modal.Smoke). Only for when the format changes.
import { readFileSync, writeFileSync, existsSync } from "node:fs";
import { base64, codeOf, makeKeys, seal } from "./box.js";

const file = process.argv[2];
const all = existsSync(file) ? JSON.parse(readFileSync(file, "utf8")) : {};
const keys = await makeKeys(), rev = 1700000000000;
const json = JSON.stringify({ v: 1, name: "Zażółć 🎮", by: "Alex", game: "1.21.1", loader: "NeoForge", loaderVersion: "21.1.72", note: "", mods: [["m", "AANobbMI", "mc12101x"], ["c", "238222", "5846880"]], others: [["My mod", "1.0", "mymod"]] });
all.javascript = { code: await codeOf(keys), id: keys.id, rev, json, box: base64(await seal(keys, rev, json)), stop: base64(await seal(keys, rev + 1, null)) };
writeFileSync(file, JSON.stringify(all, null, 2) + "\n");
