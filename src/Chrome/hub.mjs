// One connection to the user's own browser for all Claude chats, so it asks "Allow remote debugging?" only once.
// Every browser that is in use gets one of its own. All are built on Chromium, so "Chrome" below means whichever it is.
// Every chat sees and controls only the tabs it opened itself; the user's other tabs are not shown to it.
// Chats come in through a pipe on this PC. Nothing listens on the network, and nothing about web pages is written down.
import { spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import fs from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { Problem, browser, claudeProfiles, groupPage, here, lines, pause, picked } from './shared.mjs';

const id = process.argv.at(-1);
if (process.argv[2] === 'start') {
  // Started by a chat. A second copy stands on its own, so it stays when that chat ends.
  spawn(process.execPath, [import.meta.filename, id], { detached: true, stdio: 'ignore', windowsHide: true, cwd: os.homedir() }).unref();
  process.exit(0);
}

const chrome = browser(id);
const UNUSED = 8 * 3600_000; // after so long without use the connection ends by itself
let used = Date.now();

/** What draws in the tabs. When an update brings another one it is loaded at once, so chats that are open show it too. */
const drawn = {};
function mark(...a) {
  try {
    const { mtimeMs } = fs.statSync(path.join(import.meta.dirname, 'mark.mjs'));
    if (mtimeMs !== drawn.at) {
      drawn.at = mtimeMs;
      drawn.loads = import(`./mark.mjs?${mtimeMs}`).then(m => (drawn.mark = m.mark), () => {});
    }
  } catch {
    // it is just being written: the one before goes on
  }
  return drawn.mark ? drawn.mark(...a) : drawn.loads?.then(() => drawn.mark?.(...a));
}

function note(text) {
  const file = path.join(here, 'log.txt');
  try {
    if (fs.existsSync(file) && fs.statSync(file).size > 60_000) fs.writeFileSync(file, fs.readFileSync(file, 'utf8').slice(-20_000));
    fs.appendFileSync(file, `${new Date().toLocaleString('sv')}  ${chrome.name}: ${text}\n`);
  } catch { /* only a note */ }
}

// ---------------------------------------------------------------- Chrome

let socket; // the one connection
let joining;
let number = 1;
const answers = new Map(); // number of a message -> what to do with its answer
const chats = new Set();
const sessions = new Map(); // a session in Chrome -> the chat it belongs to
const profileOf = new Map(); // Chrome's number for an open Chrome profile -> its folder

function toChrome(method, params, sessionId, done) {
  if (socket?.readyState !== 1) {
    done({ error: { code: -32000, message: `${chrome.name} was closed.` } });
    return;
  }
  const id = number++;
  answers.set(id, done);
  socket.send(JSON.stringify({ id, method, params, sessionId }));
}

const ask = (method, params = {}, sessionId) =>
  new Promise((ok, no) => toChrome(method, params, sessionId, m => (m.error ? no(new Error(m.error.message)) : ok(m.result))));

const reachable = port =>
  new Promise(done => {
    const s = net.connect({ host: '127.0.0.1', port }, () => (s.destroy(), done(true)));
    s.on('error', () => done(false));
    s.setTimeout(3000, () => (s.destroy(), done(false)));
  });

/** Joins Chrome. This takes until the user has clicked "Allow" there. */
function join() {
  joining ??= (async () => {
    const at = chrome.answersAt();
    if (!at || !(await reachable(at.port))) throw new Problem(chrome.isOpen() ? 'off' : 'closed');
    note('asking it');
    const s = new WebSocket(`ws://127.0.0.1:${at.port}${at.where}`);
    await new Promise((ok, no) => {
      s.onopen = ok;
      s.onerror = () => no(new Problem('refused'));
      s.onclose = () => no(new Problem('refused'));
    });
    s.onmessage = m => fromChrome(JSON.parse(m.data));
    s.onclose = () => {
      note('it closed the connection');
      for (const c of chats) c.line.destroy();
      setTimeout(() => process.exit(0), 200);
    };
    s.onerror = null;
    socket = s;
    await ask('Target.setDiscoverTargets', { discover: true, filter: [{}] });
    note('connected');
  })().catch(e => {
    joining = undefined;
    note(`not connected: ${e.message}`);
    throw e;
  });
  return joining;
}

function fromChrome(m) {
  if (m.id) {
    const done = answers.get(m.id);
    answers.delete(m.id);
    done?.(m);
  } else if (!m.sessionId) {
    overview(m);
  } else {
    sessions.get(m.sessionId)?.event(m);
    if (!streams.has(m.sessionId)) return;
    const page = streams.get(m.sessionId);
    if (m.method === 'Page.screencastFrame') {
      toChrome('Page.screencastFrameAck', { sessionId: m.params.sessionId }, m.sessionId, () => {});
      looks.get(m.sessionId)?.(m.params.data);
    }
    const me = awake.get(page);
    if (me && m.method === 'Page.frameNavigated' && m.params.frame.id === page) me.world = me.has = undefined;
    if (me?.streams && (m.method === 'Page.domContentEventFired' || (m.method === 'Page.frameNavigated' && m.params.frame.id === page))) draw(page); // a new website came into the tab
  }
}

// ---------------------------------------------------------------- tabs in the background

const SHOWN = 15_000; // so long after a step the ghost is still looked after, because Claude thinks before the next one. Then it sleeps on by itself
const awake = new Map(); // page -> when a chat last did something there, and the session for it
const streams = new Map(); // sessions in Chrome that are only for this -> the page
const cursors = new Map(); // page -> where Claude has pointed last
const ghosts = new Set(); // pages in which there is a ghost, also when it sleeps

/**
 * Chrome draws a tab in the background only once a second, and every click waits for that several times. So while a chat works in
 * a tab, a stream of tiny pictures keeps it awake. Nobody looks at them. The same session shows the user that Claude works there.
 */
async function keepAwake(page) {
  const running = awake.get(page);
  if (running) {
    running.at = Date.now();
    if (!running.streams || running.rests) running.wake?.();
    return;
  }
  const me = { at: Date.now(), pictures: 0, drawn: 0, rests: false, streams: false, front: false };
  awake.set(page, me);
  me.ready = Promise.all([ask('Target.attachToTarget', { targetId: page, flatten: true }), inFront(page)]).then(([r, front]) => ((me.front = front), (me.session = r.sessionId)), () => {});
  const sessionId = await me.ready;
  if (sessionId) {
    streams.set(sessionId, page);
    if (!me.front) leave(page);
    try {
      await ask('Page.enable', {}, sessionId);
      for (; ; await Promise.race([pause(200), new Promise(done => (me.wake = done))])) {
        const busy = [...chats].some(c => c.busy && c.working.has(page)); // a step is not done yet, even if nothing happens in the tab
        const needed = Date.now() - me.at < (busy ? 120_000 : 3000);
        if (needed !== me.streams) {
          me.streams = needed;
          await ask(needed ? 'Page.startScreencast' : 'Page.stopScreencast', needed ? { format: 'jpeg', quality: 1, maxWidth: 16, maxHeight: 16 } : {}, sessionId);
        }
        if (!needed && Date.now() - me.drawn > SHOWN) break;
        if (needed && (busy || me.at > me.drawn) && (me.rests || Date.now() - me.drawn > 4000)) draw(page);
        const front = await inFront(page);
        if (front === me.front || me.pictures) continue;
        me.front = front;
        if (front) show(page);
        else leave(page);
      }
    } catch {
      // the tab was closed meanwhile
    }
  }
  awake.delete(page);
  if (!sessionId) return;
  ghosts.add(page);
  await Promise.race([mark(ask, page, me, 'sleep', { from: cursors.get(page) }), pause(3000)]);
  streams.delete(sessionId);
  await ask('Target.detachFromTarget', { sessionId }).catch(() => {});
}

/** Whether it is the tab the user sees in its window. In the others there is no ghost while Claude works. */
async function inFront(page) {
  const tab = tabOf.get(page);
  const r = tab && (await ask('Target.getTargetInfo', { targetId: tab.targetId }).catch(() => undefined));
  return Boolean(r?.targetInfo.embedderData?.tabActive);
}

const looks = new Map(); // session -> gets the picture that comes there

/** What is in view, made smaller by Chrome while it copies the picture. The page itself stays as it is, so the user sees no flicker. */
async function look(page, { format, quality }, maxWidth) {
  const { sessionId } = await ask('Target.attachToTarget', { targetId: page, flatten: true });
  streams.set(sessionId, undefined);
  try {
    const picture = new Promise(done => looks.set(sessionId, done));
    await ask('Page.enable', {}, sessionId);
    await ask('Page.startScreencast', { format: format === 'png' ? 'png' : 'jpeg', quality, maxWidth, maxHeight: 10_000 }, sessionId);
    const data = await Promise.race([picture, pause(3000)]);
    if (!data) throw new Error('no picture came');
    return { data };
  } finally {
    looks.delete(sessionId);
    streams.delete(sessionId);
    ask('Target.detachFromTarget', { sessionId }).catch(() => {});
  }
}

/** Shows the ghost in the tab, during a step and while Claude thinks about the next one. */
function draw(page, what = 'work') {
  const me = awake.get(page);
  if (!me?.session || me.pictures) return;
  me.drawn = Date.now();
  me.rests = what === 'rest';
  if (me.front) show(page);
}

function show(page) {
  const me = awake.get(page);
  ghosts.add(page);
  mark(ask, page, me, me.rests ? 'rest' : 'work', { from: cursors.get(page) });
}

/** The user does not see this tab, so there is no ghost in it. */
function leave(page) {
  if (ghosts.has(page)) mark(ask, page, awake.get(page), 'leave')?.then(() => ghosts.delete(page));
}

/** The ghost goes where Claude points. Claude does not wait for it. */
function point(page, { type, x, y }) {
  const me = awake.get(page);
  const from = cursors.get(page);
  cursors.set(page, [x, y]);
  if (!me?.session || !me.front || me.pictures) return;
  ghosts.add(page);
  mark(ask, page, me, type === 'mousePressed' ? 'press' : 'move', { x, y, from });
}

// ---------------------------------------------------------------- which tab belongs to whom

const newTabs = []; // tabs whose page has not shown up yet
const tabOf = new Map(); // page -> its tab
const watchers = new Set(); // our own new tabs, found by their address

/** Chrome tells about all its tabs here. A chat hears only about its own ones and about windows these opened. */
function overview({ method, params }) {
  if (method === 'Target.attachedToTarget' || method === 'Target.detachedFromTarget') return; // our own looks into a tab
  const t = params.targetInfo;
  const id = t?.targetId ?? params.targetId;
  if (method === 'Target.targetCreated') {
    if (t.type === 'tab') {
      newTabs.push(t);
      if (newTabs.length > 200) newTabs.shift();
    } else if (t.type === 'page') {
      const i = newTabs.findLastIndex(x => x.browserContextId === t.browserContextId && x.embedderData); // Chrome tells the tab right before its page
      if (i >= 0) tabOf.set(id, newTabs.splice(i, 1)[0]);
      for (const w of watchers) w(t);
    }
    for (const c of chats) if (c.own.has(t.openerId) || c.own.has(t.parentId)) c.take(t);
    return;
  }
  for (const c of chats) if (c.own.has(id)) c.tell({ method, params });
  if (method === 'Target.targetDestroyed') {
    for (const c of chats) c.own.delete(id);
    tabOf.delete(id);
    cursors.delete(id);
    ghosts.delete(id);
    const i = newTabs.findIndex(x => x.targetId === id);
    if (i >= 0) newTabs.splice(i, 1);
  }
}

/** Which Chrome profile the last used window belongs to. Chrome's own version page says it, in a page nobody sees. */
async function folderOf(context) {
  if (profileOf.has(context)) return profileOf.get(context);
  let folder;
  try {
    const { targetId } = await ask('Target.createTarget', { url: 'chrome://version/', browserContextId: context, hidden: true });
    try {
      const { sessionId } = await ask('Target.attachToTarget', { targetId, flatten: true });
      for (let i = 0; i < 60 && !folder; i++) {
        const { result } = await ask('Runtime.evaluate', { expression: "document.querySelector('#profile_path')?.textContent ?? ''", returnByValue: true }, sessionId);
        if (result.value) folder = path.basename(result.value);
        else await pause(50);
      }
    } finally {
      await ask('Target.closeTarget', { targetId }).catch(() => {});
    }
  } catch (e) {
    note(`the profile could not be read: ${e.message}`);
  }
  if (folder) profileOf.set(context, folder);
  return folder;
}

const allTabs = async () => (await ask('Target.getTargets', { filter: [{ type: 'tab' }] })).targetInfos;

const groupColours = { orange: 24, yellow: 45, green: 137, cyan: 184, blue: 214, purple: 272, pink: 326, red: 4 }; // where they are in the colour circle

/** The group for the tabs of a Claude profile: "Claude" for the main one, with the name for the others, in about the same colour. */
function groupOf(claudeProfile) {
  const p = claudeProfiles()?.find(x => x.id === claudeProfile);
  if (!p || p.id === 'main') return { title: 'Claude', color: 'orange' };
  const [r, g, b] = (/^#(..)(..)(..)$/.exec(p.colour ?? '') ?? [0, 'd9', '77', '57']).slice(1).map(x => parseInt(x, 16) / 255);
  const [most, least] = [Math.max(r, g, b), Math.min(r, g, b)];
  const range = most - least;
  const hue = 60 * (most === r ? ((g - b) / range + 6) % 6 : most === g ? (b - r) / range + 2 : (r - g) / range + 4);
  const away = c => Math.min(Math.abs(groupColours[c] - hue), 360 - Math.abs(groupColours[c] - hue));
  return { title: `Claude · ${p.name}`, color: range < 0.12 ? 'grey' : Object.keys(groupColours).sort((x, y) => away(x) - away(y))[0] };
}

const without = new Map(); // Chrome profile -> when it was last found to have no such extension
const canGroup = context => groupPage && Date.now() - (without.get(context) ?? 0) > 10_000;

/** The new tab shows the extension's page now, if there is one. There it joins the group. Then it is an empty tab, ready for Claude. */
async function makeReady(page, sessionId, context, claudeProfile) {
  try {
    for (let i = 0; canGroup(context) && i < 120; i++) {
      const { result } = await ask('Runtime.evaluate', { expression: "typeof joinGroup === 'function' ? 'yes' : location.protocol === 'chrome-error:' ? 'no' : ''", returnByValue: true }, sessionId);
      if (result.value === 'no') without.set(context, Date.now());
      if (result.value === 'yes') {
        const r = await ask('Runtime.evaluate', { expression: `joinGroup(${JSON.stringify(groupOf(claudeProfile))})`, awaitPromise: true }, sessionId);
        if (r.exceptionDetails) note(`no tab group: ${r.exceptionDetails.exception?.description ?? r.exceptionDetails.text}`);
        break;
      }
      await pause(25);
    }
  } catch (e) {
    note(`no tab group: ${e.message}`); // the tab works without one
  }
  await ask('Page.navigate', { url: 'about:blank' }, sessionId);
  for (let i = 0; i < 60; i++) {
    const h = await ask('Page.getNavigationHistory', {}, sessionId).catch(() => undefined); // it cannot say while one page takes the place of the other
    if (h?.entries[h.currentIndex]?.url === 'about:blank') return await ask('Page.resetNavigationHistory', {}, sessionId).catch(() => {}); // so going back never leads to the extension's page
    await pause(10);
  }
}

let opening = Promise.resolve(); // one after the other, so every new tab is recognised

/** Opens a tab the way a Chrome shortcut does. This works for every Chrome profile, also when none of its windows is open. */
function openWithChrome(folder, claudeProfile) {
  return (opening = opening.catch(() => {}).then(() => openNow(folder, claudeProfile)));
}

async function openNow(folder, claudeProfile) {
  const program = chrome.program();
  if (!program) throw new Problem(`The program of ${chrome.name} was not found.`);
  if (!chrome.isOpen()) throw new Problem(`${chrome.name} was closed.`); // never start Chrome from here, only talk to the one that runs
  const url = pathToFileURL(path.join(here, 'tab.html')).href;
  let found;
  const page = new Promise(done => {
    found = t => t.url === url && done(t);
    watchers.add(found);
  });
  try {
    spawn(program, [...chrome.extra, `--profile-directory=${folder}`, url], { detached: true, stdio: 'ignore' }).unref();
    const t = await Promise.race([page, pause(20_000)]);
    if (!t) throw new Problem(`${chrome.name} did not open a tab in the picked profile. It may be waiting for the user, for example in its profile window.`);
    profileOf.set(t.browserContextId, folder);
    const { sessionId } = await ask('Target.attachToTarget', { targetId: t.targetId, flatten: true });
    let tab;
    for (let i = 0; i < 80 && !tab; i++) {
      tab = (await allTabs()).findLast(x => x.url === url && x.browserContextId === t.browserContextId);
      if (!tab) await pause(25);
    }
    if (canGroup(t.browserContextId)) await ask('Page.navigate', { url: groupPage }, sessionId);
    await makeReady(t.targetId, sessionId, t.browserContextId, claudeProfile);
    await ask('Target.detachFromTarget', { sessionId }).catch(() => {});
    if (!tab) throw new Error('The new tab was not found.');
    return tab.targetId;
  } finally {
    watchers.delete(found);
  }
}

/** Opens an empty tab in the Chrome profile that is picked for this Claude profile at this moment. */
async function openTab(claudeProfile, background) {
  const { browser: mine, folder } = picked(claudeProfile) ?? {};
  if (mine !== chrome.id) throw new Problem('Something else was picked in Claude Profile Manager just now. Try again.');
  if (!(await chrome.has(folder))) throw new Problem(`The ${chrome.name} profile that was picked in Claude Profile Manager no longer exists. The user has to pick another one there.`);
  for (let i = 0; i < 3; i++) {
    const { defaultBrowserContextId: last } = await ask('Target.getBrowserContexts');
    if (!last || (await folderOf(last)) !== folder) break; // Chrome opens tabs from outside only in the profile that was used last
    const group = canGroup(last);
    let tab;
    try {
      tab = (await ask('Target.createTarget', { url: group ? groupPage : 'about:blank', browserContextId: last, background, forTab: true })).targetId;
    } catch (e) {
      if (!/browser context/i.test(e.message)) throw e; // the user just went to another profile
      continue;
    }
    if (!group) return tab;
    let page;
    for (let i = 0; i < 80 && !page; i++) {
      page = [...tabOf].find(([, t]) => t.targetId === tab)?.[0];
      if (!page) await pause(25);
    }
    if (!page) return tab;
    const { sessionId } = await ask('Target.attachToTarget', { targetId: page, flatten: true });
    await makeReady(page, sessionId, last, claudeProfile);
    await ask('Target.detachFromTarget', { sessionId }).catch(() => {});
    return tab;
  }
  return await openWithChrome(folder, claudeProfile);
}

// ---------------------------------------------------------------- a chat

/** What would reach beyond the chat's own tabs: other tabs, windows, all cookies, downloads, extensions, Chrome itself. */
const beyond = method =>
  /^(Browser\.(?!getVersion$|getWindowForTarget$)|Extensions\.|PWA\.|SystemInfo\.|Tethering\.|Memory\.(?!getDOMCounters$)|Target\.(?!setAutoAttach$|detachFromTarget$|getTargetInfo$)|Storage\.(getCookies|setCookies|clearCookies|clearDataFor)|Network\.(getAllCookies|clearBrowser))/.test(method);

const kept = new Map(); // tabs of chats that are away, in case they come back

class Chat {
  own = new Set(); // tabs, pages and their parts
  contexts = new Set(); // private windows it opened
  tabSessions = new Map(); // session in a tab -> the tab
  pages = new Map(); // tab -> tells which page it has
  pageOf = new Map(); // session -> the page it is in
  sizes = new Map(); // session -> the size of a phone or another screen that the chat tries out there
  busy = false; // while Claude waits for one of its steps
  working = new Set(); // the pages this step uses

  constructor(line, key, profile) {
    this.line = line;
    this.key = key;
    this.profile = profile;
  }

  tell(m) {
    if (!this.line.destroyed) this.line.write(JSON.stringify(m) + '\n');
  }

  async begin() {
    ({ sessionId: this.session } = await ask('Target.attachToBrowserTarget'));
    sessions.set(this.session, this);
    chats.add(this);
    const before = kept.get(this.key);
    kept.delete(this.key);
    this.before = before ? (await allTabs()).filter(t => before.has(t.targetId)) : [];
    for (const t of this.before) this.own.add(t.targetId);
  }

  end() {
    if (!chats.delete(this)) return;
    for (const [s, c] of sessions) if (c === this) sessions.delete(s);
    kept.set(this.key, this.own); // its tabs stay open: the user may still want to look at them
    if (kept.size > 200) kept.delete(kept.keys().next().value);
    ask('Target.detachFromTarget', { sessionId: this.session }).catch(() => {});
  }

  /** Something new that belongs to this chat. */
  take(t) {
    const tab = t.type === 'page' && !this.own.has(t.targetId) ? tabOf.get(t.targetId) : undefined;
    if (tab) this.adopt(tab).catch(() => {});
    this.own.add(t.targetId);
    this.tell({ method: 'Target.targetCreated', params: { targetInfo: t } });
  }

  adopt(tab) {
    this.own.add(tab.targetId);
    this.tell({ method: 'Target.targetCreated', params: { targetInfo: tab } });
    return ask('Target.attachToTarget', { targetId: tab.targetId, flatten: true }, this.session);
  }

  /** From Chrome, out of one of this chat's tabs. */
  event(m) {
    const { method, params } = m;
    if (method === 'Target.attachedToTarget') {
      const t = params.targetInfo;
      sessions.set(params.sessionId, this);
      if (!this.own.has(t.targetId) && t.type !== 'service_worker') {
        this.own.add(t.targetId);
        this.tell({ method: 'Target.targetCreated', params: { targetInfo: t } });
      }
      if (t.type === 'tab') this.tabSessions.set(params.sessionId, t.targetId);
      if (t.type === 'page') this.pages.get(this.tabSessions.get(m.sessionId))?.(t.targetId);
      const page = t.type === 'page' ? t.targetId : this.pageOf.get(m.sessionId);
      if (page) this.pageOf.set(params.sessionId, page);
    }
    if (m.sessionId === this.session) delete m.sessionId;
    this.tell(m);
    if (method === 'Target.detachedFromTarget') {
      sessions.delete(params.sessionId);
      for (const list of [this.tabSessions, this.pageOf, this.sizes]) list.delete(params.sessionId);
    }
  }

  /** From the chat. */
  request({ id, method, params = {}, sessionId, busy }) {
    if (busy !== undefined) {
      this.busy = busy;
      if (busy) return;
      for (const p of this.working) draw(p, 'rest');
      this.working.clear();
      return;
    }
    used = Date.now();
    const page = this.pageOf.get(sessionId);
    if (page && this.busy) { // the connector also asks the page things when nobody works, for example because the label is gone
      this.working.add(page);
      keepAwake(page);
    }
    const answer = m => this.tell({ id, sessionId, ...(m.error ? { error: m.error } : { result: m.result }) });
    const no = message => answer({ error: { code: -32000, message } });
    if (sessionId) {
      const go = () => {
        if (sessions.get(sessionId) !== this) no('Session with given id not found.');
        else if (beyond(method)) no(`${method} is not available in the user's own browser.`);
        else if (method === 'Page.captureScreenshot') this.picture(params, sessionId).then(result => answer({ result }), e => no(e.message));
        else toChrome(method, params, sessionId, answer);
        if (method === 'Emulation.setDeviceMetricsOverride') this.sizes.set(sessionId, params);
        if (method === 'Emulation.clearDeviceMetricsOverride') this.sizes.delete(sessionId);
      };
      if (page && method === 'Input.dispatchMouseEvent' && /^mouse(Moved|Pressed)$/.test(params.type)) point(page, params);
      return go();
    }
    const f = Object.hasOwn(allowed, method) ? allowed[method] : undefined;
    if (!f) no(`${method} is not available in the user's own browser.`);
    else f(this, params).then(result => answer({ result: result ?? {} }), e => no(e.message));
  }

  /**
   * A picture. Chrome finishes one only when the page draws once more, and a page in the background that stands still never does.
   * So its height changes by one line until the picture is there. For more than what is in view, it gets as tall as its content.
   */
  async picture({ captureBeyondViewport, ...params }, sessionId) {
    const page = this.pageOf.get(sessionId);
    const me = awake.get(page);
    if (me) me.pictures++; // from now on nothing is drawn there
    const lit = me && (await Promise.race([me.ready, pause(1000)])) && ghosts.has(page);
    if (lit) await Promise.race([mark(ask, page, me, 'hide'), pause(2500)]); // what only the user sees is not a part of the website
    const size = this.sizes.get(sessionId); // what the chat itself has set
    let now;
    const set = async more => {
      if (!now) {
        const { layoutViewport: dots, cssLayoutViewport: view, cssContentSize: page } = await ask('Page.getLayoutMetrics', {}, sessionId);
        const height = size?.height || Math.max(1, Math.round(view.clientHeight));
        const most = Math.floor(16_000 / (size?.deviceScaleFactor || dots.clientWidth / view.clientWidth || 1)); // Chrome draws no taller picture
        now = { deviceScaleFactor: 0, mobile: false, ...size, width: size?.width || Math.max(1, Math.round(view.clientWidth)), height: captureBeyondViewport ? Math.max(height, Math.min(most, Math.ceil(page.height))) : height };
      }
      await ask('Emulation.setDeviceMetricsOverride', { ...now, height: now.height + more }, sessionId);
    };
    try {
      if (page && params.clip?.scale < 1 && !size) {
        const { layoutViewport: dots, cssLayoutViewport: view } = await ask('Page.getLayoutMetrics', {}, sessionId);
        const { x, y, width, height, scale } = params.clip;
        const near = (a, b) => Math.abs(a - b) < 24; // scroll bars count differently
        if (near(x, view.pageX) && near(y, view.pageY) && near(width, view.clientWidth) && near(height, view.clientHeight)) {
          // A stream begins with what Chrome drew last, and the ghost may still be in that. This waits until all is drawn anew.
          if (lit) await Promise.race([ask('Page.captureScreenshot', { format: 'jpeg', quality: 1 }, sessionId).catch(() => {}), pause(1000)]);
          const small = await look(page, params, Math.round((width * scale * dots.clientWidth) / view.clientWidth)).catch(e => note(`a full-size picture instead: ${e.message}`));
          if (small) return small;
          captureBeyondViewport = false;
          delete params.clip;
        }
      }
      if (captureBeyondViewport) await set(0);
      const picture = ask('Page.captureScreenshot', params, sessionId);
      picture.catch(() => {});
      for (let i = 1; i < 80; i++) {
        const done = await Promise.race([picture, pause(i === 1 ? 400 : 200)]);
        if (done) return done;
        await set(i % 2);
      }
      throw new Problem(`${chrome.name} did not finish the picture.`);
    } finally {
      if (now) await ask(size ? 'Emulation.setDeviceMetricsOverride' : 'Emulation.clearDeviceMetricsOverride', size ?? {}, sessionId).catch(() => {});
      if (me && !--me.pictures && lit) mark(ask, page, me, 'show');
    }
  }

  mine(id) {
    if (!this.own.has(id)) throw new Error('No target with given id found');
  }
}

/** What a chat may ask Chrome as a whole. Everything else is refused. */
const allowed = {
  'Browser.getVersion': async c => await ask('Browser.getVersion', {}, c.session),
  'Extensions.getExtensions': async () => ({ extensions: [] }),
  'Target.getBrowserContexts': async c => ({ browserContextIds: [...c.contexts] }),
  'Target.setDiscoverTargets': async c => {
    c.tell({ method: 'Target.targetCreated', params: { targetInfo: { targetId: 'chrome', type: 'browser', title: '', url: '', attached: true, canAccessOpener: false } } });
  },
  'Target.setAutoAttach': async c => {
    for (const t of c.before.splice(0)) await c.adopt(t).catch(() => {});
  },
  'Target.getTargets': async (c, p) => ({ targetInfos: (await ask('Target.getTargets', p)).targetInfos.filter(t => c.own.has(t.targetId)) }),
  'Target.getTargetInfo': async (c, p) => (c.mine(p.targetId), await ask('Target.getTargetInfo', p)),
  'Target.attachToTarget': async (c, p) => (c.mine(p.targetId), await ask('Target.attachToTarget', { targetId: p.targetId, flatten: true }, c.session)),
  'Target.detachFromTarget': async (c, p) => {
    if (sessions.get(p.sessionId) === c) await ask('Target.detachFromTarget', { sessionId: p.sessionId }, c.session);
  },
  'Target.activateTarget': async (c, p) => (c.mine(p.targetId), await ask('Target.activateTarget', p)),
  'Target.closeTarget': async (c, p) => {
    c.mine(p.targetId);
    const all = (await ask('Target.getTargets')).targetInfos.filter(t => t.type === 'page');
    if (all.length < 2) await ask('Target.createTarget', { url: 'chrome://newtab/' }).catch(() => {}); // the very last tab would close Chrome
    return await ask('Target.closeTarget', p);
  },
  'Target.createBrowserContext': async c => {
    const r = await ask('Target.createBrowserContext', { disposeOnDetach: true }, c.session);
    c.contexts.add(r.browserContextId);
    return r;
  },
  'Target.disposeBrowserContext': async (c, p) => {
    if (c.contexts.delete(p.browserContextId)) await ask('Target.disposeBrowserContext', p, c.session);
  },
  'Target.createTarget': async (c, p) => {
    const own = c.contexts.has(p.browserContextId);
    const tabId = own
      ? (await ask('Target.createTarget', { url: 'about:blank', browserContextId: p.browserContextId, forTab: true }, c.session)).targetId
      : await openTab(c.profile, p.background !== false);
    const page = new Promise(done => c.pages.set(tabId, done));
    try {
      const tab = (await allTabs()).find(t => t.targetId === tabId) ?? { targetId: tabId, type: 'tab', title: '', url: 'about:blank', attached: false, canAccessOpener: false };
      await c.adopt(tab);
      const targetId = await Promise.race([page, pause(15_000)]);
      if (!targetId) throw new Error('The new tab did not answer.');
      return { targetId };
    } finally {
      c.pages.delete(tabId);
    }
  },
};

// ---------------------------------------------------------------- the pipe

const server = net.createServer(line => {
  let chat;
  let early = [];
  line.on('error', () => {});
  line.on('close', () => chat?.end());
  lines(line, async text => {
    const m = JSON.parse(text);
    if (early === undefined) return chat.request(m);
    if (!m.hello) return void early.push(m);
    used = Date.now();
    try {
      if (picked(m.profile)?.browser !== chrome.id) throw new Problem('switched off'); // also when nobody could find out whose chat it is
      const slow = setTimeout(() => line.write('{"hub":"waiting"}\n'), 700); // Chrome is asking the user
      try {
        await join();
      } finally {
        clearTimeout(slow);
      }
      const taken = [...chats].some(c => c.key === m.chat);
      const c = new Chat(line, taken ? `${m.chat} ${randomUUID()}` : m.chat, m.profile);
      await c.begin();
      chat = c;
      if (line.destroyed) return c.end();
      line.write('{"hub":"ready"}\n');
      const list = early;
      early = undefined;
      for (const x of list) c.request(x);
    } catch (e) {
      line.end(JSON.stringify({ hub: 'no', why: e.message }) + '\n');
      if (!chats.size && !joining) setTimeout(() => chats.size || joining || process.exit(0), 60_000).unref();
    }
  });
});

const written = () => fs.statSync(import.meta.filename, { throwIfNoEntry: false })?.mtimeMs;
const mine = written();

server.on('error', () => process.exit(0)); // there is one already
server.listen(chrome.pipe, () => note('started'));
setInterval(() => {
  const profiles = claudeProfiles(); // nothing while the manager is writing the file
  if (profiles) for (const c of chats) if (picked(c.profile, profiles)?.browser !== chrome.id) c.line.destroy(); // switched off in the manager means off at once
  const now = written();
  const on = now && (!profiles || profiles.some(p => picked(p.id, profiles)?.browser === chrome.id));
  const older = now !== mine && !chats.size; // an update came, and nobody needs this one at the moment
  if (on && !older && Date.now() - used < UNUSED) return;
  note(!on ? 'switched off, ending' : older ? 'a newer version is there, ending' : 'not used for hours, ending');
  process.exit(0);
}, 3000);
process.on('uncaughtException', e => note(`problem: ${e.stack}`));
process.on('unhandledRejection', e => note(`problem: ${e?.stack ?? e}`));
