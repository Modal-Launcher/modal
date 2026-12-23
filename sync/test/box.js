// A second hand at the format, written from the README and not from the launcher's code, so that a mistake in one shows.

export const label = (purpose) => new TextEncoder().encode(`modal-share-1 ${purpose}\n`);
export const join = (...parts) => new Uint8Array(Buffer.concat(parts.map((p) => Uint8Array.from(p))));
export const hex = (bytes) => Buffer.from(bytes).toString("hex");
export const base64 = (bytes) => Buffer.from(bytes).toString("base64");
export const unbase64 = (text) => new Uint8Array(Buffer.from(text, "base64"));
const DIGITS = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
const sha256 = async (bytes) => new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
const number = (n) => { const b = new Uint8Array(8); new DataView(b.buffer).setBigInt64(0, BigInt(n)); return b; };

export async function makeKeys() {
  const pair = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, ["sign", "verify"]);
  const key = new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey)).slice(1);
  const owner = (await sha256(join(label("owner"), key))).slice(0, 20);
  return { sign: pair.privateKey, key, owner, id: hex(owner), secret: crypto.getRandomValues(new Uint8Array(16)) };
}

export async function codeOf({ owner, secret }) {
  const body = join(owner, secret);
  let n = BigInt("0x" + hex(join(body, (await sha256(join(label("code"), body))).slice(0, 4)))), text = "";
  for (let i = 0; i < 54; i++) { text = DIGITS[Number(n % 62n)] + text; n /= 62n; }
  return "MODAL1" + text;
}

export function readCode(code) {
  let n = 0n;
  for (const c of code.slice(6)) n = n * 62n + BigInt(DIGITS.indexOf(c));
  const bytes = Buffer.from(n.toString(16).padStart(80, "0"), "hex");
  return { owner: new Uint8Array(bytes.subarray(0, 20)), secret: new Uint8Array(bytes.subarray(20, 36)) };
}

async function sealer({ owner, secret }) {
  const from = await crypto.subtle.importKey("raw", secret, "HKDF", false, ["deriveKey"]);
  return crypto.subtle.deriveKey({ name: "HKDF", hash: "SHA-256", salt: owner, info: label("key") }, from, { name: "AES-GCM", length: 256 }, false, ["encrypt", "decrypt"]);
}

export async function sign(keys, said) {
  return join(said, new Uint8Array(await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, keys.sign, join(label("signed"), said))));
}

/** A box with this text in it, or one that says it's stopped (null). */
export async function seal(keys, rev, json, size = 4096) {
  const head = join([1], number(rev), keys.key);
  if (json === null) return sign(keys, head);
  const nonce = crypto.getRandomValues(new Uint8Array(12));
  const written = new TextEncoder().encode(json);
  const plain = join(written, new Uint8Array(size - written.length).fill(32));
  const hidden = await crypto.subtle.encrypt({ name: "AES-GCM", iv: nonce, additionalData: join(label("sealed"), head) }, await sealer(keys), plain);
  return sign(keys, join(head, nonce, new Uint8Array(hidden)));
}

/** The text in a box (null: stopped). Throws when it isn't what the code's owner sent. */
export async function open(code, box) {
  const { owner, secret } = readCode(code);
  const key = box.slice(9, 73), said = box.slice(0, -64);
  if (hex((await sha256(join(label("owner"), key))).slice(0, 20)) !== hex(owner)) throw new Error("another key");
  const point = await crypto.subtle.importKey("raw", join([4], key), { name: "ECDSA", namedCurve: "P-256" }, false, ["verify"]);
  if (!await crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, point, box.slice(-64), join(label("signed"), said))) throw new Error("not signed");
  if (said.length === 73) return null;
  const plain = await crypto.subtle.decrypt({ name: "AES-GCM", iv: said.slice(73, 85), additionalData: join(label("sealed"), said.slice(0, 73)) }, await sealer({ owner, secret }), said.slice(85));
  return new TextDecoder().decode(plain).trimEnd();
}
