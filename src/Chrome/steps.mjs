// Does several things in a tab with one call of Claude, because with every call Claude reads its whole chat again. The page is looked
// at before each step: when it is not as Claude expects it, the rest is not done. The answer says only what is new on the page.
import { arrange, busy, changes, clean, describe, frame, lines, pieces, spoken, state, walk, within, words } from './outline.mjs';
import { pause } from './shared.mjs';

const CALL = 60_000; // the longest a call may take
const APPEAR = 5000; // so long a thing may take to appear
const WORDS = 20_000; // and words that Claude waits for
const ENABLE = 3000; // so long it may be disabled
const CLEAR = 1500; // so long something may lie on top of it, like a window that is just closing
const FETCH = 2500; // so long the website may fetch something after a click
const SAVE = 6000; // or send something, because leaving the page before the end could break it off
const COMING = 4000; // so long "Loading…" is waited for
const LOAD = 15_000; // or another page
const CHECKED = 650; // so long after the last key many websites check what was filled in

const fields = new Set(['textbox', 'searchbox', 'combobox', 'checkbox', 'radio', 'switch', 'slider', 'spinbutton', 'listbox']);
const controls = new Set([...fields, 'button', 'link', 'tab', 'menuitem', 'menuitemcheckbox', 'menuitemradio', 'option', 'treeitem', 'toggle']);
const writes = new Set(['textbox', 'searchbox', 'combobox', 'spinbutton']);

/** The page is not as Claude expects it. Nothing more is done, and Claude hears why. */
class Stop extends Error {}
/** The page took the thing away between looking and clicking. */
class Gone extends Error {}

const plain = s => clean(s).toLowerCase().replace(/[^\p{L}\p{N}\p{M}]+/gu, ' ').trim() || clean(s).toLowerCase(); // a name may also be only a sign, like ×
const digits = s => s.replace(/\d+/g, '#');
const confirms = key => /(^|\+)(enter|space| )$/i.test(String(key));
const isDialog = n => /dialog/.test(n.role ?? '') || n.marks?.includes('modal');
const short = s => (s.length > 200 ? s.slice(0, 199) + '…' : s);
const says = n => `${n.role ? n.role + ' ' : ''}"${n.name.length > 60 ? n.name.slice(0, 59) + '…' : n.name}"`;

// ---------------------------------------------------------------- what Claude knows about a page

const memory = new WeakMap(); // page -> what it was like when Claude last heard of it

function knows(page) {
  if (!memory.has(page)) memory.set(page, { document: undefined, last: new Map(), all: new Map(), shown: new Map(), entries: new Set(), dialogs: new Set(), frame: new Set(), always: new Set() });
  return memory.get(page);
}

/** What stands around a thing in its entry of a list or table. It tells which one of several "Remove" it is. */
function around(n, up) {
  const entry = up.findLast(x => x.item);
  const all = entry ? words(entry) : '';
  return all.length < 900 && plain(all) !== plain(n.name) ? all : '';
}

const focusOf = root => [...pieces(root)].find(([n]) => n.marks.includes('focused'))?.[0];

/** Claude gets this text now. From here on this is what it knows. */
export function remember(page, root, text) {
  const m = knows(page);
  if (m.document !== root.id || m.all.size > 30_000) Object.assign(m, { document: root.id, all: new Map(), shown: new Map() });
  m.last = state(root);
  for (const [id, reads] of m.last) m.all.set(id, reads);
  if (m.frame.size > 5000) m.frame.clear();
  for (const reads of frame(root)) m.frame.add(reads);
  m.entries = new Set();
  m.dialogs = new Set();
  m.focus = focusOf(root)?.id;
  const given = new Set(text.match(/\b\d+_\d+\b/g));
  for (const [n, up] of pieces(root)) {
    const entry = around(n, up);
    if (entry) m.entries.add(entry);
    if (given.has(n.id)) m.shown.set(n.id, { role: n.role, name: n.name, entry });
    if (isDialog(n)) m.dialogs.add(n.id);
  }
}

// ---------------------------------------------------------------- which thing Claude means

