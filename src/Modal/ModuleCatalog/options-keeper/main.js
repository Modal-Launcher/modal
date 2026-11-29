// Options Keeper: a module that comes with Modal (module API 3).
// Copies live inside each instance, in modal-snapshots/slot-N/ (modules can't delete files, so slots are reused), and
// what's in them is listed in its own storage. Only text settings files: never worlds, mods or anything that runs.

const ui = modal.ui;
const FOLDER = "modal-snapshots";
const MAIN_FILE = "options.txt";
const EXTRA_FILES = ["optionsof.txt", "optionsshaders.txt", "config/sodium-options.json", "config/iris.properties"];

const stored = modal.storage ? modal.storage.get("state") : null;
let S = { snapshots: stored?.snapshots ?? {} }; // instance id -> [{ slot, time, label, files }], newest first
const save = () => { if (modal.storage) modal.storage.set("state", S); };

const canUse = () => modal.instances && modal.instances.list && modal.instances.readFile;
const running = new Set(); // instance names with a game open
let selected = null; // instance id on the page

const instances = () => (canUse() ? modal.instances.list() : []);
const filesToKeep = () => (modal.options.extras ? [MAIN_FILE, ...EXTRA_FILES] : [MAIN_FILE]);
const keepCount = () => parseInt(modal.options.keep, 10) || 5;

function read(id, path) {
  try {
    return modal.instances.readFile(id, path);
  } catch (e) {
    return null; // it hasn't got one
  }
}

const when = (time) => {
  const d = new Date(time);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")} ${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
};

// A slot's copy of a file: flat, with the file's own kind of name
const slotPath = (slot, file) => `${FOLDER}/slot-${slot}/${file.replace("/", "--")}`;

// ------------------------------------------------------------ saving and putting back

function currentFiles(id) {
  const files = {};
  for (const file of filesToKeep()) {
    const text = read(id, file);
    if (text !== null) files[file] = text;
  }
  return files;
}

function snapshotFiles(id, snapshot) {
  const files = {};
  for (const file of snapshot.files) {
    const text = read(id, slotPath(snapshot.slot, file));
    if (text !== null) files[file] = text;
  }
  return files;
}

// Settings as "key:value" lines: which of them differ between two versions of a file
function changedKeys(before, after) {
  const parse = (text) => {
    const map = {};
    for (const line of String(text ?? "").split("\n")) {
      const at = line.indexOf(":");
      if (at > 0) map[line.slice(0, at).trim()] = line.slice(at + 1).trim();
      else if (line.trim().length > 0) map[line.trim()] = "";
    }
    return map;
  };
  const a = parse(before);
  const b = parse(after);
  return [...new Set([...Object.keys(a), ...Object.keys(b)])].filter((k) => a[k] !== b[k]);
}

function differences(id, snapshot) {
  const then = snapshotFiles(id, snapshot);
  const now = currentFiles(id);
  const out = [];
  for (const file of new Set([...Object.keys(then), ...Object.keys(now)])) {
    if (then[file] !== now[file]) out.push(...changedKeys(then[file], now[file]));
  }
  return out;
}

function saveCopy(instance, label) {
  const files = currentFiles(instance.id);
  const names = Object.keys(files);
  if (names.length === 0) return null;
  const list = S.snapshots[instance.id] ?? [];
  S.snapshots[instance.id] = list;
  // Nothing changed since the newest copy: no need for another
  if (list.length > 0) {
    const newest = snapshotFiles(instance.id, list[0]);
    if (names.length === Object.keys(newest).length && names.every((f) => newest[f] === files[f])) return list[0];
  }
  // The oldest slot past the limit is used again
  const taken = new Set(list.map((s) => s.slot));
  let slot = 1;
  while (taken.has(slot) && slot <= keepCount()) slot++;
  if (slot > keepCount()) slot = list[list.length - 1].slot;
  S.snapshots[instance.id] = list.filter((s) => s.slot !== slot);
  for (const name of names) modal.instances.writeFile(instance.id, slotPath(slot, name), files[name]);
  const snapshot = { slot, time: Date.now(), label, files: names };
  S.snapshots[instance.id].unshift(snapshot);
  S.snapshots[instance.id] = S.snapshots[instance.id].slice(0, keepCount());
  save();
  modal.log(`Saved ${instance.name}'s settings: ${label}`);
  return snapshot;
}

function putBack(instance, snapshot) {
  if (running.has(instance.name)) {
    say("Close the game first", `${instance.name} is running, and writes its settings back when it closes.`);
    return;
  }
  saveCopy(instance, "Before putting a copy back");
  const files = snapshotFiles(instance.id, snapshot);
  for (const name of Object.keys(files)) modal.instances.writeFile(instance.id, name, files[name]);
  say("Settings put back", `${instance.name} has its settings from ${when(snapshot.time)} again.`);
  draw();
}

function copyTo(from, to) {
  if (running.has(to.name)) {
    say("Close the game first", `${to.name} is running, and writes its settings back when it closes.`);
    return;
  }
  const files = currentFiles(from.id);
  saveCopy(to, `Before copying from ${from.name}`);
  for (const name of Object.keys(files)) modal.instances.writeFile(to.id, name, files[name]);
  say("Settings copied", `${to.name} now has ${from.name}'s settings.`);
  draw();
}

