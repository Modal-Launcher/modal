// Modal's sync server, a Cloudflare Worker with a D1 database. It keeps the lists of mods players share, sealed on their
// PC with a key this server never gets. There are no accounts. A list's place is named after the public key of whoever
// made it, and only what that key signed goes in. The README says how it all fits together;
// src/Modal.Core/Sharing/ShareBox.cs is the other side.
//
//   GET /v2/<id>?after=<number>   200 the box, 204 nothing newer, 404 no such box
//   PUT /v2/<id>                  the box: 200, or
//                                 400 not a box, 403 not theirs, 409 <number it has> not newer, 410 stopped for good,
//                                 413 too big, 415 not said to be bytes, 422 its number isn't about now,
//                                 429 too often ("day": too many new ones today), 507 full
//
// A box: 1 | number, 8 bytes | public key, 64 | sealed data | signature, 64. Without data: stopped.

const HEAD = 73;
const SIGNATURE = 64;
const DATA_SIZES = [0, 4096, 8192, 16384, 32768].map((n) => (n ? n + 28 : 0)); // (with the nonce and the tag)
const MAX_BOX = HEAD + DATA_SIZES[4] + SIGNATURE;
const DAY = 86400000;
const LEEWAY = DAY;       // a box's number is when it was signed: one from another day is an old one, sent again
const KEPT_DAYS = 180;    // a box nobody looked at or changed for this long goes
const MOST_A_NIGHT = 5000;

const text = new TextEncoder();
const label = (purpose) => text.encode(`modal-share-1 ${purpose}\n`);
const hex = (bytes) => Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
const base64 = (bytes) => {
  let letters = "";
  for (let at = 0; at < bytes.length; at += 8192) letters += String.fromCharCode(...bytes.subarray(at, at + 8192));
  return btoa(letters);
};
const bytesOf = (base64) => Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));

function join(...parts) {
  const whole = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
  let at = 0;
  for (const part of parts) { whole.set(part, at); at += part.length; }
  return whole;
}

const answer = (status, body = null) => new Response(body, {
  status,
  headers: {
    "content-type": "application/octet-stream", "cache-control": "no-store", "x-content-type-options": "nosniff",
    "content-security-policy": "default-src 'none'; frame-ancestors 'none'", "referrer-policy": "no-referrer",
    "strict-transport-security": "max-age=31536000",
  },
});

/** At most `max` bytes of the body, whatever its header says. */
async function read(request, max) {
  const reader = request.body?.getReader();
  const parts = [];
  for (let size = 0; reader;) {
    const { done, value } = await reader.read();
    if (done) break;
    size += value.length;
    if (size > max) { await reader.cancel(); return null; }
    parts.push(value);
  }
  return join(...parts);
}

async function signedByOwner(id, box) {
  const key = box.subarray(9, HEAD);
  const hash = new Uint8Array(await crypto.subtle.digest("SHA-256", join(label("owner"), key)));
  if (hex(hash.subarray(0, 20)) !== id) return false;
  try {
    const point = await crypto.subtle.importKey("raw", join(new Uint8Array([4]), key), { name: "ECDSA", namedCurve: "P-256" }, false, ["verify"]);
    return await crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, point, box.subarray(box.length - SIGNATURE), join(label("signed"), box.subarray(0, box.length - SIGNATURE)));
  } catch {
    return false; // not a point on the curve
  }
}

/** Who's asking, for the limits only: the address, or for IPv6 the first 56 bits (a household has all the rest). */
function from(request) {
  const address = request.headers.get("cf-connecting-ip") || "";
  if (!address.includes(":") || address.includes(".")) return address;
  const [start, end] = address.toLowerCase().split("::").map((half) => (half ? half.split(":") : []));
  const groups = end ? [...start, ...Array(Math.max(0, 8 - start.length - end.length)).fill("0"), ...end] : start;
  return groups.slice(0, 4).map((g) => g.padStart(4, "0")).join("").slice(0, 14);
}

/**
 * The address as it's counted for a day: hashed with something random that is thrown away after that day, so what's left
 * in the database can't be turned back into an address then.
 */
