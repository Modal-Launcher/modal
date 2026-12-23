// The server with nothing around it: "npm test". The database is Node's own SQLite behind D1's calls, each answered a
// little late so that requests get in each other's way, and the clock is the test's.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { test } from "node:test";
import worker from "../src/index.js";
import { codeOf, hex, join, makeKeys, open, seal, sign, unbase64 } from "./box.js";

const DAY = 86400000;
const START = 1800000000000;
let now = START;
Date.now = () => now;
const schema = readFileSync(new URL("../schema.sql", import.meta.url), "utf8");
const vectors = JSON.parse(readFileSync(new URL("vectors.json", import.meta.url), "utf8"));
const late = () => new Promise((done) => setTimeout(done, Math.random() * 3));

function server(vars = {}) {
  now = START;
  const db = new DatabaseSync(":memory:");
  db.exec(schema);
  const prepare = (sql) => {
    const statement = (args) => ({
      bind: (...values) => statement(values),
      now: () => ({ meta: { changes: Number(db.prepare(sql).run(...args).changes) } }),
      async run() { await late(); const done = this.now(); await late(); return done; },
      async first() { await late(); const row = db.prepare(sql).get(...args) ?? null; await late(); return row; },
    });
    return statement([]);
  };
  const batch = async (list) => {
    await late();
    db.exec("BEGIN");
    try { const done = list.map((s) => s.now()); db.exec("COMMIT"); return done; } catch (e) { db.exec("ROLLBACK"); throw e; }
  };
  const limits = { keys: [], open: true };
  const limiter = { limit: async ({ key }) => { limits.keys.push(key); return { success: limits.open }; } };
  const env = { DB: { prepare, batch }, READS: limiter, WRITES: limiter, ...vars };
  const waiting = [];
  const ask = async (method, path, body, headers = {}) => {
    const init = { method, headers: { "cf-connecting-ip": "203.0.113.7", ...headers } };
    if (body !== undefined) { init.body = body; init.headers["content-type"] ??= "application/octet-stream"; }
    const got = await worker.fetch(new Request("https://sync.test" + path, init), env, { waitUntil: (p) => waiting.push(p) });
    await Promise.all(waiting);
    return got;
  };
  const put = async (id, box, headers) => (await ask("PUT", "/v2/" + id, box, headers)).status;
  const get = async (id, after = 0) => { const got = await ask("GET", `/v2/${id}?after=${after}`); return { status: got.status, box: new Uint8Array(await got.arrayBuffer()) }; };
  const total = () => {
    const [kept, real] = [db.prepare("SELECT bytes FROM total").get().bytes, db.prepare("SELECT coalesce(sum(length(body) + 200), 0) AS n FROM shares").get().n];
    assert.equal(kept, real, "the total is what's there");
    return kept;
  };
  return { db, env, ask, put, get, limits, total, night: () => worker.scheduled({}, env) };
}

test("the fixed examples, the launcher's and this side's", async () => {
  for (const [name, v] of Object.entries(vectors)) {
    const [box, stop] = [unbase64(v.box), unbase64(v.stop)];
    assert.deepEqual(JSON.parse(await open(v.code, box)), JSON.parse(v.json), name);
    assert.equal(await open(v.code, stop), null);
    const s = server();
    now = v.rev;
    assert.equal(await s.put(v.id, box), 200, name);
    assert.deepEqual(await s.get(v.id), { status: 200, box });
    assert.equal(await s.put(v.id, stop), 200, name);
    assert.deepEqual((await s.get(v.id)).box, stop);
  }
  assert.deepEqual(Object.keys(vectors).sort(), ["javascript", "launcher"]);
});

test("a box goes in, comes back as it was, and changes", async () => {
  const s = server(), keys = await makeKeys();
  assert.equal((await s.get(keys.id)).status, 404);
  const first = await seal(keys, START, "{}");
  assert.equal(await s.put(keys.id, first), 200);
  assert.deepEqual(await s.get(keys.id), { status: 200, box: first });
  assert.equal((await s.get(keys.id, START)).status, 204);
  assert.equal((await s.get(keys.id, START + 5)).status, 204);
  const second = await seal(keys, START + 1, "[]", 32768);
  assert.equal(await s.put(keys.id, second), 200);
  assert.deepEqual((await s.get(keys.id, START)).box, second);
  assert.equal(await open(await codeOf(keys), second), "[]");
  assert.equal(await s.put(keys.id, first), 409, "the old one again");
  assert.equal(await s.put(keys.id, second), 409, "the same again");
  assert.equal(await (await s.ask("PUT", "/v2/" + keys.id, second)).text(), String(START + 1));
  s.total();
});