function say(title, text) {
  if (modal.notify) modal.notify(title, text);
  modal.log(`${title}: ${text}`);
}

function askBack(instance, snapshot) {
  if (!modal.options.confirm || !modal.popup) return putBack(instance, snapshot);
  const changed = differences(instance.id, snapshot);
  modal.popup({
    title: `Put back ${when(snapshot.time)}?`,
    text: changed.length === 0
      ? "It's the same as what's there now."
      : `${changed.length} ${changed.length === 1 ? "setting changes" : "settings change"} in ${instance.name}: ${changed.slice(0, 12).join(", ")}${changed.length > 12 ? "…" : ""}`,
    buttons: [{ text: "Keep what's there" }, { text: "Put it back", style: "primary", onPress: () => putBack(instance, snapshot) }],
  });
}

// ------------------------------------------------------------ games

if (modal.permissions.includes("events")) {
  modal.on("gameStarted", (game) => { running.add(game.instance); });
  modal.on("gameStopped", (game) => {
    running.delete(game.instance);
    if (game.test || !canUse() || modal.options.auto === "Never") return;
    const instance = instances().find((i) => i.name === game.instance);
    if (instance) saveCopy(instance, `After a game of ${Math.round(Number(game.minutes) || 0)} min`);
    draw();
  });
}

// ------------------------------------------------------------ the game window

const WINDOW_SIZES = ["Modal's default", "854 × 480", "1280 × 720", "1600 × 900", "1920 × 1080", "2560 × 1440", "3840 × 2160"];

function windowChoice(instance) {
  const shown = instance.windowWidth && instance.windowHeight ? `${instance.windowWidth} × ${instance.windowHeight}` : "Modal's default";
  return WINDOW_SIZES.includes(shown) ? shown : "Modal's default";
}

function setWindow(instance, choice) {
  const done = () => { say("Game window set", `${instance.name} opens at ${choice}.`); draw(); };
  const failed = (e) => say("Couldn't set the game window", e.message);
  if (choice === "Modal's default") {
    if (!modal.instances.clearWindowSize) return;
    modal.instances.clearWindowSize(instance.id).then(done).catch(failed);
    return;
  }
  const match = /(\d+) × (\d+)/.exec(choice);
  if (!match) return;
  modal.instances.setWindowSize(instance.id, Number(match[1]), Number(match[2]))
    .then(done)
    .catch(failed);
}

// ------------------------------------------------------------ its page

function snapshotItem(instance, snapshot) {
  const changed = differences(instance.id, snapshot);
  return ui.item(
    {
      title: when(snapshot.time),
      text: snapshot.label,
      icon: "file-text",
      badges: [changed.length === 0 ? "Same as now" : `${changed.length} ${changed.length === 1 ? "difference" : "differences"} from now`],
    },
    ui.button("Put it back", () => askBack(instance, snapshot), "primary"),
  );
}

function page() {
  if (!canUse()) {
    return ui.empty("It can't reach your instances", "Turn on \"See your instances\" and \"Read and edit instance files\" in Settings › Modules.", "archive");
  }
  const all = instances();
  if (all.length === 0) return ui.empty("Nothing to keep yet", "Make an instance first.", "archive");
  const instance = all.find((i) => i.id === selected) ?? all[0];
  selected = instance.id;
  const copies = S.snapshots[instance.id] ?? [];
  const others = all.filter((i) => i.id !== instance.id);
  const hasSettings = read(instance.id, MAIN_FILE) !== null;
  const canWindow = Boolean(modal.instances.setWindowSize) && Boolean(modal.instances.list);
  return ui.column(
    ui.rows(ui.select("Instance", all.slice(0, 50).map((i) => i.name), instance.name, (name) => {
      selected = all.find((i) => i.name === name)?.id ?? selected;
      draw();
    })),
    ui.hero(
      {
        title: instance.name,
        subtitle: hasSettings
          ? `Minecraft ${instance.version}, ${instance.loader}. ${copies.length} of ${keepCount()} copies saved.`
          : "No settings yet: it gets them the first time you play it.",
        icon: "archive",
      },
      ...(hasSettings ? [ui.row(ui.button("Save a copy now", () => { saveCopy(instance, "Saved by hand"); draw(); }, "primary"))] : []),
    ),
    ...(canWindow ? [ui.section("Game window", {},
      ui.rows(ui.select("Size when it opens", WINDOW_SIZES, windowChoice(instance), (choice) => setWindow(instance, choice), { subtitle: "Used the next time it starts." })))] : []),
    ...(copies.length > 0
      ? [ui.section("Copies", { aside: `${copies.length} of ${keepCount()}` }, ui.rows(...copies.map((c) => snapshotItem(instance, c))))]
      : hasSettings ? [ui.empty("No copies yet", "One is saved after each game, or press Save a copy now.", "history")] : []),
    ...(hasSettings && others.length > 0 ? [
      ui.section(`Copy ${instance.name}'s settings to`, { subtitle: "The other instance's settings are saved first, so you can go back." },
        ui.rows(...others.slice(0, 24).map((o) => ui.item({ title: o.name, text: `Minecraft ${o.version}, ${o.loader}`, icon: "layers" }, ui.button("Copy here", () => copyTo(instance, o), "ghost"))))),
    ] : []),
  );
}

function draw() {
  if (modal.sidebar) modal.sidebar.refresh();
}

if (modal.sidebar) modal.sidebar.render(page);