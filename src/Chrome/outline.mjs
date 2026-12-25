// Turns what Google's connector knows about a page into a short text, because Claude pays for every word it reads.
// Nothing gets lost silently: where something is left out, a line says how much and where to look.

const MOST = 5500; // characters of a page
const PART = 9000; // of one part of it that Claude asked for
const FIRST = 2500; // of a page that just came
const NEW = 1200; // of what is new on a page
const READ = 8000; // of plain text
const MENU = 160; // of a menu, when it is in one line
const AROUND = 180; // of a paragraph, before and after the words that were looked for
const ITEM = 420; // so much of an entry in a list is worth showing

const plain = new Set(['none', 'generic', 'ignored', 'presentation', 'Section', 'LayoutTable', 'LayoutTableRow', 'LayoutTableCell', 'list', 'rowgroup', 'paragraph', 'listitem', 'row', 'group', 'LabelText', 'article', 'figure', 'term', 'definition', 'DescriptionList', 'DescriptionListTerm', 'DescriptionListDetail', 'cell', 'gridcell', 'strong', 'emphasis', 'code', 'time', 'mark', 'superscript', 'subscript', 'Abbr', 'blockquote', 'treegrid', 'feed']);
const items = new Set(['listitem', 'row', 'article', 'LayoutTableRow', 'treeitem', 'option', 'figure']);
const nothing = new Set(['LineBreak', 'InlineTextBox', 'separator', 'splitter', 'ListMarker', 'caption-placeholder']);
const names = { RootWebArea: 'page', image: 'image', img: 'image', contentinfo: 'footer', banner: 'header', complementary: 'aside', columnheader: 'column', Iframe: 'frame', DisclosureTriangle: 'toggle', textbox: 'textbox', PluginObject: 'object' };

const fields = new Set(['textbox', 'searchbox', 'combobox', 'spinbutton']);
const does = new Set(['button', 'link', 'checkbox', 'radio', 'switch', 'tab', 'menuitem', 'option']);
const speaks = new Set(['alert', 'status', 'log', 'timer', 'note']);
const around = new Set(['header', 'navigation', 'footer', 'aside', 'menubar']); // what a website has on all its pages