test("only its owner changes it", async () => {
  const s = server(), [keys, thief] = [await makeKeys(), await makeKeys()];
  const box = await seal(keys, START, "{}");
  assert.equal(await s.put(keys.id, box), 200);
  assert.equal(await s.put(keys.id, await seal(thief, START + 1, "{}")), 403, "another's key");
  assert.equal(await s.put(keys.id, await seal({ ...thief, key: keys.key }, START + 1, "{}")), 403, "the owner's key, another's signature");
  assert.equal(await s.put(thief.id, box), 403, "in another's place");
  const next = await seal(keys, START + 1, "{}");
  // every byte of the head and the signature, and some of what's between
  for (let at = 0; at < next.length; at += at < 90 || at >= next.length - 66 ? 1 : 97) {
    const bad = next.slice();
    bad[at] ^= 1 << at % 8;
    assert.ok([400, 403, 422].includes(await s.put(keys.id, bad)), `byte ${at}`);
  }
  assert.deepEqual((await s.get(keys.id)).box, box, "it's as it was");
});

test("keys and signatures that aren't", async () => {
  const s = server();
  const place = async (key) => hex(new Uint8Array(await crypto.subtle.digest("SHA-256", join(new TextEncoder().encode("modal-share-1 owner\n"), key))).slice(0, 20));
  const P = "ffffffff00000001000000000000000000000000ffffffffffffffffffffffff", N = "ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551";
  const from = (text) => new Uint8Array(Buffer.from(text, "hex"));
  const keys = await makeKeys();
  const swapped = join(keys.key.slice(32), keys.key.slice(0, 32));
  for (const key of [new Uint8Array(64), new Uint8Array(64).fill(255), join(from(P), from(P)), join(new Uint8Array(32), from(P)), swapped]) {
    const box = await sign(keys, join([1], (await seal(keys, START, null)).slice(1, 9), key));
    assert.equal(await s.put(await place(key), box), 403, hex(key).slice(0, 12));
  }
  const good = await seal(keys, START, "{}");
  for (const sig of [new Uint8Array(64), new Uint8Array(64).fill(255), join(from(N), from(N)), join(from(N), good.slice(-32)), join(good.slice(-64, -32), new Uint8Array(32)), join(good.slice(-32), good.slice(-64, -32))])
    assert.equal(await s.put(keys.id, join(good.slice(0, -64), sig)), 403);
  assert.equal((await s.get(keys.id)).status, 404);

  // The other signature everybody can make out of a good one (n - s): the same box, so it changes nothing
  const other = (BigInt("0x" + N) - BigInt("0x" + hex(good.slice(-32)))).toString(16).padStart(64, "0");
  const twin = join(good.slice(0, -32), from(other));
  assert.equal(await s.put(keys.id, good), 200);
  assert.equal(await s.put(keys.id, twin), 409);
  assert.deepEqual((await s.get(keys.id)).box, good);
});

test("what's stopped stays stopped", async () => {
  const s = server(), keys = await makeKeys();
  const box = await seal(keys, START, "{}");
  await s.put(keys.id, box);
  const stop = await seal(keys, START + 5, null);
  assert.equal(await s.put(keys.id, stop), 200);
  assert.deepEqual((await s.get(keys.id, START)).box, stop);
  assert.equal(s.db.prepare("SELECT length(body) AS n FROM shares").get().n, 184, "nothing of the list is left");
  for (const [rev, json] of [[START, "{}"], [START + 6, "{}"], [START + 6, null], [START + 5, null]]) assert.equal(await s.put(keys.id, await seal(keys, rev, json)), 410);
  assert.equal(await s.put(keys.id, box), 410);

  // Forgotten after half a year, looked at or not; and what was sent before that is too old to be sent again
  now += 100 * DAY;
  await s.get(keys.id);
  now += 81 * DAY;
  await s.night();
  assert.equal((await s.get(keys.id)).status, 404);
  assert.equal(await s.put(keys.id, box), 422);
  assert.equal(s.total(), 0);

  // A stop that's faster than the list it's for
  const late = await makeKeys(), first = await seal(late, now, "{}");
  assert.equal(await s.put(late.id, await seal(late, now + 1, null)), 200);
  assert.equal(await s.put(late.id, first), 410);
});

