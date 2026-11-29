// Playtime Manager: a module that comes with Modal (module API 3), once called Playtime Budget.
// It counts a game's time when the game closes (modules can't run a timer during play) and never stops a game.
// Its settings are its own, kept in its storage, and shown in Settings (or on its page if that tab is switched off).

const ui = modal.ui;
const DAY_MS = 86400000;
const NAMES = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
const LIMITS = ["1 hour", "2 hours", "3 hours", "5 hours", "7 hours", "10 hours", "14 hours", "20 hours", "30 hours", "40 hours"];

const DEFAULTS = {
  period: "Each week",
  limit: "10 hours",
  warnAt: "75% used",
  overPopup: true,
  startReminder: true,
  rollover: false,
  weekStart: "Monday",
  line: "Time left",
  quiet: "Off",
  breakAfter: "Off",
};

const stored = modal.storage ? modal.storage.get("state") : null;
let S = {
  days: stored?.days ?? {},
  extra: stored?.extra ?? {},
  warned: stored?.warned ?? {},
  over: stored?.over ?? {},
  prefs: stored?.prefs ?? {},
  byInstance: stored?.byInstance ?? {}, // name -> minutes since it started counting
  week: stored?.week ?? {}, // name -> { key, minutes, told }: this week's, for its limit
  limits: stored?.limits ?? {}, // name -> minutes a week
  longest: stored?.longest ?? 0,
  sessions: stored?.sessions ?? 0,
};
const save = () => { if (modal.storage) modal.storage.set("state", S); };
const pref = (key) => S.prefs[key] ?? DEFAULTS[key];

const dayOf = (date) =>
  `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, "0")}-${String(date.getDate()).padStart(2, "0")}`;

function formatTime(minutes) {
  const whole = Math.floor(Math.abs(minutes));
  const h = Math.floor(whole / 60);
  const m = whole % 60;
  return h === 0 ? `${m} min` : m === 0 ? `${h} h` : `${h} h ${m} min`;
}

const quietly = (promise) => { promise?.catch?.((e) => modal.log(e.message)); };

// ------------------------------------------------------------ periods

const isWeekly = () => pref("period") !== "Each day";
const limitMinutes = () => (parseInt(pref("limit"), 10) || 10) * 60;
const periodWord = () => (isWeekly() ? "week" : "day");
const today = () => new Date();

function weekStartOf(date) {
  const day = new Date(date.getFullYear(), date.getMonth(), date.getDate());
  const first = { Sunday: 0, Monday: 1, Saturday: 6 }[pref("weekStart")] ?? 1;
  return new Date(day.getFullYear(), day.getMonth(), day.getDate() - (day.getDay() - first + 7) % 7);
}

// The first day of the period a date is in
function periodStart(date) {
  return isWeekly() ? weekStartOf(date) : new Date(date.getFullYear(), date.getMonth(), date.getDate());
}

const shift = (start, periods) => new Date(start.getFullYear(), start.getMonth(), start.getDate() + periods * (isWeekly() ? 7 : 1));

function daysIn(start) {
  const days = [];
  for (let i = 0; i < (isWeekly() ? 7 : 1); i++) days.push(new Date(start.getFullYear(), start.getMonth(), start.getDate() + i));
  return days;
}

const used = (start) => daysIn(start).reduce((sum, d) => sum + (S.days[dayOf(d)] ?? 0), 0);

// What this period may use: the limit, what was added by hand, and (if asked) what the one before left over
function budget(start) {
  let total = limitMinutes() + (S.extra[dayOf(start)] ?? 0);
  if (pref("rollover")) {
    const before = shift(start, -1);
    if (used(before) > 0) total += Math.max(0, limitMinutes() + (S.extra[dayOf(before)] ?? 0) - used(before));
  }
  return total;
}

const warnShare = () => ({ "50% used": 0.5, "75% used": 0.75, "90% used": 0.9 }[pref("warnAt")] ?? null);