async function tagOf(env, day, address) {
  const find = () => env.DB.prepare("SELECT salt FROM days WHERE day = ?1").bind(day).first();
  let row = await find();
  if (!row) {
    await env.DB.batch([
      env.DB.prepare("INSERT OR IGNORE INTO days (day, salt) VALUES (?1, ?2)").bind(day, base64(crypto.getRandomValues(new Uint8Array(32)))),
      ...forgetDays(env, day),
    ]);
    row = await find();
  }
  const key = await crypto.subtle.importKey("raw", bytesOf(row.salt), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  return hex(new Uint8Array(await crypto.subtle.sign("HMAC", key, text.encode(address))).subarray(0, 8));
}

const forgetDays = (env, day) => [
  env.DB.prepare("DELETE FROM days WHERE day < ?1").bind(day),
  env.DB.prepare("DELETE FROM makers WHERE day < ?1").bind(day),
];

async function put(request, env, id) {
  if (request.headers.get("content-type") !== "application/octet-stream") return answer(415);
  const box = await read(request, MAX_BOX);
  if (box === null) return answer(413);
  const size = box.length - HEAD - SIGNATURE;
  if (!DATA_SIZES.includes(size) || box[0] !== 1) return answer(400);
  const rev = Number(new DataView(box.buffer).getBigInt64(1));
  const now = Date.now();
  if (!(Math.abs(rev - now) <= LEEWAY)) return answer(422);
  if (!await signedByOwner(id, box)) return answer(403);

  const day = Math.floor(now / DAY);
  const full = (Number(env.FULL_MB) || 300) * 1048576;
  const [body, stopped] = [base64(box), size === 0 ? 1 : 0];

  // Each of these is one statement, so of two at the same time the higher number stays, and nothing comes after a stop.
  // A list that's there may still grow for a while when there's no room for new ones.
  const change = () => env.DB.prepare(`UPDATE shares SET rev = ?2, stopped = ?3, body = ?4, seen = ?5
    WHERE id = ?1 AND rev < ?2 AND stopped = 0 AND (length(?4) <= length(body) OR (SELECT bytes FROM total) < ?6)`)
    .bind(id, rev, stopped, body, day, full * 4 / 3).run();
  const has = () => env.DB.prepare("SELECT rev, stopped FROM shares WHERE id = ?1").bind(id).first();
  const refuse = (there) => (there.stopped ? answer(410) : there.rev >= rev ? answer(409, String(there.rev)) : answer(507));

  if ((await change()).meta.changes > 0) return answer(200);
  let there = await has();
  if (there) return refuse(there);

  // A new one. A stop goes in as well: the list it's for may still be on its way.
  const tag = await tagOf(env, day, from(request));
  const most = Number(env.NEW_A_DAY) || 30;
  const [made] = await env.DB.batch([
    env.DB.prepare(`INSERT INTO shares (id, rev, stopped, body, seen) SELECT ?1, ?2, ?3, ?4, ?5
      WHERE coalesce((SELECT made FROM makers WHERE day = ?5 AND tag = ?6), 0) < ?7 AND (?3 = 1 OR (SELECT bytes FROM total) < ?8)
      ON CONFLICT (id) DO NOTHING`).bind(id, rev, stopped, body, day, tag, most, full),
    env.DB.prepare(`INSERT INTO makers (day, tag, made) SELECT ?1, ?2, 1 WHERE EXISTS (SELECT 1 FROM shares WHERE id = ?3 AND rev = ?4)
      ON CONFLICT (day, tag) DO UPDATE SET made = made + 1`).bind(day, tag, id, rev),
  ]);
  if (made.meta.changes > 0) return answer(200);
  there = await has(); // another one got in first
  if (there) return (await change()).meta.changes > 0 ? answer(200) : refuse(await has() ?? there);
  const count = await env.DB.prepare("SELECT made FROM makers WHERE day = ?1 AND tag = ?2").bind(day, tag).first();
  return count && count.made >= most ? answer(429, "day") : answer(507);
}

async function get(url, env, id, ctx) {
  const after = url.searchParams.get("after") ?? "0";
  if (!/^[0-9]{1,15}$/.test(after)) return answer(400);
  const box = await env.DB.prepare("SELECT rev, stopped, seen, CASE WHEN rev > ?2 THEN body END AS body FROM shares WHERE id = ?1").bind(id, Number(after)).first();
  if (!box) return answer(404);
  // (only the day, once a day; what's stopped isn't kept any longer for being looked at)
  const day = Math.floor(Date.now() / DAY);
  if (box.seen < day && !box.stopped) ctx.waitUntil(env.DB.prepare("UPDATE shares SET seen = ?2 WHERE id = ?1 AND seen < ?2").bind(id, day).run().catch(() => {}));
  return box.body === null ? answer(204) : answer(200, bytesOf(box.body));
}

export default {
  async fetch(request, env, ctx) {
    try {
      const url = new URL(request.url);
      if (url.protocol !== "https:" && env.ALLOW_HTTP !== "1") return answer(403); // (no redirect: whoever asks this way has it wrong)
      const place = /^\/v2\/([0-9a-f]{40})$/.exec(url.pathname);
      if (!place) return answer(404);
      const writes = request.method === "PUT";
      if (!writes && request.method !== "GET") return answer(405);
      // (Cloudflare counts these for a minute; nothing here writes an address or an id to a log)
      const { success } = await (writes ? env.WRITES : env.READS).limit({ key: from(request) });
      if (!success) return answer(429);
      return writes ? await put(request, env, place[1]) : await get(url, env, place[1], ctx);
    } catch {
      return answer(500);
    }
  },

  async scheduled(event, env) {
    const day = Math.floor(Date.now() / DAY);
    await env.DB.batch([
      env.DB.prepare("DELETE FROM shares WHERE id IN (SELECT id FROM shares WHERE seen < ?1 LIMIT ?2)").bind(day - KEPT_DAYS, MOST_A_NIGHT),
      ...forgetDays(env, day),
    ]);
  },
};
