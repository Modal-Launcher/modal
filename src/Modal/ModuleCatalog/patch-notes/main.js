// Patch Notes: a module that comes with Modal (module API 3). Everything comes from Mojang's own launcher feed.

const ui = modal.ui;
const SITE = "https://launchercontent.mojang.com";
const FEED = `${SITE}/v2/javaPatchNotes.json`;
const MAX_RESULTS = 60;
// Follows each release closely, and adds little: the easiest way to try a new version (Modal asks first, with its size)
const TRY_PACK = "fabulously-optimized";

let feed = null; // { entries } once it's been fetched (again after an hour)
let fetchedAt = 0;

const dateOf = (e) => String(e.date ?? "").slice(0, 10);
const isRelease = (e) => e.type === "release";

async function load() {
  if (feed && Date.now() - fetchedAt < 3600000) return feed;
  if (!modal.http) throw new Error("It isn't allowed to connect to the internet: turn that on in Settings › Modules.");
  const response = await modal.http.get(FEED);
  if (!response.ok) throw new Error(`Mojang answered with an error (${response.status}).`);
  const entries = response.json().entries;
  if (!Array.isArray(entries)) throw new Error("Mojang's answer wasn't what it expected.");
  feed = { entries };
  fetchedAt = Date.now();
  return feed;
}

const wanted = (e) => {
  const show = modal.options.show;
  return show === "Releases only" ? isRelease(e) : show === "Snapshots only" ? !isRelease(e) : true;
};

// ------------------------------------------------------------ reading one