function overNote(start) {
  const left = budget(start) - used(start);
  return left >= 0 ? `${formatTime(left)} left this ${periodWord()}` : `${formatTime(left)} over this ${periodWord()}`;
}

// Days in a row up to today (or yesterday, if today hasn't been played yet)
function streak() {
  const now = today();
  let count = 0;
  for (let i = S.days[dayOf(now)] ? 0 : 1; i < 120; i++) {
    if (!S.days[dayOf(new Date(now.getFullYear(), now.getMonth(), now.getDate() - i))]) break;
    count++;
  }
  return count;
}

function monthAverage() {
  const now = today();
  let total = 0;
  for (let i = 0; i < 30; i++) total += S.days[dayOf(new Date(now.getFullYear(), now.getMonth(), now.getDate() - i))] ?? 0;
  return total / 30;
}

const quietHours = () => ({ "10 PM to 7 AM": 22, "11 PM to 7 AM": 23, "Midnight to 7 AM": 0 }[pref("quiet")] ?? null);

function inQuietHours(date) {
  const from = quietHours();
  if (from === null) return false;
  const hour = date.getHours();
  return hour < 7 || (from > 0 && hour >= from);
}

// ------------------------------------------------------------ games

function thisWeeksFor(name) {
  const key = dayOf(weekStartOf(today()));
  const week = S.week[name];
  return week && week.key === key ? week : { key, minutes: 0, told: false };
}

if (modal.permissions.includes("events")) {
  modal.on("gameStarted", (game) => {
    const start = periodStart(today());
    if (inQuietHours(today()) && modal.notify) modal.notify("It's your quiet hours", `You asked for no games ${pref("quiet").toLowerCase()}. Nothing stops you.`);
    if (pref("startReminder") && used(start) >= budget(start) && modal.notify) modal.notify("You're over budget", `${overNote(start)}. Have a good game anyway.`);
    const name = String(game.instance ?? "");
    const limit = S.limits[name];
    if (limit && thisWeeksFor(name).minutes >= limit && modal.notify) modal.notify(`${name} is over its limit`, `${formatTime(thisWeeksFor(name).minutes)} of ${formatTime(limit)} this week.`);
  });

  modal.on("gameStopped", (game) => {
    if (game.test) {
      modal.log(`Test event: ${game.minutes} min of ${game.instance} would count here`);
      return;
    }
    const now = today();
    const day = dayOf(now);
    const minutes = Math.max(0, Number(game.minutes) || 0);
    S.days[day] = (S.days[day] ?? 0) + minutes;
    S.sessions += 1;
    S.longest = Math.max(S.longest, minutes);
    for (const d of Object.keys(S.days)) if ((new Date(day) - new Date(d)) / DAY_MS > 120) delete S.days[d];
    countInstance(String(game.instance ?? "").slice(0, 80), minutes);

    const start = periodStart(now);
    const key = dayOf(start);
    const total = budget(start);
    const spent = used(start);
    if (spent >= total) {
      if (!S.over[key]) {
        S.over[key] = true;
        if (modal.popup && pref("overPopup")) {
          modal.popup({
            title: `That's your ${periodWord()}'s budget`,
            text: `You've played ${formatTime(spent)} of ${formatTime(total)}. Nothing stops you: this is only a nudge.`,
            body: ui.progress(1, undefined, { color: "warning" }),
            buttons: [
              { text: "Add an hour", onPress: () => addHour(key) },
              { text: "OK", style: "primary" },
            ],
          });
        } else if (modal.notify) {
          modal.notify("You've used your budget", `${formatTime(spent)} of ${formatTime(total)} this ${periodWord()}.`);
        }
      }
    } else if (warnShare() !== null && spent >= total * warnShare() && !S.warned[key]) {
      S.warned[key] = true;
      if (modal.notify) modal.notify(`${Math.round((spent / total) * 100)}% of your budget used`, overNote(start));
    }
    const rest = parseInt(pref("breakAfter"), 10);
    if (rest && minutes >= rest * 60 && modal.notify) modal.notify("Time for a break?", `That was ${formatTime(minutes)} in one go.`);
    save();
    modal.log(`${game.instance}: ${formatTime(minutes)}. ${overNote(start)}.`);
    draw();
  });
}