test("a number is about now", async () => {
  const s = server(), keys = await makeKeys();
  for (const rev of [0, 1, -1, START - DAY - 1, START + DAY + 1, Number.MAX_SAFE_INTEGER, "9223372036854775807", "-9223372036854775808"])
    assert.equal(await s.put(keys.id, await seal(keys, rev, "{}")), 422, String(rev));
  assert.equal(await s.put(keys.id, await seal(keys, START - DAY, "{}")), 200);
  assert.equal(await s.put(keys.id, await seal(keys, START + DAY, "{}")), 200);
});

test("at the same time: the highest stays, and nothing gets past a stop", async () => {
  for (let round = 0; round < 12; round++) {
    const s = server(), keys = await makeKeys();
    const boxes = await Promise.all([3, 1, 5, 2, 4, 5].map((n) => seal(keys, START + n, "{}")));
    const got = await Promise.all(boxes.map((b) => s.put(keys.id, b)));
    assert.ok(got.every((n) => n === 200 || n === 409), got.join());
    const has = (await s.get(keys.id)).box;
    assert.ok([boxes[2], boxes[5]].some((b) => hex(b) === hex(has)));
    assert.equal(s.db.prepare("SELECT sum(made) AS n FROM makers").get().n >= 1, true);
    s.total();

    const other = await makeKeys();
    const [stop, list] = [await seal(other, START + 1, null), await seal(other, START + 2, "{}")];
    const both = await Promise.all([s.put(other.id, list), s.put(other.id, stop)]);
    const left = await open(await codeOf(other), (await s.get(other.id)).box);
    assert.ok(left === null ? both[0] === 410 || both[1] === 200 : both[1] === 409, `${both} ${left}`);
  }
});

test("what isn't a request", async () => {
  const s = server(), keys = await makeKeys(), box = await seal(keys, START, "{}");
  for (const size of [0, 1, 73, 136, 138, 165, box.length - 1, box.length + 1, 32933 - 1]) assert.equal(await s.put(keys.id, new Uint8Array(size).fill(1)), 400, String(size));
  for (const size of [32934, 5_000_000]) assert.equal(await s.put(keys.id, new Uint8Array(size)), 413);
  const v0 = box.slice(); v0[0] = 2;
  assert.equal(await s.put(keys.id, v0), 400);
  for (const type of ["text/plain", "application/json", "application/octet-stream; a=b"]) assert.equal(await s.put(keys.id, box, { "content-type": type }), 415);
  for (const path of ["/", "/v1/" + "0".repeat(32), "/v2/", "/v2/" + keys.id.toUpperCase().replace(/^\d*$/, "A"), "/v2/" + keys.id + "0", "/v2/" + keys.id + "/", "/v2/%27%20OR%201=1", "/V2/" + keys.id]) assert.equal((await s.ask("GET", path)).status, 404, path);
  for (const method of ["POST", "DELETE", "HEAD", "OPTIONS", "PATCH"]) assert.equal((await s.ask(method, "/v2/" + keys.id)).status, 405, method);
  for (const after of ["-1", "1e3", "x", "1;DROP TABLE shares", "9".repeat(16), ""]) assert.equal((await s.ask("GET", `/v2/${keys.id}?after=${encodeURIComponent(after)}`)).status, 400, after);
  assert.equal((await worker.fetch(new Request("http://sync.test/v2/" + keys.id), s.env, {})).status, 403, "not https");
  const got = await s.ask("GET", "/v2/" + keys.id);
  for (const [name, value] of [["cache-control", "no-store"], ["x-content-type-options", "nosniff"], ["strict-transport-security", "max-age=31536000"]]) assert.equal(got.headers.get(name), value);
  assert.equal(got.headers.get("access-control-allow-origin"), null);
  s.env.DB = { prepare() { throw new Error("secret detail"); } };
  const broken = await s.ask("GET", "/v2/" + keys.id);
  assert.deepEqual([broken.status, await broken.text()], [500, ""]);
});

test("random boxes, and good ones with something changed", async () => {
  const s = server(), keys = await makeKeys(), good = await seal(keys, START, "{}");
  for (let n = 0; n < 1500; n++) {
    let bad = good.slice();
    for (let k = 0; k <= n % 4; k++) bad[Math.floor(Math.random() * (n % 2 ? 80 : bad.length))] ^= 1 + Math.floor(Math.random() * 255);
    if (n % 5 === 0) bad = bad.slice(0, Math.floor(Math.random() * bad.length));
    if (hex(bad) === hex(good)) continue;
    assert.ok([400, 403, 422].includes(await s.put(keys.id, bad)));
  }
  assert.equal((await s.get(keys.id)).status, 404);
});