// Patch notes come as simple HTML: the opening words, and the headings as what's in it
function summarise(html) {
  const plain = (s) => s.replace(/<[^>]*>/g, " ").replace(/&nbsp;/g, " ").replace(/&amp;/g, "&").replace(/&lt;/g, "<").replace(/&gt;/g, ">")
    .replace(/&#39;|&apos;/g, "'").replace(/&quot;/g, "\"").replace(/\s+/g, " ").trim();
  const intro = plain(String(html).split(/<h[1-3]/i)[0]);
  const headings = [];
  const pattern = /<h[12][^>]*>(.*?)<\/h[12]>/gi;
  let match;
  while ((match = pattern.exec(html)) !== null && headings.length < 12) {
    const text = plain(match[1]);
    if (text.length > 0 && !headings.includes(text)) headings.push(text);
  }
  return { intro, headings };
}

async function read(entry) {
  try {
    const response = await modal.http.get(`${SITE}/v2/${entry.contentPath}`);
    if (!response.ok) throw new Error(`Mojang answered with an error (${response.status}).`);
    const { intro, headings } = summarise(response.json().body ?? "");
    const behind = behindOf(entry);
    modal.popup({
      title: entry.title,
      text: intro.length > 500 ? `${intro.slice(0, 499)}…` : intro,
      body: ui.column(
        ui.text(`Released ${dateOf(entry)}`, "muted"),
        ...(behind.length > 0 && isRelease(entry) ? [ui.notice(`${behind.length} of your instances ${behind.length === 1 ? "is" : "are"} on an older version: ${behind.slice(0, 4).map((i) => i.name).join(", ")}${behind.length > 4 ? "…" : ""}.`)] : []),
        ...(headings.length > 0 ? [ui.section("In this version", {}, ui.rows(...headings.map((h) => ui.item({ title: h }))))] : [])),
      buttons: [
        ...(modal.instances?.addModpack && isRelease(entry) ? [{ text: "Try it with a modpack", onPress: tryIt }] : []),
        { text: "Close", style: "primary" },
      ],
    });
    if (modal.storage && isRelease(entry)) {
      modal.storage.set("opened", entry.version);
      if (modal.sidebarEdit) modal.sidebarEdit.clear().catch((e) => modal.log(e.message));
    }
  } catch (e) {
    modal.log(`Couldn't read ${entry.title}: ${e.message}`);
    if (modal.notify) modal.notify("Couldn't load those patch notes", e.message);
  }
}

// Your instances on an older release than this one (snapshots and the like don't compare)
function behindOf(entry) {
  if (!modal.instances?.list || !isRelease(entry)) return [];
  const parts = (v) => String(v).split(".").map((p) => (/^\d+$/.test(p) ? Number(p) : NaN));
  const older = (a, b) => {
    const [x, y] = [parts(a), parts(b)];
    if (x.some(Number.isNaN) || y.some(Number.isNaN)) return false;
    for (let i = 0; i < Math.max(x.length, y.length); i++) {
      if ((x[i] ?? 0) !== (y[i] ?? 0)) return (x[i] ?? 0) < (y[i] ?? 0);
    }
    return false;
  };
  return modal.instances.list().filter((i) => older(i.version, entry.version));
}

async function tryIt() {
  try {
    const result = await modal.instances.addModpack({ source: "modrinth", project: TRY_PACK });
    if (!result.added && result.reason && modal.notify) modal.notify("It wasn't added", result.reason);
  } catch (e) {
    modal.log(`Couldn't add it: ${e.message}`);
    if (modal.notify) modal.notify("Couldn't add the modpack", e.message);
  }
}

// ------------------------------------------------------------ its tab

if (modal.discover) modal.discover.search(async (query) => {
  const { entries } = await load();
  remember(entries);
  const words = query.toLowerCase().split(/\s+/).filter((w) => w.length > 0);
  return entries
    .filter(wanted)
    .filter((e) => words.every((w) => `${e.title} ${e.version} ${e.type}`.toLowerCase().includes(w)))
    .slice(0, MAX_RESULTS)
    .map((e) => ({
      title: e.title,
      text: `Released ${dateOf(e)}. ${isRelease(e) ? "A full release." : "A test version, on the way to the next release."}`,
      author: "Mojang Studios",
      image: modal.options.pictures && e.image?.url ? `${SITE}${e.image.url}` : undefined,
      icon: "scroll-text",
      badges: [isRelease(e) ? "Release" : "Snapshot", e.version],
      actions: modal.popup ? [{ text: "Read", onPress: () => read(e) }] : [],
      onPress: modal.popup ? () => read(e) : undefined,
    }));
});

// ------------------------------------------------------------ new versions

// A release you haven't opened yet, in the sidebar
function showLine(newest) {
  if (!modal.sidebarEdit || !modal.storage || !newest) return;
  const quietly = (p) => { p?.catch?.((e) => modal.log(e.message)); };
  const opened = modal.storage.get("opened");
  if (opened === null) modal.storage.set("opened", newest.version);
  if (!modal.options.line || opened === null || opened === newest.version) return quietly(modal.sidebarEdit.clear());
  quietly(modal.sidebarEdit.line({ title: newest.title, text: "New: read it in Discover", icon: "scroll-text" }));
}

function remember(entries) {
  const newestRelease = entries.find(isRelease);
  const newestAny = entries[0];
  if (!newestAny) return;
  showLine(newestRelease);
  if (modal.home && modal.options.card && newestRelease) {
    const snapshot = isRelease(newestAny) ? null : newestAny;
    modal.home.card({
      title: newestRelease.title,
      text: `Released ${dateOf(newestRelease)}.${snapshot ? ` Latest snapshot: ${snapshot.version}.` : ""}`,
      icon: "scroll-text",
    });
  }
  if (!modal.storage) return;
  const seen = modal.storage.get("seen");
  modal.storage.set("seen", newestAny.version);
  // The first time, everything's new: nothing to tell
  if (seen === null || seen === newestAny.version) return;
  const fresh = [];
  for (const e of entries) {
    if (e.version === seen) break;
    fresh.push(e);
  }
  const tell = modal.options.tell;
  const toTell = tell === "Nothing" ? [] : tell === "Releases" ? fresh.filter(isRelease) : fresh;
  if (toTell.length > 0 && modal.notify) modal.notify(`${toTell[0].title} is out`, "Discover › Patch notes says what's new.");
}

// Quietly, when it can: before you've agreed to its site (in its tab) this just fails, and tries again later
async function check() {
  if (!modal.http) return;
  try {
    feed = null;
    remember((await load()).entries);
  } catch (e) {
    modal.log(`Didn't check for new versions: ${e.message}`);
  }
}

if (modal.permissions.includes("events")) modal.on("gameStopped", (game) => (game.test ? undefined : check()));
check();