function countInstance(name, minutes) {
  if (!name) return;
  if (name in S.byInstance || Object.keys(S.byInstance).length < 60) S.byInstance[name] = (S.byInstance[name] ?? 0) + minutes;
  const week = thisWeeksFor(name);
  week.minutes += minutes;
  S.week[name] = week;
  const limit = S.limits[name];
  if (limit && week.minutes >= limit && !week.told) {
    week.told = true;
    if (modal.notify) modal.notify(`${name} reached its limit`, `${formatTime(week.minutes)} of ${formatTime(limit)} this week.`);
  }
}

function addHour(key) {
  S.extra[key] = (S.extra[key] ?? 0) + 60;
  const start = periodStart(today());
  if (used(start) < budget(start)) delete S.over[key];
  save();
  draw();
}

// ------------------------------------------------------------ Home and the sidebar

function showCard() {
  if (!modal.home) return;
  const start = periodStart(today());
  modal.home.card({ title: `${formatTime(used(start))} of ${formatTime(budget(start))}`, text: overNote(start), icon: "gauge" });
}

function showLine() {
  if (!modal.sidebarEdit) return;
  const mode = pref("line");
  if (mode === "Nothing") {
    quietly(modal.sidebarEdit.clear());
    return;
  }
  const start = periodStart(today());
  const share = Math.min(1, used(start) / Math.max(1, budget(start)));
  const left = budget(start) - used(start);
  const line = mode === "Today"
    ? { title: `Today: ${formatTime(S.days[dayOf(today())] ?? 0)}`, text: `${formatTime(used(weekStartOf(today())) )} this week` }
    : { title: left >= 0 ? `${formatTime(left)} left` : `${formatTime(left)} over`, text: `${formatTime(used(start))} this ${periodWord()}`, progress: share };
  quietly(modal.sidebarEdit.line({ ...line, icon: "gauge" }));
}

// ------------------------------------------------------------ its page

let tab = "Overview";

const instancesKnown = () => {
  const list = modal.instances?.list ? modal.instances.list() : [];
  const all = new Map();
  for (const [name, minutes] of Object.entries(S.byInstance)) all.set(name, { name, minutes, total: minutes });
  for (const i of list) {
    const known = all.get(i.name);
    all.set(i.name, { name: i.name, minutes: known?.minutes ?? 0, total: Math.max(known?.total ?? 0, Number(i.playtimeMinutes) || 0), version: i.version, loader: i.loader });
  }
  return [...all.values()].sort((a, b) => b.total - a.total);
};