const clean = s => String(s ?? '').replace(/[\u200B-\u200F\u2060\uFEFF\uE000-\uF8FF\u00AD]/g, '').replace(/\s+/g, ' ').trim();
const letters = s => clean(s).replace(/[\s"'.,:;|·•–—-]/g, '').toLowerCase();
const isText = n => n.role === '' && !n.kids.length;
/** There is something in it to click or fill in, besides links. */
const acts = n => (n.role !== 'link' && (does.has(n.role) || fields.has(n.role) || n.role === 'slider')) || n.kids.some(acts);
const only = /^[\s|·•,.;:()[\]/\\–—-]*$/; // nothing but signs between other things

/** What is worth knowing about a control, besides its name. */
function marks(n) {
  const all = [];
  if (n.role === 'heading' && n.level) all.push(String(n.level));
  const value = clean(n.value ?? n.valuetext);
  if (value && letters(value) !== letters(n.name)) all.push(`value="${value.slice(0, 200)}"`);
  for (const k of ['checked', 'pressed', 'selected', 'disabled', 'required', 'readonly', 'modal', 'focused']) if (n[k] && !(k === 'focused' && n.role === 'RootWebArea')) all.push(n[k] === 'mixed' ? `${k}="mixed"` : k);
  if (n.expanded) all.push('open');
  else if (n.expandable) all.push('closed');
  if (n.invalid && n.invalid !== 'false') all.push('invalid');
  const more = clean(n.description);
  if (more && more.length <= 80 && !letters(n.name).includes(letters(more)) && !letters(more).includes(letters(n.name).slice(0, 30) || '-')) all.push(`(${more})`);
  return all;
}

/** Leaves out what only repeats or arranges. The parts keep their uids. */
function simple(n) {
  if (nothing.has(n.role)) return [];
  const name = clean(n.name);
  if (n.role === 'StaticText') return only.test(name) ? [] : [{ id: n.id, role: '', name, marks: [], kids: [] }];
  if (n.role === 'tooltip' && /^(tooltip)?$/i.test(name)) return [];
  let kids = [];
  for (const k of (n.children ?? []).flatMap(simple)) {
    const last = kids.at(-1);
    if (last && isText(last) && isText(k) && last.name.length + k.name.length < 600) {
      last.parts = [...(last.parts ?? [{ ...last }]), ...(k.parts ?? [k])];
      last.name += ' ' + k.name;
    }
    else if (last && isText(last) && k.role && letters(k.name) === letters(last.name)) kids[kids.length - 1] = k; // the words beside a field, which its name repeats
    else kids.push(k);
  }
  const role = names[n.role] ?? n.role;
  if (!name && kids.length === 1 && !kids[0].kids.length && does.has(role)) return [{ ...kids[0], id: n.id, role, marks: [...marks(n), ...(kids[0].role ? kids[0].marks : [])] }]; // a button with only a picture in it
  if (role === 'image') return name ? [{ id: n.id, role, name, marks: [], kids: [] }] : kids;
  const quiet = plain.has(n.role);
  let m = marks(n);
  if (role === 'combobox' && n.children?.length && n.children.every(c => c.role === 'option')) {
    // A list that opens. A choice is made by its words, so its uids would only cost.
    return [{ id: n.id, role, name, marks: m.filter(x => x !== 'closed' && x !== 'open'), choices: n.children.map(c => clean(c.name)).filter(Boolean), kids: [] }];
  }
  if (speaks.has(role) && !name && !m.length && kids.length === 1 && isText(kids[0])) return [{ id: n.id, role, name: kids[0].name, marks: [], kids: [] }];
  if (fields.has(role) && kids.length && kids.every(isText)) {
    const value = clean(n.value);
    if (letters(value) === letters(kids.map(k => k.name).join(''))) {
      if (value.length <= 200) kids = [];
      else m = m.filter(x => !x.startsWith('value='));
    }
  }
  if (quiet && m.length === 1 && m[0].startsWith('(')) {
    if (!name && !kids.length) return [{ id: n.id, role: '', name: m[0].slice(1, -1), marks: [], kids: [] }]; // only a hint that appears under the mouse
    m = [];
  }
  if (name && n.role !== 'RootWebArea') {
    const said = letters(kids.map(k => k.name).join(''));
    if (kids.every(k => !k.kids.length && (isText(k) || k.role === 'image')) && (letters(name).includes(said) || said.includes(letters(name)))) {
      const more = said.length > letters(name).length; // like the 3 in "Cart 3"
      if (more && quiet) return kids;
      if (!more) kids = []; // its name says it already
    }
  }
  if (quiet && (!name || kids.length) && !m.length) {
    if (kids.length === 1) return kids;
    if (!kids.length) return [];
    return [{ id: n.id, role: null, item: items.has(n.role), line: n.role === 'paragraph' || n.role === 'row' || n.role === 'LayoutTableRow', prose: n.role === 'paragraph' && !kids.some(acts), table: n.role === 'row' || n.role === 'LayoutTableRow', name: '', marks: [], kids }];
  }
  if (kids.length === 1 && role === 'heading' && !kids[0].kids.length && kids[0].role && letters(name).includes(letters(kids[0].name))) return [{ ...kids[0], marks: [...kids[0].marks, `heading ${n.level ?? ''}`.trim()] }];
  if (!name && !m.length && !kids.length && !['textbox', 'searchbox', 'combobox', 'checkbox', 'radio', 'button', 'link', 'switch', 'slider', 'spinbutton', 'video', 'audio', 'canvas', 'Video', 'Audio', 'Canvas'].includes(role)) return [];
  return [{ id: n.id, role: quiet && !m.length ? '' : role, name, marks: m, kids, url: n.role === 'RootWebArea' ? n.url : undefined, to: n.role === 'link' ? n.url : undefined }];
}

let shorter = false; // something was left out
const cut = (s, most) => (s.length > most ? ((shorter = true), s.slice(0, Math.max(12, most - 1)).trimEnd() + '…') : s);
/** The line of a part. In a long page the names of controls are cut, because some hold a whole list. */
let NAME = Infinity;
let apart = 0; // texts with up to so many parts are shown in parts, each with its uid
const own = (n, most = n.role ? NAME : Infinity) => (n.parts?.length <= apart ? n.parts.map(p => own(p)).join(' ') : n.role === null ? '' : [n.id, n.role, n.name && `"${cut(n.name, most)}"`, ...n.marks, n.choices && choices(n.choices), n.url, n.note].filter(Boolean).join(' '));
/** The choices of a list that opens. A list of all countries is cut, but not the ones that were looked for. */
let CHOICES = Infinity;
let sought;
function choices(all) {
  const hits = sought ? all.filter(x => sought(x.toLowerCase())) : [];
  return `choices: ${listed(hits.length ? hits : all, CHOICES, all.length)}`;
}
function listed(all, most, count = all.length) {
  let n = 0;
  for (let s = 0; n < all.length && (n === 0 || s + all[n].length < most); n++) s += all[n].length + 3;
  return `${all.slice(0, n).join(' | ')}${n < count ? ` | … ${count - n} more` : ''}`;
}
const words = n => clean([n.name, ...n.kids.map(words)].join(' ')).replace(/ ([.,;:!?)])/g, '$1');
/** Entries whose parts are all short go on one line. */
const flat = n => n.role === null && n.kids.every(k => !k.kids.length) && (n.line || n.kids.reduce((s, k) => s + own(k).length, 0) < 160);

let sizes = new WeakMap();
function size(n) {
  let s = sizes.get(n);
  if (s === undefined) sizes.set(n, (s = own(n).length + 2 + n.kids.reduce((sum, k) => sum + size(k) + 1, 0)));
  return s;
}

/** Writes a part into so many characters. Entries come whole as far as they fit; big parts share what is left, the main part gets most. */
function write(n, room, deep, out) {
  const at = ' '.repeat(deep);
  const lead = n.item ? '- ' : '';
  if (size(n) <= room) room = Infinity; // it fits as a whole, so nothing in it has to be cut
  if (room === Infinity && flat(n)) return void out.push(at + lead + n.kids.map(k => own(k)).join(n.table ? ' | ' : ' '));
  if (n.prose && n.kids.length > 2) return void out.push(`${at}${lead}${n.id} "${cut(words(n), Math.max(60, room - 20))}"`); // its links come when Claude asks for this part
  let inner = deep;
  if (n.role !== null) {
    const line = own(n, Math.min(Math.max(60, room - 20), n.role ? NAME : room === Infinity ? Infinity : 260));
    out.push(at + line);
    room -= line.length;
    inner++;
  }
  if (!n.kids.length) return;
  const start = out.length;
  const need = n.kids.map(k => Math.min(size(k), k.prose ? 160 : ITEM));
  let count = 0;
  let left = room;
  while (count < need.length && (count === 0 || left >= need[count])) left -= need[count++];
  const shown = n.kids.slice(0, count);
  const give = need.slice(0, count);
  // What is left goes to the parts that are bigger, the main part first.
  let hungry = shown.map((k, i) => i).filter(i => size(shown[i]) > give[i]);
  while (left > 20 && hungry.length) {
    const weight = i => (shown[i].role === 'main' ? 6 : shown[i].role === 'dialog' || shown[i].role === 'alertdialog' ? 8 : 1);
    const all = hungry.reduce((s, i) => s + weight(i), 0);
    const before = left;
    for (const i of hungry) {
      const more = Math.min(size(shown[i]) - give[i], (before * weight(i)) / all);
      give[i] += more;
      left -= more;
    }
    hungry = hungry.filter(i => size(shown[i]) - give[i] > 1);
  }
  shown.forEach((k, i) => write(k, Math.max(60, give[i]), inner, out));
  // An article begins with its first sentences, also when a big table stands before them.
  const begins = count < n.kids.length && !shown.some(k => k.prose) ? n.kids.slice(count).flatMap(k => [...walk(k)].map(([x]) => x)).find(x => x.prose && words(x).length > 80) : undefined;
  if (begins) write(begins, Math.max(320, left), inner, out);
  const rest = n.kids.length - count;
  if (rest) out.push(`${' '.repeat(inner)}… ${rest} more in ${n.id}`), (shorter = true);
  if (n.role === null && n.item && out.length > start) {
    out[start] = at + '- ' + out[start].slice(at.length);
    for (let i = start + 1; i < out.length; i++) out[i] = '  ' + out[i];
  }
}

function* walk(n, up = []) {
  yield [n, up];
  for (const k of n.kids) yield* walk(k, [...up, n]);
}

/** Text with links in it. Its pieces say little alone. */
const running = n => n.prose || (n.role === null && !n.table && n.kids.length > 1 && n.kids.some(isText) && n.kids.every(k => !k.kids.length && (isText(k) || k.role === 'link')));

/** Words count where a word starts: "Tor" is not meant in "history". */
function where(text, word) {
  for (let i = text.indexOf(word); i >= 0; i = text.indexOf(word, i + 1)) if (!i || !/[\p{L}\p{N}]/u.test(text[i - 1])) return i;
  return -1;
}

/** So much of a text that one understands what the words in it are about. */
function excerpt(text, wanted) {
  if (text.length <= 2.5 * AROUND) return text;
  const low = text.toLowerCase();
  const all = wanted.flatMap(w => [w, ...w.split(' ')]);
  const at = Math.min(...[all.map(w => where(low, w)), all.map(w => low.indexOf(w)), [0]].map(list => list.filter(i => i >= 0)).find(list => list.length));
  const from = at <= AROUND ? 0 : low.lastIndexOf(' ', at - AROUND) + 1;
  const to = at + AROUND >= text.length ? -1 : low.indexOf(' ', at + AROUND);
  return `${from ? '…' : ''}${text.slice(from, to < 0 ? undefined : to)}${to < 0 ? '' : '…'}`;
}

/** Lines with certain words, with the whole entry around them. "wanted" may be several texts, any of them counts. */
function search(root, wanted, room) {
  CHOICES = Infinity;
  const all = [wanted].flat().flatMap(w => String(w).split('|')).map(w => clean(w).toLowerCase()).filter(Boolean);
  const places = [];
  for (const [n, up] of walk(root)) {
    if (n === root) continue;
    if (running(n)) places.push([n, up, words(n).toLowerCase()]);
    else if (n.role !== null && !(isText(n) && up.length && running(up.at(-1)))) places.push([n, up, own({ ...n, id: '' }, Infinity).toLowerCase()]);
  }
  // The words together count more than each somewhere, and the start of a word more than the middle of one.
  const tests = all.map(w => {
    const each = w.split(' ');
    return [s => where(s, w) >= 0, s => s.includes(w), s => each.every(x => where(s, x) >= 0), s => each.every(x => s.includes(x))].find(t => places.some(([, , s]) => t(s)));
  });
  if (!tests.some(Boolean)) return undefined;
  sought = s => tests.some(t => t?.(s));
  const inMenu = up => up.some(x => around.has(x.role));
  const hits = places.filter(([, , s]) => sought(s)).sort((a, b) => inMenu(a[1]) - inMenu(b[1])); // what the page is about comes first
  const goals = new Map(); // where links of the same name lead
  for (const [n] of hits) if (n.to) goals.set(n.name, (goals.get(n.name) ?? new Set()).add(n.to));
  const out = [];
  const done = new Set();
  let more = 0;
  for (const [n, up] of hits) {
    if ([n, ...up].some(x => done.has(x))) continue;
    if (out.join('\n').length > room) { more++; continue; }
    const entry = up.findLast(x => x.item && size(x) <= 600); // the whole entry tells which one it is
    const part = entry ?? n;
    const place = up.findLast(x => x.role && x.name && x !== root && !up.slice(up.indexOf(x)).includes(entry));
    if (part === n && running(n)) out.push(`${n.id} "${excerpt(words(n), all)}"`); // its links have lines of their own
    else {
      done.add(part);
      if (size(part) <= 900) write(part, 900, 0, out);
      else out.push(own(n, 300));
    }
    if (part === n && goals.get(n.name)?.size > 1) out[out.length - 1] += ` to ${clipped(n.to.replace(/^https?:\/\/[^/]+(?=\/.)/, ''), 80)}`;
    if (place && !entry) out[out.length - 1] += `  in ${place.role} "${cut(place.name, 50)}"`;
  }
  if (more) out.push(`… ${more} more lines have it`);
  const missing = all.filter((w, i) => !tests[i]);
  if (missing.length) out.push(`Nothing has ${missing.map(w => `"${w}"`).join(' or ')}.`);
  return out.join('\n');
}

const unread = new Set(['navigation', 'button', 'search', 'tablist', 'tab', 'menu', 'menubar', 'toolbar', 'footer', 'combobox', 'searchbox', 'textbox', 'image']);

/** Only what one would read, without uids. */
function reading(root, from) {
  const main = [...walk(root)].map(([n]) => n).filter(n => n.role === 'main' || n.role === 'article').sort((a, b) => size(b) - size(a))[0] ?? root;
  const out = [];
  const go = n => {
    if (unread.has(n.role)) return;
    if (n.role === null && (n.prose || flat(n))) return void out.push((n.item ? '- ' : '') + (n.table ? n.kids.map(words).join(' | ') : words(n)));
    if (n.name && n !== root && n.role !== 'region' && n.role !== 'table') out.push(n.role === 'heading' || n.marks.some(m => m.startsWith('heading')) ? `\n# ${n.name}` : n.name);
    n.kids.forEach(go);
  };
  go(main);
  const text = out.filter((x, i) => x && x !== out[i - 1]).join('\n').replace(/\n{3,}/g, '\n\n').trim();
  const rest = text.length - from - READ;
  return text.slice(from, from + READ) + (rest > 0 ? `\n… ${rest} characters more, with from: ${from + READ}` : '');
}

/** What there is on a page, without what only repeats or arranges. */
export const arrange = tree => simple(tree)[0] ?? { id: '', role: 'page', name: '', marks: [], kids: [] };

/** The page for Claude: an outline, one part of it, the lines with certain words, or plain text for reading. */
export function describe(root, { uid, find, text, from = 0, waited, first, known } = {}) {
  const names = (most, choices = 400) => ((NAME = most), (CHOICES = choices), (sizes = new WeakMap()));
  apart = 0;
  sought = undefined;
  names(Infinity);
  if (text) return reading(root, from) || 'The page has no text yet.';
  const out = [];
  if (waited) return names(200), search(root, waited, 900) ?? 'Take a snapshot to see the page.';
  apart = uid ? 50 : find ? 4 : 0;
  if (find) return names(200), search(root, find, 3000) ?? `Nothing on the page has "${find}" now. It may still be loading (do_steps with wait), or be worded differently (take_snapshot without find).`;
  if (uid) {
    const part = [...walk(root)].map(([n]) => n).find(n => n.id === uid);
    if (!part) return `${uid} is not on the page any more, or is only an arrangement of other parts. Take a new snapshot.`;
    names(Infinity, Infinity);
    if (size(part) > PART) names(200, Infinity);
    write(part, PART, 0, out);
    return out.join('\n');
  }
  const most = first ? FIRST : MOST;
  if (first || size(root) > most) root = briefly(root, known, first);
  if (size(root) > most) names(first ? 80 : 120, 160);
  shorter = false;
  write(root, most, 0, out);
  if (shorter) out.push(first ? 'Shortened. take_snapshot shows more: with find what you look for, with text what one would read.' : 'Shortened. For more pass find, or a uid that is named after "more in".');
  return out.join('\n');
}

export const outline = (tree, wishes) => describe(arrange(tree), wishes);

/** The menus and the like that a website has on every page, in one line each. Their things are clicked by their words, so uids would only cost. */
function briefly(n, known, first) {
  if (!around.has(n.role)) {
    if (first && n.role === null && !n.table && n.kids.length > 5 && n.kids.every(k => k.role === 'link' && !k.kids.length)) return { ...n, role: 'links', kids: [], note: listed(n.kids.map(k => clipped(k.name, 40)), MENU) };
    return n.kids.length ? { ...n, kids: n.kids.map(k => briefly(k, known, first)) } : n;
  }
  const all = [...pieces(n)].map(([p]) => p);
  const other = known ? all.filter(p => !known.has(reads(p))) : all;
  if (all.length >= 4 && other.length <= Math.min(4, all.length / 3)) return { ...n, kids: [], note: `as on the page before${other.length ? `, but with ${other.map(p => own(p, 80)).join(' ')}` : ''}` };
  const list = [];
  const go = k => {
    if (!k.name || (k.kids.length && !does.has(k.role))) return k.kids.forEach(go);
    const m = k.marks.filter(x => /^(checked|selected|pressed|disabled|invalid|value=)/.test(x));
    list.push(fields.has(k.role) || m.length ? [k.role, `"${clipped(k.name, 40)}"`, ...m].join(' ') : clipped(k.name, 40));
  };
  n.kids.forEach(go);
  if (list.length < 3) return n;
  return { ...n, kids: [], note: `with: ${listed(list, MENU)}` };
}
const clipped = (s, most) => (s.length > most ? s.slice(0, most - 1).trimEnd() + '…' : s);

/** What stands in these parts of a page. */
export const frame = root => [...walk(root)].filter(([n]) => around.has(n.role)).flatMap(([n]) => [...pieces(n)].map(([p]) => reads(p)));

const loading = /^(loading|please wait|one moment)\b.{0,30}$|^(searching|saving|processing|updating|sending|uploading|checking|signing in)\b.{0,30}(\.{2,3}|…)$/i;
/** The signs that something is still to come: "Loading…", or a bar that moves without an end. */
export const busy = root => [...pieces(root)].filter(([n]) => (n.role === 'progressbar' && !n.marks.some(m => m.startsWith('value='))) || (n.name.length <= 45 && loading.test(n.name))).map(([n]) => n.name || n.role);

/** What the page itself says: messages that something is saved or wrong. */
export const spoken = root => [...pieces(root)].filter(([n, up]) => n.name && [n, ...up].some(x => /^(alert|status|log)$/.test(x.role ?? ''))).map(([n]) => n.name);

// ---------------------------------------------------------------- what is new

/** The parts of a page that say something, with what they are in. */
export function* pieces(root) {
  for (const [n, up] of walk(root)) if (n.role !== null && n !== root) for (const p of n.parts ?? [n]) yield [p, up, n];
}
const reads = n => `${n.role}|${n.name}|${n.marks.filter(m => m !== 'focused').join(' ')}${n.choices ? ` ${n.choices.join(' | ')}` : ''}`;
/** How everything on the page reads, by its number. */
export const state = root => new Map([...pieces(root)].map(([p]) => [p.id, reads(p)]));

const digits = s => s.replace(/\d+/g, '#');
const clock = /\d:\d\d|\b(sec|second|min|minute|hour)s?\.? ago\b|^\W*\d+ ?s\W*$/i;
const urgent = ([n, up]) => [n, ...up].some(x => /^(alert|status|log)$|dialog/.test(x.role ?? '') || x.marks.includes('modal'));
const said = text => {
  const [role, name] = text.split('|');
  return [role, name && `"${name.length > 50 ? name.slice(0, 49).trimEnd() + '…' : name}"`].filter(Boolean).join(' ');
};

/**
 * Only what is new on a page or reads differently. "last" is how it read when Claude last heard of it, "all" also what it read
 * before that. Nothing when most of the page is new, then an outline says more.
 */
export function changes(root, last, all) {
  (NAME = 200), (CHOICES = 300), (sought = undefined), (sizes = new WeakMap()), (apart = 50);
  const now = state(root);
  const left = new Map(); // what is not there any more under its number: a page that builds a list anew gives new numbers to the same things
  for (const [id, text] of last) if (now.get(id) !== text) left.set(text, (left.get(text) ?? 0) + 1);
  const fresh = new Set();
  const back = new Set(); // what was away for a while and is there again as Claude knows it
  for (const [p, up] of pieces(root)) {
    const { id } = p;
    const text = now.get(id);
    if (last.get(id) === text) continue;
    const before = last.get(id) ?? all.get(id);
    if (before && clock.test(p.name) && digits(before) === digits(text)) continue; // only the time goes on
    if (left.get(text)) left.set(text, left.get(text) - 1);
    else (!last.has(id) && before === text && !urgent([p, up]) ? back : fresh).add(id);
  }
  const found = parts(root, fresh);
  const amount = found.reduce((sum, [n]) => sum + size(n), 0);
  if (amount > 800 && amount > size(root) * 0.6) return undefined;
  found.sort((a, b) => urgent(b) - urgent(a));
  const room = found.some(([n]) => /dialog/.test(n.role ?? '')) ? FIRST : NEW;
  const out = [];
  let more = 0;
  for (const [n] of found) {
    const rest = room - out.join('\n').length;
    if (rest < 40) more++;
    else write(n, Math.max(60, Math.min(rest, size(n))), 0, out);
  }
  if (more) out.push(`… ${more} more. take_snapshot shows them.`);
  const again = parts(root, back).map(([n]) => {
    const all = [...walk(n)].map(([x]) => x).filter(x => x.role !== null && x.name);
    return all.length && own(all[0], 60) + (all.length > 1 ? ` and ${all.length - 1} more in it` : '');
  }).filter(Boolean);
  const gone = [...last].filter(([id, text]) => !now.has(id) && left.get(text) > 0 && !clock.test(text)).map(([, text]) => said(text)).filter(Boolean);
  const windows = gone.filter(t => t.includes('dialog'));
  const some = [...new Set(windows.length ? windows : gone)];
  return [
    out.length && `New or changed:\n${out.join('\n')}`,
    again.length && `There again as before:\n${again.slice(0, 5).join('\n')}${again.length > 5 ? `\n… ${again.length - 5} more` : ''}`,
    some.length && `Gone: ${some.slice(0, 3).join(', ')}${!windows.length && some.length > 3 ? ` and ${some.length - 3} more` : ''}`,
  ].filter(Boolean).join('\n');
}

/** The largest parts of a page in which everything is in this set, and the single things that are. */
function parts(root, set) {
  const whole = new Map();
  const check = n => {
    const kids = n.kids.map(check).every(Boolean);
    const all = kids && (n.role === null || (n.parts ?? [n]).every(p => set.has(p.id)));
    whole.set(n, all);
    return all;
  };
  check(root);
  const found = [];
  const go = (n, up) => {
    const entry = up.findLast(x => x.item && size(x) <= 400); // the whole entry tells which one it is
    if (whole.get(n) && n !== root) return void found.push([entry ?? n, up]);
    if (n !== root && n.role !== null) {
      const some = (n.parts ?? [n]).filter(p => set.has(p.id));
      if (some.length) found.push([entry ?? { ...n, name: some.map(p => p.name).join(' '), id: some[0].id, parts: n.parts && some, kids: [] }, up]);
    }
    for (const k of n.kids) go(k, [...up, n]);
  };
  go(root, []);
  return found.filter(([n], i) => found.findIndex(([x]) => x === n) === i);
}

/** Some lines with their surroundings, so one can tell them apart. */
export function lines(parts) {
  (NAME = 120), (CHOICES = 60), (sought = undefined), (sizes = new WeakMap()), (apart = 0);
  return parts.map(([n, up]) => {
    const entry = up.findLast(x => x.item && size(x) <= 300 && x.kids.length > 1);
    const place = up.findLast(x => x.role && x.name && x.role !== 'page');
    const out = [];
    if (entry) write(entry, 300, 0, out);
    return own(n) + (entry ? `  in the entry: ${clean(out.join(' ').replace(/\d+_\d+ /g, '')).replace(/^- /, '').slice(0, 160)}` : place ? `  in ${place.role} "${cut(place.name, 50)}"` : '');
  });
}

/** The parts of a page that lie in a certain piece of it, which is known by its numbers. */
export function within(root, ids) {
  (NAME = 200), (sizes = new WeakMap()), (apart = 0);
  const out = [];
  const go = n => {
    if (n !== root && ids.has(n.id) && n.role !== null) return void write(n, 900, 0, out);
    n.kids.forEach(go);
  };
  go(root);
  const text = out.join('\n');
  return text.length > 1500 ? text.slice(0, 1500).replace(/\n[^\n]*$/, '\n…') : text;
}

export { clean, walk, words };