/** A target is a uid, some words, or a line as the outline writes it. Words may also only look like such a line: Say "hello" now. */
function meant(target, root) {
  const t = clean(target);
  const uid = /^(\d+_\d+)(?=\s|$)/.exec(t)?.[1];
  if (uid) return { uid };
  const words = { name: t.replace(/^["'“](.+)["'”]$/, '$1') };
  const [, role, rest] = /^([a-z]+) "(.+)$/i.exec(t.replace(/" (value|checked|pressed)=".*$/, '"')) ?? [];
  if (!role || ![...pieces(root)].some(([n]) => n.role === role.toLowerCase())) return words;
  return { role: role.toLowerCase(), name: rest.replace(/…?"[^"]*$/, ''), words };
}

function byUid(look, { uid }, m) {
  const all = [...pieces(look.root)];
  const here = all.find(([n]) => n.id === uid);
  const was = m.shown.get(uid);
  if (!here && !look.raw.has(uid) && m.document !== undefined && m.document !== look.root.id) throw new Stop(`Another page was loaded, and ${uid}${was ? ` (${says(was)})` : ''} belongs to the one before.`);
  if (!was) return here ? [here] : look.raw.has(uid) ? [[{ id: uid, role: '', name: '', marks: [] }, []]] : undefined;
  if (here) {
    const entry = around(here[0], here[1]);
    const alike = digits(plain(here[0].name)) === digits(plain(was.name)); // like "Cart 1" for "Cart 0"
    if (alike && entry === was.entry) return [here];
    const twins = all.filter(([n, up]) => n.id !== uid && was.name && n.role === was.role && n.name === was.name && around(n, up) === was.entry);
    if (was.entry && twins.length === 1) return twins; // the page showed another entry in the old place
    if (!alike) throw new Stop(`${uid} is now ${says(here[0])}, no longer ${says(was)}.`);
    const now = new Set(plain(entry).split(' '));
    const before = new Set(plain(was.entry).split(' '));
    if (m.entries.has(entry) || [...now].filter(w => before.has(w)).length < 0.5 * Math.max(now.size, before.size)) throw new Stop(`The page changed, and ${uid} ${says(was)} belongs to another entry now: "${entry.slice(0, 120)}".`);
    return [here];
  }
  if (look.raw.has(uid)) return [[{ id: uid, ...was, marks: [] }, []]];
  const twins = all.filter(([n, up]) => was.name && n.role === was.role && n.name === was.name && around(n, up) === was.entry); // the page built it anew
  return twins.length ? twins : undefined;
}

/** Things with these words: what is called exactly so, then what starts so, then what contains it. What one can click comes first. */
async function byWords(look, { role, name }, inside, kind, isPointed) {
  const want = plain(name);
  const called = new Map();
  const nameOf = n => called.get(n) ?? (called.set(n, plain(n.name)), called.get(n));
  let all = [...pieces(look.root)].filter(([n]) => n.name && (!role || n.role === role) && (kind !== 'fill' || fields.has(n.role)));
  const modal = [...walk(look.root)].map(([n]) => n).findLast(n => n.marks.includes('modal'));
  if (modal && all.some(([n, up]) => up.includes(modal) && ` ${nameOf(n)} `.includes(` ${want} `))) all = all.filter(([, up]) => up.includes(modal)); // everything else is behind it
  if (inside) {
    // The smallest part of the page that has these words and the thing is the one that is meant.
    const w = plain(inside);
    const size = new Map();
    const has = x => (size.has(x) ? size.get(x) : (size.set(x, plain(`${x.name} ${words(x)}`).includes(w) ? words(x).length + 1 : 0), size.get(x)));
    const near = all.map(x => [x, has(x[1].findLast(p => p !== look.root && has(p)) ?? look.root)]).filter(([[n], s]) => s && ` ${nameOf(n)} `.includes(` ${want} `));
    const least = Math.min(...near.map(([, s]) => s));
    all = near.filter(([, s]) => s === least).map(([x]) => x);
  }
  const page = look.root.url?.split('#')[0];
  const address = n => {
    const url = look.raw.get(n.id)?.url;
    return url && url.split('#')[0] !== page && !/^javascript:/i.test(url) ? url : undefined;
  };
  const different = list => {
    const out = [];
    for (const x of list) {
      const url = address(x[0]);
      if (url && out.some(y => address(y[0]) === url)) continue; // the picture and the title of the same thing
      const i = out.findIndex(y => x[1].includes(y[2]));
      if (i >= 0) out[i] = x; // a button in a link
      else out.push(x);
    }
    return out;
  };
  const isControl = ([n]) => controls.has(n.role);
  const some = (test, control) => different(all.filter(x => isControl(x) === control && test(nameOf(x[0]))));
  const exact = some(s => s === want, true);
  if (exact.length) return exact;
  const texts = some(s => s === want, false);
  const tests = [s => s.startsWith(want + ' '), s => ` ${s} `.includes(` ${want} `), s => want.length > 2 && s.includes(want)];
  for (const test of tests) {
    const found = some(test, true);
    if (!found.length) continue;
    const pointed = [];
    for (const x of texts) if (await isPointed(x[0])) pointed.push(x); // some websites make a button of plain text
    return pointed.length ? pointed : found;
  }
  if (texts.length) return texts;
  for (const test of tests) {
    const found = some(test, false);
    if (found.length) return found;
  }
  return undefined;
}

// ---------------------------------------------------------------- can it be clicked

/** Runs in the page. Says what stands between the mouse and the thing, after bringing it into view. For a frame: at a place in it. */
function inTheWay(el, turn, fill, inner) {
  const up = n => (n.assignedSlot ?? (n.parentNode?.nodeType === 11 ? n.parentNode.host : n.parentNode));
  const chain = n => {
    const all = [];
    for (; n; n = up(n)) if (n.nodeType === 1) all.push(n);
    return all;
  };
  if (!el.isConnected) return { gone: true };
  if (el.localName === 'option') return {};
  if (el.matches(':disabled') || el.closest('[aria-disabled="true"]')) return { disabled: true };
  if (fill && (el.readOnly || el.getAttribute('aria-readonly') === 'true')) return { fixed: true };
  const view = el.ownerDocument.defaultView;
  const spot = () => {
    if (inner) {
      const r = el.getBoundingClientRect();
      const s = view.getComputedStyle(el);
      const [x, y] = [r.left + el.clientLeft + parseFloat(s.paddingLeft) + inner[0], r.top + el.clientTop + parseFloat(s.paddingTop) + inner[1]];
      return x >= 0 && y >= 0 && x < view.innerWidth && y < view.innerHeight ? [x, y] : undefined;
    }
    for (const r of el.getClientRects()) {
      const [x0, y0, x1, y1] = [Math.max(r.left, 0), Math.max(r.top, 0), Math.min(r.right, view.innerWidth), Math.min(r.bottom, view.innerHeight)];
      if (r.width > 2 && r.height > 2 && x1 - x0 > 1 && y1 - y0 > 1) return [(x0 + x1) / 2, (y0 + y1) / 2];
    }
    return undefined;
  };
  const cover = p => {
    let top = el.ownerDocument.elementFromPoint(...p);
    for (let x; (x = top?.shadowRoot?.elementFromPoint(...p)) && x !== top; ) top = x;
    if (!top) return undefined;
    const mine = chain(el);
    const its = chain(top);
    if (its.includes(el) || mine.includes(top)) return undefined;
    const does = 'a, button, label, summary, [role=button], [role=link], [role=tab], [role=menuitem], [role=option], [role=checkbox], [role=radio], [role=switch]';
    const [a, b] = [el.closest(does), top.closest(does)];
    if (a && a === b) return undefined;
    if ([...(el.labels ?? [])].some(l => its.includes(l)) || b?.control === el) return undefined;
    const both = mine.find(x => its.includes(x));
    const over = its[its.indexOf(both) - 1] ?? top;
    const [r, o] = [both, over].map(x => x?.getBoundingClientRect());
    // Something in the same small part, that does not reach beyond it, like a card that is a link as a whole.
    const near = r && !both.matches('html, body') && r.width * r.height < view.innerWidth * view.innerHeight * 0.35 && o.left > r.left - 9 && o.top > r.top - 9 && o.right < r.right + 9 && o.bottom < r.bottom + 9;
    return { cover: over, near: Boolean(near) };
  };
  let p = spot();
  let c = p && cover(p);
  if (!p || (c && turn > 0)) {
    if (!inner) el.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
    else if (!p) {
      const r = el.getBoundingClientRect();
      view.scrollBy({ left: r.left + inner[0] > view.innerWidth || r.left + inner[0] < 0 ? r.left + inner[0] - view.innerWidth / 2 : 0, top: r.top + inner[1] - view.innerHeight / 2, behavior: 'instant' });
    }
    p = spot();
    c = p && cover(p);
  }
  if (!c) return { at: p };
  const e = c.cover;
  const title = e.getAttribute('aria-label') || e.querySelector('h1, h2, h3, [role=heading]')?.innerText || e.innerText || '';
  return { ...c, title: title.trim().replace(/\s+/g, ' ').slice(0, 80), kind: e.localName + (e.id ? `#${e.id}` : e.classList[0] ? `.${e.classList[0]}` : '') };
}

/** Runs in the page. Whether what is typed would arrive in a field. */
function takesText() {
  let e = document.activeElement;
  while (e) {
    if (e.shadowRoot?.activeElement) e = e.shadowRoot.activeElement;
    else if (e.localName === 'iframe' && e.contentDocument?.activeElement && e.contentDocument.activeElement !== e.contentDocument.body) e = e.contentDocument.activeElement;
    else break;
  }
  if (!e) return false;
  return e.isContentEditable || e.localName === 'textarea' || e.localName === 'iframe' || e.localName === 'canvas' || e.ownerDocument.designMode === 'on' || /^(textbox|searchbox|combobox)$/.test(e.role ?? '') || (e.localName === 'input' && !/^(button|submit|reset|checkbox|radio|image|file|range|color)$/.test(e.type));
}

/** What the website fetches because of a step. */
function traffic(page) {
  const open = new Set();
  const site = url => /^https?:\/\/([^/:]+)/.exec(url)?.[1].split('.').slice(-2).join('.');
  const saves = r => r.method() !== 'GET' && site(r.url()) === site(page.url());
  const t = { any: false, loads: false, still: () => !open.size, wait: () => (t.loads ? LOAD : [...open].some(saves) ? SAVE : FETCH) };
  const start = r => {
    const load = r.isNavigationRequest() && r.frame() === page.mainFrame();
    if (!load && !/^(fetch|xhr)$/.test(r.resourceType())) return;
    open.add(r);
    t.any = true;
    t.loads ||= load;
  };
  const end = r => open.delete(r);
  const there = () => open.clear();
  const all = { request: start, requestfinished: end, requestfailed: end, domcontentloaded: there };
  for (const [k, f] of Object.entries(all)) page.on(k, f);
  t.stop = () => Object.entries(all).forEach(([k, f]) => page.off(k, f));
  return t;
}

// ---------------------------------------------------------------- the calls

const verbs = ['open', 'click', 'fill', 'type', 'press', 'hover', 'wait'];
const verb = step => verbs.find(v => step?.[v] !== undefined);
const moves = step => /^(back|forward|reload)$/i.test(clean(step?.open ?? ''));
const fresh = step => verb(step) === 'open' && !moves(step); // it may open a tab of its own
const name = step => {
  const v = verb(step);
  const what = clean(step[v]);
  return `${v} "${what.length > 60 ? what.slice(0, 59) + '…' : what}"`;
};

/** The single tools of the connector as steps. The others run as they are, and only what they say is made shorter. */
const alike = {
  click: a => [{ click: a.uid, double: a.dblClick }],
  hover: a => [{ hover: a.uid }],
  fill: a => [{ fill: a.uid, value: a.value }],
  fill_form: a => (a.elements ?? []).map(e => ({ fill: e.uid, value: e.value })),
  press_key: a => [{ press: a.key }],
  type_text: a => [{ type: a.text }, ...(a.submitKey ? [{ press: a.submitKey }] : [])],
  new_page: a => [{ open: a.url }],
  navigate_page: a => [{ open: a.type && a.type !== 'url' ? a.type : a.url }],
};
const others = new Set(['click_at', 'drag', 'upload_file', 'handle_dialog']);
export const answers = tool => tool === 'do_steps' || tool in alike || others.has(tool);

/** "run" uses a tool of the connector and says what came of it. "tabs" gives the tabs of this chat. */
export function doer(run, tabs) {
  const turns = new Map(); // tab -> the call that works there; the next one waits
  const cancelled = new Set();

  const asks = c => (c.page && !c.page.isClosed() ? c.page.getDialog() : undefined);

  /** What the page says itself, and the windows in front of it that Claude has not seen yet. */
  const tells = c => new Map([
    ...spoken(c.look.root).map(text => [text, `the page said: "${short(text)}"`]),
    ...[...walk(c.look.root)].map(([n]) => n).filter(n => isDialog(n) && !knows(c.page).dialogs.has(n.id)).map(n => [n.id, `this was open: "${short(words(n))}"`]),
  ]);

  /** The page as it is now. */
  async function look(c) {
    for (let i = 0; ; i++) {
      if (asks(c)) throw new Stop('The page asks something first.');
      const w = { give: true };
      const r = await Promise.race([run('take_snapshot', { pageId: c.pageId }, w), (async () => { while (!asks(c) && !w.tree) await pause(100); return {}; })()]);
      c.page = w.page ?? c.page;
      if (asks(c)) throw new Stop('The page asks something first.');
      if (w.tree) {
        const raw = new Map();
        const go = n => (n.id && raw.set(n.id, n), n.children?.forEach(go));
        go(w.tree);
        c.old = false;
        c.look = { root: arrange(w.tree), raw };
        for (const [key, said] of tells(c)) if (!c.heard.has(key)) c.heard.set(key, { said, step: c.done });
        return c.look;
      }
      if (c.page?.isClosed()) throw new Stop('The tab was closed.');
      if (i > 8) throw new Stop(r.text || 'The page cannot be read at the moment.');
      await pause(200); // another page is just coming
    }
  }

  async function locate(c, target, inside, kind) {
    const m = knows(c.page);
    if (!clean(target)) throw new Stop(`Say what to ${kind}: a uid or the words on it.`);
    for (const from = Date.now(); ; await pause(200)) {
      if (c.old || !c.look) await look(c);
      const goal = meant(target, c.look.root);
      const pointed = async n => {
        const h = await c.page.getElementByUid(n.id).catch(() => undefined);
        return h ? await h.evaluate(e => getComputedStyle(e).cursor === 'pointer').catch(() => false) : false;
      };
      const found = goal.uid ? byUid(c.look, goal, m) : ((await byWords(c.look, goal, inside, kind, pointed)) ?? (goal.words && (await byWords(c.look, goal.words, inside, kind, pointed))));
      if (found?.length === 1) {
        const [n, up] = found[0];
        for (const x of up) if (isDialog(x)) c.dialogs.add(x.id); // Claude knows about this one
        c.mine = new Set([n.id, ...up.filter(x => controls.has(x.role)).map(x => x.id)]);
        return n;
      }
      if (found) throw new Stop(`${goal.uid ? `The page was built anew. ${found.length} things are like ${goal.uid} now` : `${found.length} things have these words`}. Take one by its uid${goal.uid ? '' : ', or add "in" with words beside it'}:\n${lines(found.slice(0, 8)).join('\n')}${found.length > 8 ? `\n… ${found.length - 8} more` : ''}`);
      c.old = true;
      if (Date.now() - from > (goal.uid ? 1000 : APPEAR) || Date.now() > c.until) {
        if (goal.uid) throw new Stop(`${goal.uid}${m.shown.has(goal.uid) ? ` (${says(m.shown.get(goal.uid))})` : ''} is not on the page any more.`);
        const list = [...pieces(c.look.root)].filter(([n]) => (kind === 'fill' ? fields.has(n.role) : controls.has(n.role) && plain(goal.name).split(' ').some(w => w.length > 2 && plain(n.name).includes(w))));
        const front = [...walk(c.look.root)].map(([n]) => n).findLast(isDialog); // Claude may not think of it any more
        const window = front && m.dialogs.has(front.id) ? `\nThis is open in front of the page:\n${within(c.look.root, new Set([front.id]))}` : '';
        throw new Stop(`${kind === 'fill' ? 'No field' : 'Nothing'} here is called "${goal.name}"${inside ? ` in "${inside}"` : ''}.${list.length ? ` ${kind === 'fill' ? 'Fields' : 'Similar'}: ${lines(list.slice(0, 8)).join('; ')}` : ''}${window}`);
      }
    }
  }

  /** What lies on top of a thing, with its uids. */
  async function covering(c, h, r) {
    let text = '';
    try {
      const { node } = await c.page.pptrPage._client().send('DOM.describeNode', { objectId: h.remoteObject().objectId, depth: -1, pierce: true });
      const ids = new Set();
      const go = n => (ids.add(n.backendNodeId), [...(n.children ?? []), ...(n.shadowRoots ?? [])].forEach(go));
      go(node);
      const uids = new Set([...c.page.textSnapshot.idToNode].filter(([, n]) => ids.has(n.backendNodeId)).map(([id]) => id));
      text = within(c.look.root, uids) || within(c.look.root, new Set([...walk(c.look.root)].filter(([n]) => isDialog(n)).map(([n]) => n.id)));
    } catch { /* then without */ }
    return `${r.title ? `"${r.title}"` : `Something without a name (${r.kind})`} lies on top of it.${text ? `\n${text}` : ''}`;
  }

  /** Waits until nothing keeps the mouse from the thing. */
  async function reachable(c, n, fill = false) {
    const handle = await c.page.getElementByUid(n.id).catch(() => { throw new Gone(); });
    const ask = async (el, ...a) => {
      const h = await el.evaluateHandle(inTheWay, ...a);
      return [h, await h.evaluate(x => ({ ...x, cover: Boolean(x.cover) }))];
    };
    try {
      for (const from = Date.now(), turn = { n: 0 }; ; turn.n++) {
        let [h, r] = await ask(handle, turn.n, fill);
        for (let f = handle.frame; f?.parentFrame() && r.at; f = f.parentFrame()) {
          const owner = await f.frameElement().catch(() => undefined);
          if (!owner) break;
          await h.dispose().catch(() => {});
          [h, r] = await ask(owner, turn.n, false, r.at);
          await owner.dispose().catch(() => {});
        }
        const past = Date.now() - from;
        if (r.gone) throw new Gone();
        if (r.fixed) throw new Stop(`${says(n)} is read-only. If it opens something, click it.`);
        if (!r.disabled && !r.cover) return void (await h.dispose().catch(() => {}));
        if (r.disabled && past > ENABLE) throw new Stop(`${says(n)} is disabled.`);
        if (r.cover && past > CLEAR) {
          if (r.near) return;
          await look(c);
          const top = await h.getProperty('cover');
          throw new Stop(await covering(c, top, r));
        }
        await h.dispose().catch(() => {});
        await pause(120);
      }
    } catch (e) {
      if (/detached|context was destroyed|Cannot find context|not attached/i.test(e.message)) throw new Gone();
      throw e;
    } finally {
      await handle.dispose().catch(() => {});
    }
  }

  /** Uses a tool of the connector and waits for what the website does because of it. */
  async function use(c, tool, args = {}) {
    const before = new Set(tabs());
    const t = c.page && traffic(c.page.pptrPage);
    const w = { quiet: true };
    try {
      const r = await run(tool, { ...(tool !== 'new_page' && { pageId: c.pageId }), ...args }, w);
      c.page = w.page ?? c.page;
      c.old = true;
      if (r.error) {
        if (/no longer exists on the page|not found on page/.test(r.text)) throw new Gone();
        throw new Stop(r.text.replace(/^Failed to interact with the element with uid \S+ /, ''));
      }
      if (t && !/^(fill|hover)$/.test(tool)) {
        const from = Date.now();
        while (!t.still() && Date.now() - from < t.wait() && !asks(c) && !c.page.isClosed()) await pause(40);
        if (t.any && !asks(c) && !c.page.isClosed()) await c.page.createWaitForHelper(1, 1).waitForStableDom().catch(() => {});
      }
      if (t?.loads || (w.result?.navigatedToUrl && !w.result.sameDocument)) c.loaded = true;
      return r;
    } finally {
      t?.stop();
      for (const p of tabs()) if (!before.has(p) && p !== c.page && p.target.opener?.() === c.page?.target) c.opened.push(p);
    }
  }

  const doing = {
    async open(c, step) {
      const open = clean(step.open);
      const url = /^[a-z][a-z\d+.-]*:/i.test(open) && !/^[^/:]+:\d+(\/|$)/.test(open) ? open : `${/^(localhost|127\.)/.test(open) ? 'http' : 'https'}://${open}`;
      const r = await use(c, ...(moves(step) ? ['navigate_page', { type: open.toLowerCase() }] : c.pageId === undefined ? ['new_page', { url }] : ['navigate_page', { type: 'url', url }]));
      const failed = /^Unable to (navigate|reload).*$/m.exec(r.text)?.[0];
      c.pageId = c.page?.id ?? c.pageId;
      if (failed) throw new Stop(failed);
      c.loaded = false; // what comes now is meant for this page
      c.mine = undefined;
    },
    async click(c, { click, double, in: inside }) {
      const n = await locate(c, click, inside, 'click');
      await reachable(c, n);
      await use(c, 'click', { uid: n.id, ...(double && { dblClick: true }) });
    },
    async hover(c, { hover, in: inside }) {
      const n = await locate(c, hover, inside, 'hover');
      await reachable(c, n);
      await use(c, 'hover', { uid: n.id });
    },
    async fill(c, { fill, value: given, in: inside }) {
      if (given === undefined) throw new Stop('Say the value.');
      const n = await locate(c, fill, inside, 'fill');
      await reachable(c, n, true);
      const raw = c.look.raw.get(n.id);
      let value = String(given);
      if (/^(checkbox|radio|switch|menuitemcheckbox|menuitemradio)$/.test(n.role)) value = String(!/^(false|no|off|0|)$/i.test(value.trim()));
      const choices = n.role === 'combobox' ? (raw.children ?? []).filter(x => x.role === 'option').map(x => x.name ?? '') : [];
      if (choices.length && !choices.includes(value)) {
        const w = plain(value);
        const fits = [x => plain(x) === w, x => plain(x).startsWith(w), x => plain(x).includes(w)].map(f => choices.filter(f)).find(x => x.length) ?? [];
        if (fits.length !== 1) throw new Stop(`${says(n)} has ${fits.length ? `several choices like "${value}": ${fits.slice(0, 12).join(', ')}` : `no "${value}". Its choices: ${choices.slice(0, 20).join(', ')}${choices.length > 20 ? ` and ${choices.length - 20} more` : ''}`}.`);
        value = fits[0];
      }
      await use(c, 'fill', { uid: n.id, value });
      if (asks(c) || c.loaded) return;
      c.filled.add(n.id);
      c.filledAt = Date.now();
      if (writes.has(n.role) && !choices.length && value) {
        const h = await c.page.getElementByUid(n.id).catch(() => undefined);
        const now = await h?.evaluate(e => (e.isContentEditable ? e.innerText : e.value)).catch(() => undefined);
        await h?.dispose().catch(() => {});
        if (now === '') throw new Stop(`${says(n)} is still empty: the page did not take the text.`);
      }
    },
    async type(c, { type }) {
      if (!(await c.page.pptrPage.evaluate(takesText).catch(() => true))) throw new Stop('No field has the cursor, so the text would go nowhere. Click into the field first, or use fill.');
      await use(c, 'type_text', { text: String(type) });
      c.typed = true;
    },
    async press(c, { press }) {
      const key = String(press);
      if (confirms(key)) {
        await look(c);
        const f = focusOf(c.look.root);
        const chosen = c.mine ?? new Set([knows(c.page).focus]);
        if (f && controls.has(f.role) && !writes.has(f.role) && !chosen.has(f.id)) throw new Stop(`${key} would press ${f.id} ${says(f)}. The page put the focus there, not these steps.`);
        const strange = [...walk(c.look.root)].map(([n]) => n).find(n => isDialog(n) && !c.dialogs.has(n.id) && !(f && c.typed && [...walk(n)].some(([x]) => x.id === f.id)));
        if (strange) throw new Stop(`${says(strange)} opened, and ${key} could confirm something in it.`);
      }
      await use(c, 'press_key', { key: key === ' ' ? 'Space' : key });
      if (!confirms(key) && !asks(c) && !c.page.isClosed()) {
        await look(c);
        const f = focusOf(c.look.root);
        c.mine = new Set(f ? [f.id] : []); // this key moved the focus there, so Claude meant it
        c.old = true;
      }
    },
    async wait(c, { wait }) {
      const w = plain(wait);
      for (const from = Date.now(); ; await pause(250)) {
        await look(c);
        if (plain(words(c.look.root)).includes(w)) return;
        if (Date.now() - from > WORDS || Date.now() > c.until) throw new Stop(`"${clean(wait)}" did not come within ${Math.round((Date.now() - from) / 1000)} seconds.`);
      }
    },
  };

  /** Reasons to stop before a step, because the one before it did something Claude could not know. */
  async function before(c, step) {
    const v = verb(step);
    if (cancelled.has(c.id)) throw new Stop('The call was cancelled.');
    if (Date.now() > c.until) throw new Stop('The call took longer than a minute.');
    if (!v) throw new Stop(`A step needs one of ${verbs.join(', ')}.`);
    const more = verbs.filter(x => step[x] !== undefined);
    if (more.length > 1) throw new Stop(`A step does one thing, this one has ${more.join(' and ')}. Make ${more.length} steps of it.`);
    if (asks(c)) throw new Stop('The page asks something first.');
    if (c.page?.isClosed()) throw new Stop('The tab was closed.');
    if (c.opened.length) throw new Stop('A new tab opened, and the next step may be meant for it.');
    if (v === 'open' && c.done && c.old) await look(c); // what the page says now would be lost
    if (!c.filled.size || !(v === 'click' || (v === 'press' && confirms(step.press)))) return;
    await pause(Math.max(0, c.filledAt + CHECKED - Date.now()));
    const wrong = async () => {
      await look(c);
      return [...pieces(c.look.root)].map(([n]) => n).find(n => c.filled.has(n.id) && n.marks.includes('invalid'));
    };
    let bad = await wrong();
    if (!bad) return;
    // Many pages look at a field again only when one leaves it.
    const h = await c.page.getElementByUid(bad.id).catch(() => undefined);
    await h?.evaluate(e => (e.blur(), new Promise(done => setTimeout(done, 250)))).catch(() => {});
    if (v === 'press') await h?.evaluate(e => e.focus()).catch(() => {});
    await h?.dispose().catch(() => {});
    bad = await wrong();
    if (bad) throw new Stop(`The page does not accept ${bad.id} ${says(bad)} as it is filled in.`);
  }

  /** What Claude gets to know about the page after the steps. */
  async function news(c, find) {
    const m = knows(c.page);
    const isNew = () => m.document !== c.look.root.id;
    const read = () => (isNew() ? undefined : changes(c.look.root, m.last, m.all));
    await look(c);
    for (let i = 0; i < 16 && isNew() && !c.look.root.kids.length; i++) await pause(300), await look(c); // its scripts still build it
    let text = read();
    for (const more of [300, 700]) {
      if (text !== '' || !c.acted) break;
      await pause(more);
      await look(c);
      text = read();
    }
    // "Loading…" says nothing, what comes then does. A website that always says so somewhere is waited for only once.
    const signs = () => busy(c.look.root).filter(s => !m.always.has(s));
    for (const from = Date.now(); signs().length && Date.now() - from < COMING; text = read()) await pause(250), await look(c);
    for (const s of signs()) m.always.add(s);
    if (find) text = describe(c.look.root, { find });
    text ??= describe(c.look.root, { first: true, known: m.frame });
    remember(c.page, c.look.root, text);
    return text || 'Nothing changed on the page.';
  }

  async function answer(c, head, { find, picture, close } = {}) {
    const out = [head];
    const at = out.push('') - 1;
    const content = [];
    for (const p of c.opened) {
      for (let i = 0; i < 20 && /^(about:blank)?$/.test(p.target.url()); i++) await pause(50);
      out.push(`A new tab opened: page ${p.id}, ${p.target.url()}`);
    }
    try {
      if (c.page && !c.page.isClosed() && !asks(c)) out.push(await news(c, find));
      if (picture && c.page && !c.page.isClosed() && !asks(c)) content.push(...(await run('take_screenshot', { pageId: c.pageId }, {})).images);
    } catch (e) {
      if (!asks(c)) out.push(e.message);
    }
    // What was there for a moment between two steps, like "Saved" or a question, and is gone now.
    const now = c.look ? tells(c) : new Map();
    out[at] = [...c.heard].filter(([key, { step }]) => step && step < c.done && !now.has(key)).slice(-3).map(([, { said, step }]) => `After step ${step} ${said}`).join('\n');
    const d = asks(c);
    if (close && !c.stopped && !d && c.page && !c.page.isClosed()) {
      const r = await run('close_page', { pageId: c.pageId }, {});
      out.push(r.error ? r.text : 'The tab is closed now.');
    }
    if (d) out.push(`The page asks (${d.type()}): "${clean(d.message()).slice(0, 400)}". Answer with handle_dialog.`);
    return { content: [{ type: 'text', text: out.filter(Boolean).join('\n') }, ...content] };
  }

  /** Which tab it is about, when Claude does not say it. */
  async function tab(c, first) {
    if (c.pageId === undefined && fresh(first)) return;
    if ((c.page = tabs().find(p => p.id === c.pageId))) return;
    const list = await run('list_pages', {}, {}); // the connector lets this wait for whatever goes on in another tab
    if (list.error) throw new Error(list.text);
    const all = tabs();
    if (c.pageId === undefined && all.length === 1) c.pageId = all[0].id;
    c.page = all.find(p => p.id === c.pageId);
    if (c.page) return;
    throw new Error(!all.length ? 'No tab of yours is open. Open one first.' : `${c.pageId === undefined ? 'Say which tab with pageId' : `Tab ${c.pageId} is not open`}. Yours:\n${list.text.replace(/^#.*\n/, '')}`);
  }

  async function work(id, tool, a) {
    const steps = tool === 'do_steps' ? a.steps : alike[tool]?.(a);
    const c = { id, pageId: tool === 'new_page' ? undefined : a.pageId, until: Date.now() + CALL, opened: [], filled: new Set(), dialogs: new Set(), heard: new Map(), done: 0 };
    if (steps && !(Array.isArray(steps) && steps.length)) throw new Error('steps is a list with at least one step.');
    await tab(c, steps?.[0]);
    const opens = c.pageId === undefined;
    if (c.page) c.dialogs = new Set(knows(c.page).dialogs);
    let why;
    try {
      if (!steps) {
        await use(c, tool, Object.fromEntries(Object.entries(a).filter(([k]) => k !== 'pageId')));
        c.done = 1;
      }
      for (const step of steps ?? []) {
        await before(c, step);
        const v = verb(step);
        for (let i = 0; ; i++) {
          try {
            await doing[v](c, step);
            break;
          } catch (e) {
            if (!(e instanceof Gone)) throw e;
            if (i > 2) throw new Stop('The page keeps changing it.');
            c.old = true; // it was taken away before anything was done, so this is a second look and no second click
          }
        }
        c.done++;
      }
    } catch (e) {
      if (!(e instanceof Stop) && !c.page) throw e;
      why = e.message;
    }
    c.stopped = why !== undefined;
    c.acted = !steps || /^(click|press|type|hover)$/.test(verb(steps[Math.max(0, c.done - 1)]) ?? '');
    if (!c.page) throw new Error(why); // it could not even be opened
    const many = steps?.length > 1;
    const where = opens ? ` in tab ${c.pageId}` : '';
    const head = why === undefined ? (many ? `Done: ${steps.length} steps${where}.` : `Done${where}.`)
      : many ? `Done: ${c.done} of ${steps.length} steps${where}. Step ${c.done + 1}, ${name(steps[c.done])}, was not done: ${why}` : `Not done: ${why}`;
    return await answer(c, head, tool === 'do_steps' ? a : {});
  }

  return {
    async call(id, tool, a = {}) {
      const key = tool === 'new_page' || (tool === 'do_steps' && a.pageId === undefined && fresh(a.steps?.[0])) ? undefined : (a.pageId ?? 'the only one');
      const turn = (key === undefined ? Promise.resolve() : (turns.get(key) ?? Promise.resolve())).then(() => work(id, tool, a));
      if (key !== undefined) turns.set(key, turn.catch(() => {}));
      try {
        return await turn;
      } catch (e) {
        return { isError: true, content: [{ type: 'text', text: e.message }] };
      } finally {
        cancelled.delete(id);
      }
    },
    cancel: id => cancelled.add(id),
  };
}