function overview() {
  const now = today();
  const start = periodStart(now);
  const key = dayOf(start);
  const total = budget(start);
  const spent = used(start);
  const share = spent / Math.max(1, total);
  const over = spent > total;
  const left = total - spent;
  const color = over ? "danger" : share >= (warnShare() ?? 0.9) ? "warning" : "accent";
  const week = weekStartOf(now);
  const shownDays = [];
  for (let i = 0; i < 7; i++) shownDays.push(new Date(week.getFullYear(), week.getMonth(), week.getDate() + i));
  const most = Math.max(60, ...shownDays.map((d) => S.days[dayOf(d)] ?? 0));
  const allTime = instancesKnown().reduce((sum, i) => sum + i.total, 0);
  return [
    ui.hero(
      {
        title: over ? `${formatTime(left)} over` : `${formatTime(left)} left`,
        subtitle: `${formatTime(spent)} of your ${formatTime(total)} budget this ${periodWord()}. It counts when a game closes, and never stops one.`,
      },
      ui.ring(Math.min(1, share), `${Math.round(share * 100)}%`, { subtitle: "used", color }),
      ui.row(
        ui.button("Add an hour", () => addHour(key), "primary"),
        ...((S.extra[key] ?? 0) > 0 ? [ui.button("Take the extra away", () => { delete S.extra[key]; save(); draw(); }, "ghost")] : []),
      ),
    ),
    ...(inQuietHours(now) ? [ui.notice(`It's your quiet hours (${pref("quiet")}).`, { icon: "moon" })] : []),
    ui.grid(
      ui.stat(formatTime(S.days[dayOf(now)] ?? 0), "Today", { icon: "clock" }),
      ui.stat(formatTime(used(week)), "This week", { icon: "calendar" }),
      ui.stat(formatTime(monthAverage()), "A day on average", { icon: "activity", subtitle: "over the last 30 days" }),
      ui.stat(`${streak()} ${streak() === 1 ? "day" : "days"}`, "In a row", { icon: "flame" }),
      ui.stat(formatTime(S.longest), "Longest game", { icon: "timer" }),
      ui.stat(formatTime(allTime), "All time", { icon: "gamepad-2" }),
    ),
    ui.section("This week", { aside: formatTime(used(week)) },
      ui.chart(shownDays.map((d) => {
        const minutes = S.days[dayOf(d)] ?? 0;
        return {
          text: NAMES[d.getDay()],
          value: minutes / most,
          selected: dayOf(d) === dayOf(now),
          title: `${NAMES[d.getDay()]}: ${minutes > 0 ? formatTime(minutes) : d > now ? "still to come" : "not played"}`,
        };
      }), { height: 110 })),
  ];
}

function instancesTab() {
  const list = instancesKnown();
  if (list.length === 0) return [ui.empty("Nothing to show yet", "Each instance's time shows here once you've played it.", "layers")];
  const top = Math.max(1, list[0].total);
  return [
    ui.section("By instance", { subtitle: "Time played in each, with its limit if you set one in Settings." },
      ui.rows(...list.slice(0, 30).map((i) => {
        const limit = S.limits[i.name];
        const week = thisWeeksFor(i.name).minutes;
        return ui.item(
          {
            title: i.name,
            text: limit ? `${formatTime(week)} of ${formatTime(limit)} this week` : i.version ? `Minecraft ${i.version}, ${i.loader}` : "Not on your Instances page now",
            aside: formatTime(i.total),
            icon: "layers",
            color: limit && week >= limit ? "warning" : undefined,
          },
          ui.progress(limit ? Math.min(1, week / limit) : i.total / top, undefined, limit && week >= limit ? { color: "warning" } : undefined),
        );
      }))),
  ];
}

function historyTab() {
  const start = periodStart(today());
  const periods = [];
  for (let i = 7; i >= 0; i--) {
    const at = shift(start, -i);
    periods.push({ at, minutes: used(at), budget: budget(at), current: i === 0 });
  }
  const most = Math.max(60, ...periods.map((p) => p.minutes));
  const past = periods.filter((p) => !p.current && p.minutes > 0).reverse();
  return [
    ui.section(isWeekly() ? "The last 8 weeks" : "The last 8 days", {},
      ui.chart(periods.map((p) => ({
        text: dayOf(p.at).slice(5),
        value: p.minutes / most,
        selected: p.current,
        color: p.minutes > p.budget ? "warning" : undefined,
        title: `${dayOf(p.at)}: ${formatTime(p.minutes)}`,
      })), { height: 110 })),
    past.length > 0
      ? ui.rows(...past.map((p) => ui.item({
        title: `${isWeekly() ? "Week of " : ""}${dayOf(p.at)}`,
        text: p.minutes > p.budget ? `${formatTime(p.minutes - p.budget)} over budget` : `${formatTime(p.budget - p.minutes)} under budget`,
        aside: formatTime(p.minutes),
        icon: "calendar",
      })))
      : ui.empty("Nothing yet", "Your history builds up as you play.", "calendar-clock"),
  ];
}

