# Modal's sync server

A player can share an instance's list of mods with friends: they get a code, and see the changes when there are any. The
lists go through this server, a Cloudflare Worker with a D1 database. It keeps sealed boxes by name. Modal encrypts and
signs them on the player's PC, so the server can't read them, and only whoever made a box can change it. There are no
accounts, and it writes no logs.

- `src/index.js` is all of the server, `schema.sql` its tables.
- `../src/Modal.Core/Sharing` is Modal's side: `ShareBox.cs` (sealing and opening), `ShareKeys.cs` (keys and codes),
  `ShareList.cs` (what's in a list), `ShareClient.cs`, `ShareKeyStore.cs`.
- `test/` has the server's tests, a second implementation of the format to test both sides with (`box.js`), and fixed
  examples made by each side (`vectors.json`; the keys in it are used nowhere else).

## The protocol

Sharing makes two things on the player's PC: a P-256 key pair, and a random secret of 16 bytes. `hash` is SHA-256, and
every text in quotes below is preceded by `modal-share-1 ` and followed by a line break, so nothing made for one purpose
(or by another program) passes for another.

    owner = the first 20 bytes of hash("owner", public key)
    code  = MODAL1 + base62(owner, secret, the first 4 bytes of hash("code", owner, secret)), 54 letters and digits
    key   = HKDF-SHA-256(secret, salt: owner, info: "key"), 32 bytes

`owner`, in hex, is the box's place on the server. The secret is only in the code. The last 4 bytes tell a mistyped or cut
code. A box is these bytes:

| Bytes | What |
| --- | --- |
| 1 | The format: 1 |
| 8 | Its number, big endian: when it was signed, in milliseconds since 1970, and always higher than the one before |
| 64 | The public key, X and Y |
| 12 | A random nonce |
| 4096, 8192, 16384 or 32768 | The list, encrypted with AES-256-GCM. The format, number and public key are its additional data, after "sealed" |
| 16 | GCM's tag |
| 64 | An ECDSA signature (SHA-256, r and s) over "signed" and everything before it |

Without the nonce, the list and the tag, a box says that its owner stopped sharing.

The list is JSON, filled up with spaces to one of the four sizes. It isn't compressed: it's small, and there's nothing to
unpack that could turn out huge, or whose size would say something about it. It has project and version ids, never names
of files, addresses or hashes. Those come from Modrinth and CurseForge.

    GET /v2/<owner>?after=<number>    200 the box, 204 nothing newer, 404 no such box
    PUT /v2/<owner>                   the box, as application/octet-stream

A `PUT` is answered 200, or 400 (not a box), 403 (not its owner's), 409 (not newer; says the number it has), 410 (stopped),
413 (too big), 415, 422 (its number is more than a day from now), 429 (too often; `day`: too many new boxes today) or 507
(full).

Modal opens a box only if its public key is the one the code names, then the signature, then the encryption, are right, and
then checks the list like anything from a stranger. It keeps the highest number it has seen for a code and ignores
anything that isn't higher.

A new code, which cuts off everybody with the old one, is a new share: the old one is stopped, and new keys are made.

## Who it's meant to hold against

| Who | What they can do | What they can't |
| --- | --- | --- |
| Whoever runs the server, or stole it or its Cloudflare account | See addresses, times, places, and which of four sizes a list has. Give nothing, or an older list to somebody who has never seen a newer one. Hide that a list was stopped or changed. Give two friends different versions, both the owner's | Read a list. Make or change one. Give an old one to somebody who has seen a newer one |
| Somebody on the network | See that Modal talks to this server. Block it | Anything else: https only, no redirects |
| A stranger | Guess places: there are 2^160 | Read what's behind one without the code |
| A friend with the code, or whoever they give it to | Read the list and every later one, until there's a new code. Send the server the same box again | Change the list or stop it, also with the server's help. Bring a stopped one back |
| Whoever makes a list | Put any mod of Modrinth or CurseForge in it, at any version, and any name as "from" | Name a file or an address. Get past the window that shows every change, or put in text that looks like something else |
| Whoever wants to fill or stop the server | Use up the free plan's requests for the day | Make many boxes from one address, or fill the database so far that those there can't change |

So these are **not** protected:

- **A bad mod.** A list is only as good as who sent it. The window that names every change is what stands between a friend
  whose PC was broken into and yours.
- **A server that says nothing.** An owner who changes nothing and a server that hides the changes look the same. The list's
  date, which is signed, is what there is to go by.
- **A code that got around.** It opens the list for anybody until there's a new one. Nobody can see who uses it.
- **The PC itself.** The owner's private key is encrypted for the Windows user, so a copied folder is no use elsewhere. On
  macOS and Linux it's in a file only that user can read, but a copy of it works. Programs that run as the player can use
  it everywhere.
- **What friends already have**, when a list is stopped. The server keeps only the stop, but Cloudflare can put a database
  back to an earlier time for 7 days (30 on a paid plan). It's still encrypted then.
- **Being there.** Somebody with enough addresses can use up a free plan. Modal then goes on with the mods it has.

A signature has a twin that is right too (n - s in place of s), and anybody can make it. It's for the same box with the
same number, so it changes nothing.

## Limits

- 120 looks and 10 changes a minute from one address (one /56, for IPv6). Cloudflare counts these for each of its
  locations, and roughly.
- 30 new boxes a day from one address. For this the database has a hash of the address, made with a random salt. Both are
  deleted once the day is over.
- 500 mods and 32 KB a list.
- New boxes are refused once there are 300 MB, and bigger ones from 400 MB. Stopping always works.
- A box nobody looked at or changed for 180 days is deleted, at night. So is a stop, 180 days after it. An old box can't be
  put back then, because its number is too old.

## Testing it

With Node 24 or later, `npm test` checks the server by itself, with a clock and a database of its own. Nothing needs to be
installed for that.

To run it as Cloudflare would, `npm install --no-save wrangler`, then `npm run dev`. Then, in the repository's folder:

    dotnet run --project tests/Modal.Smoke -- share x
    dotnet run --project tests/Modal.Smoke -- sync-server http://127.0.0.1:8787

The first checks Modal's side and needs no server. The second takes a few minutes, because of the limits.

If the format changes, make both fixed examples again (`dotnet run --project tests/Modal.Smoke -- share vectors`, then
`node test/make-vector.js test/vectors.json` here), and give it a new number in the box, the code and the labels.

## Putting it online

It runs at `sync.modallauncher.com`. After a change, signed in to the Cloudflare account that has modallauncher.com
(`npx wrangler login`): `npm run deploy`. That brings the tables up to date first, which is safe to repeat.

In another account: `npx wrangler d1 create modal-sync` first, and put the id it says in `wrangler.jsonc` as `database_id`
and your own address as the route.
