// Google's connector for one chat, joined to the shared connection instead of a browser of its own.
// Loaded only when the chat uses the browser for the first time.
import { AsyncLocalStorage } from 'node:async_hooks';
import { spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { arrange, describe } from './outline.mjs';
import { Problem, browser, connector, here, lines, pause, picked } from './shared.mjs';
import { answers, doer, remember } from './steps.mjs';

const part = name => import(pathToFileURL(path.join(connector, name)).href);
await part('utils/polyfill.js');
const { BrowserManager } = await part('BrowserManager.js');
const { ConfigParser } = await part('config/ConfigParser.js');
const { SnapshotFormatter } = await part('formatters/SnapshotFormatter.js');
const { McpContext } = await part('McpContext.js');
const { McpPage } = await part('McpPage.js');
const { McpResponse } = await part('McpResponse.js');
const { McpServer } = await part('index.js');
const { TextSnapshot } = await part('TextSnapshot.js');
const { WaitForHelper } = await part('utils/WaitForHelper.js');
const { loadBrowser } = await part('third_party/index.js');
const { VERSION } = await part('version.js');

const off = 'No browser is picked for this Claude profile. The user can pick one in Claude Profile Manager, under Settings, "Use my browser".';
const texts = ({ name, address }) => ({
  closed: `${name} is closed. Ask the user to open it, then try again.`,
  off: `${name} does not let Claude in yet. The user has to do this once: open ${address} in ${name} (paste it into the address bar) and tick "Allow remote debugging for this browser instance". Tell them, then try again.`,
  waiting: `${name} is asking the user "Allow remote debugging?". Tell the user to click Allow in the ${name} window, then call this tool again. It then waits up to a minute for the click.`,
  refused: `${name} did not let Claude in: its question "Allow remote debugging?" was answered with Cancel, or closed. Ask the user before you try again, and tell them to click Allow.`,
  'switched off': off,
});

/** The way to the shared connection. The first chat starts it. */
async function reach({ id, name, pipe }) {
  for (let i = 0; i < 120; i++) {
    const line = await new Promise(done => {
      const s = net.connect(pipe, () => done(s));
      s.on('error', () => done(undefined));
    });
    if (line) return line;
    if (i === 0) {
      const env = Object.fromEntries(Object.entries(process.env).filter(([k]) => !/^(CLAUDE|ANTHROPIC)/i.test(k)));
      spawn(process.execPath, [path.join(here, 'hub.mjs'), 'start', id], { detached: true, stdio: 'ignore', windowsHide: true, cwd: os.homedir(), env }).unref();
    }
    await pause(60);
  }
  throw new Problem(`The connection to ${name} did not start. Try again.`);
}

/** Takes the place of the part that starts a browser in Google's connector. */
class SharedBrowser {
  #browser;
  #which; // the user's browser it belongs to
  #joining;
  #asked = false;
  #line;
  #busy = false;
  #profile;
  #key = process.env.CLAUDE_CODE_SESSION_ID ?? randomUUID(); // a chat that comes back finds its tabs again

  constructor(profile) {
    this.#profile = profile;
  }

  /** Tells the shared connection when Claude waits for a step, so the tab stays awake and shows it. */
  set busy(now) {
    if (now === this.#busy) return;
    this.#busy = now;
    this.#line?.write(JSON.stringify({ busy: now }) + '\n');
  }

  async ensureBrowser(deadline = performance.now() + 60_000) {
    if (this.#browser?.connected && this.#which === picked(this.#profile)?.browser) return this.#browser;
    this.#joining ??= this.#join(deadline).finally(() => (this.#joining = undefined));
    return await this.#joining;
  }

  async #join(deadline) {
    await this.close(); // another browser may have been picked meanwhile
    const pick = picked(this.#profile);
    if (!pick) throw new Problem(off);
    const mine = browser(pick.browser);
    const say = texts(mine);
    const { puppeteer } = await loadBrowser();
    puppeteer.setFollowSymlinks(false);
    const line = await reach(mine);
    const transport = { send: text => line.write(text + '\n'), close: () => line.destroy() };
    line.on('close', () => transport.onclose?.());
    line.on('error', () => {});
    try {
      await new Promise((ok, no) => {
        let ready = false;
        let timer;
        // The first time Claude should tell the user at once what to click. After that the call waits for the click.
        const wait = ms => (clearTimeout(timer), (timer = setTimeout(() => no(new Problem(say.waiting)), ms)));
        wait(this.#asked ? Math.max(3000, deadline - performance.now() - 2500) : 12_000);
        lines(line, text => {
          if (ready) return void transport.onmessage?.(text);
          const m = JSON.parse(text);
          if (m.hub === 'waiting' && !this.#asked) {
            this.#asked = true;
            wait(3000);
          } else if (m.hub === 'ready' || m.hub === 'no') {
            clearTimeout(timer);
            ready = m.hub === 'ready';
            this.#asked = false;
            if (ready) ok();
            else no(new Problem(say[m.why] ?? m.why));
          }
        });
        line.on('close', () => no(new Problem(say.closed)));
        line.write(JSON.stringify({ hello: 1, chat: this.#key, profile: this.#profile }) + '\n');
      });
      this.#line = line;
      if (this.#busy) line.write('{"busy":true}\n');
      const joined = await puppeteer.connect({ transport, targetFilter: BrowserManager.makeTargetFilter(false), defaultViewport: null, handleDevToolsAsPage: true });
      joined.wsEndpoint = () => 'ws://127.0.0.1/'; // so that files are treated as files on this PC
      this.#which = pick.browser;
      return (this.#browser = joined);
    } catch (e) {
      line.destroy();
      throw e;
    }
  }

  abandonPendingAttempt() {
    this.#joining = undefined;
    void this.close();
  }

  async close() {
    const joined = this.#browser;
    this.#browser = undefined;
    await joined?.disconnect().catch(() => {});
  }
}

// Google's connector keeps the last page open, because closing it would end a browser of its own. Here it is one tab among the user's.
McpContext.prototype.closePage = async function (id) {
  await this.getPageById(id).close();
};

// Google's connector writes out a whole page, up to a hundred thousand characters. Claude gets a short outline of it instead, made
// from everything the connector knows. Only a file still gets the whole text.
const wish = new AsyncLocalStorage(); // what this call of Claude asks of the page
const whole = SnapshotFormatter.prototype.toString;
SnapshotFormatter.prototype.toString = function () {
  const w = wish.getStore();
  if (!w || w.filePath) return whole.call(this);
  if (w.give) return (w.tree = this.toJSON()), '';
  const root = arrange(this.toJSON());
  const text = describe(root, w);
  if (w.page) remember(w.page, root, text);
  return text;
};
const { create } = TextSnapshot;
const choices = n => n.children.flatMap(c => (c.role === 'option' ? [c] : choices(c)));
TextSnapshot.create = async (page, options) => {
  if (!wish.getStore() || wish.getStore().filePath) return await create.call(TextSnapshot, page, options);
  const s = await create.call(TextSnapshot, page, { ...options, verbose: true });
  // The connector looks for the choices of a list right below it. In the full structure there are some steps between, and groups.
  for (const n of s.idToNode.values()) if (n.role === 'combobox') n.children = n.children.flatMap(c => (c.role === 'MenuListPopup' ? choices(c) : [c]));
  return s;
};

// For the calls that steps.mjs makes: the tabs of this chat, and what a step led to. They need no list of all tabs each time.
let context;
const made = McpContext.create;
McpContext.create = (...a) => (context = made.apply(McpContext, a));
for (const k of ['attachWaitForResult', 'setIncludePages']) {
  const first = McpResponse.prototype[k];
  McpResponse.prototype[k] = function (x) {
    const w = wish.getStore();
    if (w && k === 'attachWaitForResult') w.result = x;
    if (!w?.quiet) first.call(this, x);
  };
}

// Some websites load for a long time, or never finish. The connector gave up after ten seconds and closed the tab again.
// This waits until the page is there, and a while longer for its pictures and scripts. Then Claude gets it as it is.
const LOADING = 6000;
function patient(page) {
  for (const go of ['goto', 'reload', 'goBack', 'goForward']) {
    const first = page[go].bind(page);
    page[go] = async (...a) => {
      const last = go === 'goto' ? 1 : 0;
      a[last] = { ...a[last], timeout: a[last]?.timeout || 30_000 };
      let there = false;
      let over = false;
      const seen = () => (there = true);
      page.once('domcontentloaded', seen);
      const all = first(...a).finally(() => (over = true));
      all.catch(() => {}); // it may still fail when nobody waits any more
      const enough = async () => {
        for (const from = Date.now(); !over && !(there && Date.now() - from > LOADING); ) await pause(50);
      };
      try {
        await Promise.race([enough(), all]);
        return over ? await all : null;
      } finally {
        page.off('domcontentloaded', seen);
      }
    };
  }
}

// Longer texts and texts for an editor (mails, chats) were put into the page from behind. Many editors do not notice that, or add
// them to what was there. This replaces what is there and types, as a person does.
let fill;
async function typed(value, options) {
  const line = /[\r\n]/.test(value);
  const long = String(value).length >= 100;
  if (typeof value !== 'string') return await fill.call(this, value, options);
  const handle = await this.waitHandle(options);
  try {
    await handle.scrollIntoView();
    await handle.focus();
    const old = await handle.evaluate((el, line, long) => {
      if (!el.contains(el.getRootNode().activeElement) && !el.getRootNode().activeElement?.contains(el)) return undefined;
      if (el.isContentEditable) return el.innerText.trim() ? 'text' : 'nothing';
      const field = el instanceof HTMLTextAreaElement ? line || long : el instanceof HTMLInputElement && long && /^(text|search|url|tel|password)$/.test(el.type);
      if (!field || el.disabled || el.readOnly) return undefined;
      el.select();
      return el.value ? 'selected' : 'nothing';
    }, line, long);
    if (!old) return await fill.call(this, value, options);
    const { keyboard } = handle.frame.page();
    if (old === 'text') {
      await keyboard.down('Control');
      await keyboard.press('KeyA');
      await keyboard.up('Control');
    }
    if (old !== 'nothing' && !value) await keyboard.press('Backspace');
    for (const [i, text] of value.split(/\r?\n/).entries()) {
      options?.signal?.throwIfAborted();
      if (i) {
        await keyboard.down('Shift'); // Enter alone would send it in a chat
        await keyboard.press('Enter');
        await keyboard.up('Shift');
      }
      if (text) await (long ? keyboard.sendCharacter(text) : keyboard.type(text));
    }
  } finally {
    await handle.dispose().catch(() => {});
  }
}

const { init } = McpPage.prototype;
McpPage.prototype.init = async function (options) {
  const w = wish.getStore();
  if (w) w.page = this;
  await init.call(this, options);
  const page = this.pptrPage;
  if (Object.hasOwn(page, 'goto')) return;
  patient(page);
  // The connector forgot the uid of everything that was away for a moment, for example behind a dialog. Then Claude's uids were wrong.
  const uids = this.uniqueBackendNodeIdToMcpId;
  uids.delete = k => uids.size > 50_000 && Map.prototype.delete.call(uids, k);
  if (fill) return;
  let locator = Object.getPrototypeOf(page.locator('body'));
  while (!Object.hasOwn(locator, 'fill')) locator = Object.getPrototypeOf(locator);
  ({ fill } = locator);
  locator.fill = typed;
};

// After every step the connector waits until the page is still. On a page that never is, like one with a video, that took three seconds.
const still = WaitForHelper.prototype.waitForStableDom;
WaitForHelper.prototype.waitForStableDom = function () {
  return Promise.race([still.call(this), pause(1000)]);
};

// It adds the errors of the website's own scripts to its answers. They are noise here; list_console_messages has them.
McpResponse.prototype.includeConsoleErrorsFrom = () => {};

/** What a call says beyond what Google's connector understands. */
function wishes({ name, arguments: a = {} }) {
  if (name === 'wait_for') return { waited: a.text };
  if (name !== 'take_snapshot') return {};
  const { uid, find, text, from } = a;
  for (const k of ['uid', 'find', 'text', 'from']) delete a[k];
  return a.filePath ? { filePath: a.filePath } : { uid, find, text, from };
}

const WIDEST = 1280; // of a picture. More costs more and does not help Claude to see better.

/** Starts the connector. What it says goes to "out"; the function that comes back takes what Claude Code says. */
export async function start(profile, out) {
  const options = ['--no-usage-statistics', '--no-performance-crux', '--redact-network-headers', '--background-new-pages', '--experimental-vision', '--screenshot-format=jpeg', '--screenshot-quality=80', `--screenshot-max-width=${WIDEST}`];
  const env = { ...process.env, CHROME_DEVTOOLS_MCP_NO_CONFIG_DISCOVERY: '1' };
  const config = new ConfigParser(VERSION, [process.execPath, import.meta.filename, ...options], env, false).parseConfig();
  const shared = new SharedBrowser(profile);
  const server = await McpServer.from(config, { browserManager: shared });
  const mine = new Map(); // calls from here, not from Claude
  const steps = new Set(); // calls of Claude that are not done yet
  const over = id => (steps.delete(id), (shared.busy = steps.size > 0));
  const transport = { start: async () => {}, send: async m => (over(m.id), (mine.get(m.id) ?? out)(m)), close: async () => {} };
  await server.connect(transport);
  let n = 0;
  const run = (name, args, wanted = {}) =>
    new Promise(done => {
      const id = `own ${++n}`;
      mine.set(id, m => {
        mine.delete(id);
        const all = m.result?.content ?? [];
        done({ text: m.error?.message ?? all.filter(x => x.type === 'text').map(x => x.text).join('\n'), error: Boolean(m.error || m.result?.isError), images: all.filter(x => x.type === 'image') });
      });
      wish.run(wanted, () => transport.onmessage({ jsonrpc: '2.0', id, method: 'tools/call', params: { name, arguments: args } }));
    });
  const engine = doer(run, () => context?.getPages().filter(p => !p.isClosed()) ?? []);
  return async m => {
    const a = m.params?.arguments;
    if (m.method === 'notifications/cancelled') over(m.params?.requestId), engine.cancel(m.params?.requestId);
    if (m.method !== 'tools/call') return void transport.onmessage(m);
    steps.add(m.id);
    shared.busy = true;
    if (/^list_(network_requests|console_messages)$/.test(m.params.name) && a) a.pageSize ??= 30;
    if (m.params.name === 'click_at' && a) {
      // Claude counts in the picture it got, the browser in the page. The picture is smaller.
      const r = await run('evaluate_script', { pageId: a.pageId, function: '() => innerWidth / Math.min(' + WIDEST + ', innerWidth * devicePixelRatio)', waitForStableDom: false });
      const scale = Number(/^[\d.]+$/m.exec(r.text)?.[0]) || 1;
      for (const k of ['x', 'y']) if (typeof a[k] === 'number') a[k] = Math.round(a[k] * scale);
    }
    if (answers(m.params.name)) {
      const result = await engine.call(m.id, m.params.name, a);
      over(m.id);
      return void out({ jsonrpc: '2.0', id: m.id, result });
    }
    wish.run(wishes(m.params), () => transport.onmessage(m));
  };
}