function page() {
  const pick = (name) => ({ text: name, selected: tab === name, onPress: () => { tab = name; draw(); } });
  const body = tab === "Instances" ? instancesTab() : tab === "History" ? historyTab() : overview();
  return ui.column(
    ui.tabs([pick("Overview"), pick("Instances"), pick("History")]),
    ...body,
    ...(modal.settingsTab ? [] : settingsParts()),
  );
}

// ------------------------------------------------------------ its settings

const set = (key) => (value) => {
  S.prefs[key] = value;
  save();
  draw();
};

function settingsParts() {
  const names = instancesKnown().slice(0, 20).map((i) => i.name);
  return [
    ui.section("Your budget", { subtitle: "How much you'd like to play. It's a nudge: nothing ever stops a game." },
      ui.rows(
        ui.select("My budget is for", ["Each week", "Each day"], pref("period"), set("period")),
        ui.select("Budget", LIMITS, pref("limit"), set("limit")),
        ...(isWeekly() ? [ui.select("Weeks start on", ["Monday", "Sunday", "Saturday"], pref("weekStart"), set("weekStart"))] : []),
        ui.switch("Carry unused time over once", pref("rollover"), set("rollover"), { subtitle: "What you didn't use is added to the next one." }),
      )),
    ui.section("Reminders", {},
      ui.rows(
        ui.select("Warn me at", ["50% used", "75% used", "90% used", "Only when I go over"], pref("warnAt"), set("warnAt")),
        ui.switch("Pop up when I go over", pref("overPopup"), set("overPopup")),
        ui.switch("Remind me if I start while over", pref("startReminder"), set("startReminder")),
        ui.select("Suggest a break after a game of", ["Off", "1 hour", "2 hours", "3 hours"], pref("breakAfter"), set("breakAfter")),
        ui.select("Quiet hours", ["Off", "10 PM to 7 AM", "11 PM to 7 AM", "Midnight to 7 AM"], pref("quiet"), set("quiet"), { subtitle: "A reminder if you start a game during these." }),
      )),
    ...(modal.sidebarEdit ? [ui.section("In the sidebar", {},
      ui.rows(ui.select("Show", ["Time left", "Today", "Nothing"], pref("line"), set("line"))))] : []),
    ...(names.length > 0 ? [ui.section("Limits for single instances", { subtitle: "A note when one goes over, per week." },
      ui.rows(...names.map((name) => ui.select(name, ["No limit", ...LIMITS], S.limits[name] ? `${S.limits[name] / 60} ${S.limits[name] === 60 ? "hour" : "hours"}` : "No limit", (value) => {
        const hours = parseInt(value, 10);
        if (hours) S.limits[name] = hours * 60;
        else delete S.limits[name];
        save();
        draw();
      }))))] : []),
    ui.section("Your history", {},
      ui.row(ui.button("Forget my history", askToForget, "ghost"))),
  ];
}

function askToForget() {
  const forget = () => {
    S = { ...S, days: {}, extra: {}, warned: {}, over: {}, byInstance: {}, week: {}, longest: 0, sessions: 0 };
    save();
    draw();
  };
  if (!modal.popup) return forget();
  modal.popup({
    title: "Forget your history?",
    text: "This forgets all the time it has counted. Your settings and limits stay.",
    buttons: [{ text: "Keep it" }, { text: "Forget it", style: "primary", onPress: forget }],
  });
}

function draw() {
  showCard();
  showLine();
  if (modal.sidebar) modal.sidebar.refresh();
  if (modal.settingsTab) modal.settingsTab.refresh();
}

if (modal.sidebar) modal.sidebar.render(page);
if (modal.settingsTab) modal.settingsTab.render(() => ui.column(...settingsParts()));
showCard();
showLine();