test("limits: too often, too many new ones, full", async () => {
  const s = server({ NEW_A_DAY: 3 }), made = [];
  const add = async (address, json = "{}") => { const keys = await makeKeys(); made.push(keys); return s.ask("PUT", "/v2/" + keys.id, await seal(keys, now, json), { "cf-connecting-ip": address }); };
  for (let n = 0; n < 3; n++) assert.equal((await add("198.51.100.1")).status, 200);
  const no = await add("198.51.100.1");
  assert.deepEqual([no.status, await no.text()], [429, "day"]);
  assert.equal((await add("198.51.100.1", null)).status, 429, "stops of lists that aren't there count too");
  assert.equal(await s.put(made[0].id, await seal(made[0], now + 1, "{}"), { "cf-connecting-ip": "198.51.100.1" }), 200, "changes go on");
  assert.equal((await add("198.51.100.2")).status, 200, "and others do");
  // A household's IPv6 addresses are one
  for (const address of ["2001:db8:1:2::1", "2001:db8:1:2:3:4:5:6", "2001:0db8:0001:00ff::"]) assert.equal((await add(address)).status, 200);
  assert.equal((await add("2001:db8:1:77::9")).status, 429);
  assert.equal((await add("2001:db8:1:177::9")).status, 200);
  // At the same time as well
  assert.equal((await Promise.all(Array.from({ length: 8 }, () => add("198.51.100.3")))).filter((a) => a.status === 200).length, 3);

  // No address in the database, and the next day nothing that was made from one
  const whole = JSON.stringify(["days", "makers", "shares"].map((t) => s.db.prepare(`SELECT * FROM ${t}`).all()));
  assert.ok(!/198\.51|2001|db8/.test(whole.replace(/"body":"[^"]*"|"id":"[^"]*"|"salt":"[^"]*"|"tag":"[^"]*"/g, "")));
  const salt = s.db.prepare("SELECT salt FROM days").get().salt;
  now += DAY;
  assert.equal((await add("198.51.100.1")).status, 200, "a new day");
  assert.equal(s.db.prepare("SELECT count(*) AS n FROM days WHERE salt = ?").get(salt).n, 0);
  assert.equal(s.db.prepare("SELECT count(*) AS n FROM makers").get().n, 1);
  now += DAY;
  await s.night();
  assert.equal(s.db.prepare("SELECT count(*) AS n FROM days").get().n + s.db.prepare("SELECT count(*) AS n FROM makers").get().n, 0);

  s.limits.open = false;
  assert.equal((await s.get(made[0].id)).status, 429);
  assert.equal(await s.put(made[0].id, new Uint8Array(3)), 429);

  // Full at about 0.03 MB: no new ones, those there still change, but don't grow for ever, and can always stop
  const small = server({ FULL_MB: 0.03 }), kept = [];
  let status = 0;
  while (status !== 507) { const keys = await makeKeys(); status = await small.put(keys.id, await seal(keys, now, "{}")); if (status === 200) kept.push(keys); }
  assert.ok(kept.length >= 5 && small.total() < 0.03 * 1048576 + 6000);
  const many = [];
  for (const [n, keys] of kept.entries()) many.push(await small.put(keys.id, await seal(keys, now + 1 + n, "{}", 32768)));
  assert.deepEqual([many[0], many.at(-1)], [200, 507], many.join());
  assert.equal(await small.put(kept.at(-1).id, await seal(kept.at(-1), now + 50, "{}")), 200, "no bigger is fine");
  for (const keys of kept) assert.equal(await small.put(keys.id, await seal(keys, now + 99, null)), 200);
  const again = await makeKeys();
  assert.equal(await small.put(again.id, await seal(again, now, "{}")), 200, "there's room again");
  small.total();
});

test("cleanup: only what nobody looked at", async () => {
  const s = server(), [quiet, read] = [await makeKeys(), await makeKeys()];
  for (const keys of [quiet, read]) await s.put(keys.id, await seal(keys, START, "{}"));
  now += 100 * DAY;
  await s.get(read.id);
  now += 80 * DAY;
  await s.night();
  assert.equal((await s.get(quiet.id, 1e14)).status, 204, "180 days: still there");
  s.db.prepare("UPDATE shares SET seen = seen - 181 WHERE id = ?").run(quiet.id);
  await s.night();
  assert.equal((await s.get(quiet.id)).status, 404);
  assert.equal((await s.get(read.id)).status, 200);
  s.total();
});
