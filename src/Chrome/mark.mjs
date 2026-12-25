// What the user sees in a tab where Claude works: a small ghost. It flies to what Claude clicks and touches it, floats beside the text that
// Claude writes, and sleeps in a corner of the window when there is nothing to do. It is drawn into the page, apart from the page's own
// scripts, and only in the tab that the user has in front. It takes no clicks, and Claude's own pictures and texts leave it out.
// Nobody ever waits for it: Claude goes on at once, and the ghost flies to wherever Claude is by then.
import { createHash } from 'node:crypto';

/** Runs inside the page, once. What it gives back does one thing at a time. */
function inPage() {
  const Z = 0.92; // how large the ghost is. All below is in its own measure, in which it is 62 high, and in seconds
  const WIDE = 184; // the piece of the page that is painted
  const LINKS = [9.5, 9.5, 9, 7.5, 5.5]; // its body hangs on a soft spine from the middle of the head,
  const BROAD = [18.2, 18.7, 19, 19, 19, 19];
  const FLARE = [0, 0.2, 1.4, 4.2, 4.4, 5]; // wider on the side that lies behind,
  const HEM = 17; // and the hem on a row of small weights
  const FLOOR = 50; // from the middle of the head down to its shadow
  const LINE = '#222428';
  const mix = (a, b, k) => a + (b - a) * k;
  const hold = (x, a, b) => Math.min(b, Math.max(a, x));
  const soft = x => (x = hold(x, 0, 1)) * x * (3 - 2 * x);

  const css = new CSSStyleSheet();
  css.replaceSync(`
    :host { all: initial !important; position: fixed !important; inset: 0 !important; margin: 0 !important; padding: 0 !important; border: 0 !important; width: auto !important; height: auto !important;
      max-width: none !important; max-height: none !important; overflow: visible !important; background: none !important; pointer-events: none !important; display: block !important; z-index: 2147483647 !important;
      opacity: 1 !important; visibility: visible !important; transition: none !important; direction: ltr !important }
    :host::backdrop { display: none !important } /* a website may darken what lies behind its own windows */
    :host(.away) { visibility: hidden !important }
    .all { position: absolute; inset: 0; overflow: hidden }
    canvas { position: absolute; left: 0; top: 0 }
    .ring { position: absolute; left: -9px; top: -9px; width: 18px; height: 18px; border-radius: 50%; opacity: 0; box-shadow: 0 0 0 2px rgb(32 24 26 / .75), 0 0 0 4px rgb(255 255 255 / .6) }`);
  const make = (tag, name = '') => Object.assign(document.createElement(tag), { className: name });
  const ring = make('div', 'ring');
  const canvas = make('canvas'); // the ghost
  const words = make('canvas'); // the glow on what was just written, which does not wait for the ghost
  let g = canvas.getContext('2d'); // on which of them is painted at the moment
  const pen = make('canvas').getContext('2d'); // only to measure texts
  const all = make('div', 'all');
  all.append(ring, words, canvas);

  const before = document.querySelectorAll('claude-mark'); // one that sleeps there since a while ago: this one goes on in its place
  const slept = before.length > 0;
  for (const old of before) old.remove();
  const host = document.createElement('claude-mark');
  host.setAttribute('aria-hidden', 'true');
  host.popover = 'manual'; // above everything, also above dialogs
  const root = host.attachShadow({ mode: 'closed' });
  root.adoptedStyleSheets = [css];
  root.append(all);

  const still = matchMedia('(prefers-reduced-motion: reduce)');

  const O = { x: 0, y: 0, vx: 0, vy: 0, goal: null, set: false, seen: 0, tired: false, lid: 0, blink: 1.5, look: [0, 0], gaze: [0, 0], turn: 0, joy: 0, mouth: 0.6, dark: 0, flow: 0, stretch: 0, pull: 0, near: -1, sleep: 0, quiet: 0, cast: 0, casting: 0, reach: null, at: [0, 0] };
  const hands = [-1, 1].map(side => ({ side, job: null }));
  let time = 0;
  let spine = [];
  let hem = [];
  let glows = []; // letters that were just written, and the sparks that rise from them
  let sparks = [];
  let place = [0, 0, 0, 0]; // of the glow: left, top, width and height
  let away = false; // for a picture
  let works = 0; // until when what gets written in the page comes from Claude
  let over; // what else is above the page

  // ---- how it moves

  const speed = () => Math.min(1, Math.hypot(O.vx, O.vy) / 1100);
  const broad = i => (BROAD[i] + O.sleep * [0, 0.3, 1.2, 2.6, 4, 4.6][i]) * (1 - 0.17 * speed()) * (1 - O.stretch * 0.45) * (1 + O.sleep * 0.014 * Math.sin(time * 1.7));

  /** The way across the body at a point of the spine, to the right side of the picture. */
  function cross(i) {
    const a = spine[Math.max(0, i - 1)];
    const b = spine[Math.min(5, i + 1)];
    const [x, y] = [b.x - a.x, b.y - a.y];
    const l = Math.hypot(x, y) || 1;
    return [y / l, -x / l];
  }

  function shoulder(side) {
    const c = cross(1);
    const w = (broad(1) - 3.6) * (side === O.near ? 1 : 0.86) * side;
    return [spine[1].x + c[0] * w - c[1] * 5, spine[1].y + c[1] * w + c[0] * 5];
  }

  /** Pulls a point to its place. "firm" is how strongly, "damp" how soon it comes to rest, "carry" how much of the place's own speed it has. */
  function spring(p, x, y, firm, damp, d, carry = 0.9) {
    if (p.gx === undefined) return void Object.assign(p, { x, y, gx: x, gy: y, vx: 0, vy: 0 });
    const D = 2 * Math.sqrt(firm) * damp;
    p.vx += (firm * (x - p.x) - D * (p.vx - hold((x - p.gx) / d, -7000, 7000) * carry)) * d;
    p.vy += (firm * (y - p.y) - D * (p.vy - hold((y - p.gy) / d, -7000, 7000) * carry)) * d;
    p.x += p.vx * d;
    p.y += p.vy * d;
    p.gx = x;
    p.gy = y;
  }

  /** Nothing falls further behind its place than this. */
  function leash(p, most) {
    const [x, y] = [p.x - p.gx, p.y - p.gy];
    const l = Math.hypot(x, y);
    if (l > most) Object.assign(p, { x: p.gx + (x / l) * most, y: p.gy + (y / l) * most });
  }

  /** One small piece of time. */
  function live(d) {
    time += d;
    if (O.goal) { // it chases the newest place, and may change its course at any moment
      const w = 9.5; // it needs about half a second for any way, so one can follow it with one's eyes
      O.vx += (w * w * (O.goal[0] - O.x) - 2 * w * O.vx) * d;
      O.vy += (w * w * (O.goal[1] - O.y) - 2 * w * O.vy) * d;
      const most = Math.min(1, 6500 / (Math.hypot(O.vx, O.vy) || 1));
      O.x += (O.vx *= most) * d;
      O.y += (O.vy *= most) * d;
    }
    const v = Math.hypot(O.vx, O.vy);
    const fast = speed();
    const awake = 1 - O.sleep;
    O.flow += d * (1.5 * (1 - 0.8 * O.sleep) + v * 0.013);
    O.pull += (-O.stretch * 260 - O.pull * 14) * d;
    O.stretch = hold(O.stretch + O.pull * d, -0.25, 0.3);

    // The body follows the head: it hangs down, and the faster it goes, the more it trails behind
    if (!spine.length) spine = Array.from({ length: 6 }, () => ({}));
    spine[0].x = O.x + O.sleep * O.turn * 1.6;
    spine[0].y = O.y + Math.sin(time * 2) * 1.9 * (1 - fast) * awake + O.sleep * (12.5 - Math.sin(time * 1.7) * 0.7);
    for (let i = 1; i < 6; i++) {
      const a = spine[i - 1];
      const p = spine[i];
      const long = LINKS[i - 1] * (1 + 0.12 * fast) * (1 + O.stretch * 0.5) * (1 - 0.034 * i * O.sleep);
      const k = 0.0013 * (0.7 + i * 0.42);
      const x = -O.turn * [0.01, 0.05, 0.12, 0.18, 0.22][i - 1] + Math.sin(time * 1.6 - i * 0.55) * 0.035 * i * awake - hold(O.vx * k, -1.5, 1.5);
      const y = hold(1 - O.vy * k, 0.22, 1.6);
      const l = Math.hypot(x, y);
      spring(p, a.x + (x / l) * long, a.y + (y / l) * long, [1500, 1050, 780, 600, 500][i - 1], 0.62, d, 0.82);
      const [dx, dy] = [p.x - a.x, p.y - a.y];
      const [is, way] = [Math.hypot(dx, dy), Math.atan2(dx, dy)];
      const [far, turn] = [hold(is, long * 0.9, long * 1.12), hold(way, -1.32, 1.32)]; // the cloth never swings above the head
      if (far !== is || turn !== way) Object.assign(p, { x: a.x + Math.sin(turn) * far, y: a.y + Math.cos(turn) * far, vx: mix(p.vx, O.vx, 0.2), vy: mix(p.vy, O.vy, 0.2) });
    }

    // The hem: one corner is pulled back, waves run along it
    const [cx, cy] = cross(5);
    const flat = 0.55 * (1 - fast);
    const l = Math.hypot(cx + flat, cy) || 1;
    const c = [(cx + flat) / l, cy / l];
    const back = O.turn >= 0 ? -1 : 1;
    const t = Math.abs(O.turn);
    const w = broad(5);
    const corner = side => {
      const [out, high] = side === back ? [w + 4.4 * t, 3.4 * t + 1.4] : [w - 4 * t, 2.4];
      return [spine[5].x + c[0] * side * out + c[1] * high, spine[5].y + c[1] * side * out - c[0] * high];
    };
    const [L, R] = [corner(-1), corner(1)];
    if (!hem.length) hem = Array.from({ length: HEM }, () => ({}));
    hem.forEach((p, k) => {
      const u = k / (HEM - 1);
      const wave = Math.sin(14.765 * (back < 0 ? u : 1 - u) + 1.4 - O.flow) * (3.2 + 1.3 * fast) * (1 - 0.45 * O.sleep) * Math.min(1, Math.sin(Math.PI * u) * 1.7 + 0.1) + (15.6 - 9.6 * O.sleep) * u * (1 - u);
      spring(p, mix(L[0], R[0], u) - c[1] * wave, mix(L[1], R[1], u) + c[0] * wave, 620, 0.5, d, 0.86);
      leash(p, 5.5);
    });

    // Hands. In flight they lie under the cloth
    if (O.reach) {
      const h = hands[O.reach[0] < O.x ? 0 : 1];
      const s = shoulder(h.side);
      if (Math.hypot(O.reach[0] - s[0], O.reach[1] - s[1]) < 78) [h.job, O.reach] = [{ k: 0, at: O.reach }, null];
    }
    for (const h of hands) {
      const s = shoulder(h.side);
      const front = h.side === O.near;
      const way = ((front ? 38 : 47) - Math.sin(time * 1.9 + h.side) * 5) * (Math.PI / 180);
      const long = (front ? 12.5 : 10.4) * (1 - fast * 0.95);
      let [x, y, firm, damp] = [s[0] + Math.cos(way) * h.side * long - O.vx * 0.006, s[1] + Math.sin(way) * long - O.vy * 0.006, 420, 0.5];
      if (O.tired && front) [x, y] = [s[0] - h.side * 6, s[1] + 9];
      if (O.cast > 0.01 && h.side === (O.at[0] < O.x ? -1 : 1)) { // held out to the text, quite still
        const [dx, dy] = [O.at[0] - s[0], O.at[1] - s[1]];
        const q = 13.5 / (Math.hypot(dx, dy) || 1);
        x = mix(x, s[0] + dx * q, O.cast);
        y = mix(y, s[1] + dy * q - 1.5 + Math.sin(time * 1.5) * 0.7, O.cast);
      }
      if (h.job && (h.job.k += d / 0.34) < 1) { // out, touch, and back
        const { k, at } = h.job;
        const out = k < 0.42 ? k / 0.42 : k < 0.62 ? 1 : 1 - (k - 0.62) / 0.38;
        [x, y, firm, damp] = [mix(x, at[0], soft(out)), mix(y, at[1], soft(out)) - 3 * Math.sin(Math.PI * out), 5200, 0.8];
      } else h.job = null;
      spring(h, x, y, firm, damp, d);
      if (!h.job) leash(h, 9 - 7 * fast);
    }

    // Face
    if ((O.blink -= d) < 0) O.blink = 2 + Math.random() * 3.2;
    O.lid += ((O.tired || O.blink < 0.12 ? 1 : 0) - O.lid) * Math.min(1, d * (O.tired ? 10 : 38));
    const [ex, ey] = [O.look[0] - O.x, O.look[1] - O.y];
    const e = Math.min(1, Math.hypot(ex, ey) / 45) / (Math.hypot(ex, ey) || 1);
    O.gaze[0] += (ex * e - O.gaze[0]) * Math.min(1, d * 16);
    O.gaze[1] += (ey * e - O.gaze[1]) * Math.min(1, d * 16);
    O.turn += ((v > 140 && Math.abs(O.vx) > 60 ? Math.sign(O.vx) : hold(O.gaze[0] * 1.6, -1, 1)) - O.turn) * Math.min(1, d * 13);
    if (Math.abs(O.turn) > 0.12) O.near = O.turn > 0 ? -1 : 1;
    O.joy = Math.max(0, O.joy - d);
    O.mouth += ((O.tired ? 0 : fast > 0.2 || O.joy ? 1 : 0.62) - O.mouth) * Math.min(1, d * 11);
    O.dark += ((fast > 0.2 || O.joy || hands.some(h => h.job) ? 1 : 0) - O.dark) * Math.min(1, d * 9);
    O.sleep += ((O.tired && v < 90 ? 1 : 0) - O.sleep) * Math.min(1, d * (O.tired ? 3.4 : 16));
    O.quiet = O.tired ? O.quiet + d : 0;
    O.cast += ((time < O.casting ? 1 : 0) - O.cast) * Math.min(1, d * 8);
    O.seen = Math.min(1, O.seen + d * 7);
    for (const q of sparks) if (time > q.t) Object.assign(q, { x: q.x + q.vx * d, y: q.y + q.vy * d, vy: q.vy - 9 * d });
    sparks = sparks.filter(q => time - q.t < q.life);
    glows = glows.filter(q => time - q.t < 0.7);
  }

  // ---- how it looks

  /** A round line through all points. */
  function round(q, closed) {
    const n = q.length;
    const at = i => q[closed ? (i + n) % n : hold(i, 0, n - 1)];
    g.beginPath();
    g.moveTo(...q[0]);
    for (let i = 0; i < (closed ? n : n - 1); i++) {
      const [a, b, c, d] = [at(i - 1), at(i), at(i + 1), at(i + 2)];
      g.bezierCurveTo(b[0] + (c[0] - a[0]) / 6, b[1] + (c[1] - a[1]) / 6, c[0] - (d[0] - b[0]) / 6, c[1] - (d[1] - b[1]) / 6, ...c);
    }
    if (closed) g.closePath();
  }
  function fill(colour) {
    g.fillStyle = colour;
    g.fill();
  }
  function stroke(width, colour = LINE) {
    g.lineWidth = width;
    g.strokeStyle = colour;
    g.stroke();
  }
  function oval(x, y, rx, ry, colour, line) {
    g.beginPath();
    g.ellipse(x, y, Math.max(0.01, rx), Math.max(0.01, ry), 0, 0, 7);
    fill(colour);
    if (line) stroke(line);
  }
  function bow(x, y, w, h) {
    g.beginPath();
    g.moveTo(x - w, y);
    g.quadraticCurveTo(x, y + h * 2, x + w, y);
    stroke(1.15);
  }
  function fade(a, b, ...stops) {
    const f = g.createLinearGradient(...a, ...b);
    stops.forEach((c, i) => f.addColorStop(i / (stops.length - 1), c));
    return f;
  }
  function mist(x, y, rx, ry, a) {
    g.save();
    g.translate(x, y);
    g.scale(rx, ry);
    const f = g.createRadialGradient(0, 0, 0, 0, 0, 1);
    f.addColorStop(0, `rgb(255 146 72 / ${a})`);
    f.addColorStop(0.45, `rgb(255 160 96 / ${a * 0.55})`);
    f.addColorStop(1, 'rgb(255 170 110 / 0)');
    g.beginPath();
    g.arc(0, 0, 1, 0, 7);
    fill(f);
    g.restore();
  }

  function hand(h, colour) {
    const s = shoulder(h.side);
    const front = h.side === O.near;
    const [dx, dy] = [h.x - s[0], h.y - s[1]];
    const long = hold((Math.hypot(dx, dy) - 14) / 30, 0, 1); // a long arm gets thinner
    const sag = (h.job ? -0.1 : 0.06) * h.side;
    const m = [(s[0] + h.x) / 2 - dy * sag, (s[1] + h.y) / 2 + dx * sag];
    const tip = 3.2 - 0.5 * long;
    const [one, two] = [[], []];
    let way = 0;
    for (let i = 0; i <= 6; i++) {
      const u = i / 6;
      const v = 1 - u;
      const [x, y] = [v * v * s[0] + 2 * v * u * m[0] + u * u * h.x, v * v * s[1] + 2 * v * u * m[1] + u * u * h.y];
      way = Math.atan2(v * (m[1] - s[1]) + u * (h.y - m[1]), v * (m[0] - s[0]) + u * (h.x - m[0]));
      const r = mix((front ? 5.6 : 5.2) - 1.7 * long, tip, u ** 0.75);
      one.push([x - Math.sin(way) * r, y + Math.cos(way) * r]);
      two.unshift([x + Math.sin(way) * r, y - Math.cos(way) * r]);
    }
    round([...one, ...[0.785, 0, -0.785].map(a => [h.x + Math.cos(way + a) * tip, h.y + Math.sin(way + a) * tip]), ...two]);
    fill(colour);
    stroke(1.1);
  }

  /** Letters glow and cool down again, and a soft light goes ahead of them. */
  function shine(dots) {
    const none = !glows.length && !sparks.length && O.cast < 0.02;
    words.style.display = none ? 'none' : '';
    if (none) return;
    const k = Z * dots;
    const [wide, high] = [Math.round(place[2] * k), Math.round(place[3] * k)];
    if (words.width !== wide || words.height !== high) [words.width, words.height] = [wide, high];
    Object.assign(words.style, { width: `${wide / dots}px`, height: `${high / dots}px`, transform: `translate(${place[0] * Z}px, ${place[1] * Z}px)` });
    const ghost = g;
    g = words.getContext('2d');
    g.setTransform(1, 0, 0, 1, 0, 0);
    g.clearRect(0, 0, wide, high);
    g.setTransform(k, 0, 0, k, -place[0] * k, -place[1] * k);
    for (const q of glows) if (time > q.t) mist((q.x0 + q.x1) / 2, q.y, (q.x1 - q.x0) / 2 + 7, q.h * 0.72, 0.46 * (1 - (time - q.t) / 0.7) ** 2);
    if (O.cast > 0.02) {
      const [x, y] = [O.at[0] + 1.5, O.at[1]];
      mist(x, y, 13, 15, 0.42 * O.cast);
      g.beginPath();
      g.moveTo(x, y - 8);
      g.lineTo(x, y + 8);
      stroke(1.5, `rgb(246 128 58 / ${0.95 * O.cast})`);
    }
    for (const q of sparks) {
      if (time <= q.t) continue;
      const a = Math.sin(Math.PI * Math.min(1, ((time - q.t) / q.life) * 1.15 + 0.08));
      oval(q.x, q.y, q.r * a, q.r * a, `rgb(247 137 66 / ${a})`);
    }
    g = ghost;
  }

  function paint() {
    const dots = Math.min(devicePixelRatio || 1, 2);
    shine(dots);
    const size = Math.round(WIDE * Z * dots);
    if (canvas.width !== size) {
      canvas.width = canvas.height = size;
      canvas.style.width = canvas.style.height = `${WIDE * Z}px`;
    }
    const left = Math.round((O.x - WIDE / 2) * Z);
    const top = Math.round((O.y + 8 - WIDE / 2) * Z);
    canvas.style.transform = `translate(${left}px, ${top}px)`;
    canvas.style.opacity = soft(O.seen);
    const k = size / WIDE;
    g.setTransform(1, 0, 0, 1, 0, 0);
    g.clearRect(0, 0, size, size);
    g.setTransform(k, 0, 0, k, (-left / Z) * k, (-top / Z) * k);
    g.lineJoin = g.lineCap = 'round';

    const fast = speed();
    const H = spine[0];
    const [cx, cy] = cross(0);
    const tilt = Math.atan2(cy, cx) + O.sleep * 0.16 * O.turn;
    const [cos, sin] = [Math.cos(tilt), Math.sin(tilt)];
    const high = 1 + O.stretch * 0.6 + 0.1 * fast;
    const near = hands[O.near < 0 ? 0 : 1];
    const far = hands[O.near < 0 ? 1 : 0];
    const back = O.turn >= 0 ? -1 : 1;
    const t = Math.abs(O.turn);
    oval(mix(H.x, hem[HEM >> 1].x, 0.5), O.y + FLOOR, 17.5 * (1 - 0.25 * fast) + 6 * O.sleep, 3, 'rgb(74 58 40 / .17)');

    // Both arms behind the body, so nothing ever lies over it
    for (const [h, colour] of [[far, '#f99f57'], [near, '#fba457']]) {
      if (h === near && O.sleep > 0.5) continue;
      g.globalAlpha = h.job ? 1 : 1 - soft((fast - 0.05) / 0.2);
      hand(h, colour);
    }
    g.globalAlpha = 1;

    // The outline: up one side, over the head, down the other and along the hem
    const side = (i, s) => {
      const c = cross(i);
      const w = (broad(i) + FLARE[i] * t * (s === back ? 1 : -0.45)) * s;
      return [spine[i].x + c[0] * w, spine[i].y + c[1] * w];
    };
    const end = s => { // each side goes over into the hem without a corner
      const [a, h, c] = [side(3, s), hem[s < 0 ? 0 : HEM - 1], cross(5)];
      const k = s === back ? soft(t * 1.6) * (1 - fast) : 0;
      return [mix(mix(a[0], h.x, 0.6) + c[0] * s * 0.9, h.x + c[1] * 3 + c[0] * s * 0.7, k), mix(mix(a[1], h.y, 0.6) + c[1] * s * 0.9, h.y - c[0] * 3 + c[1] * s * 0.7, k)];
    };
    const r = broad(0);
    const dome = Array.from({ length: 11 }, (_, i) => {
      const [x, y] = [Math.cos(Math.PI * (1 + i / 10)) * r, Math.sin(Math.PI * (1 + i / 10)) * r * high];
      return [H.x + x * cos - y * sin, H.y + x * sin + y * cos];
    });
    let edge = hem.map(p => [p.x, p.y]); // neighbours pull at each other, so it never gets a spike
    for (let n = 0; n < 2; n++) edge = edge.map((q, i) => (i && i < HEM - 1 ? [0, 1].map(j => edge[i - 1][j] * 0.25 + q[j] * 0.5 + edge[i + 1][j] * 0.25) : q));
    const shape = [end(-1), side(3, -1), side(2, -1), side(1, -1), ...dome, side(1, 1), side(2, 1), side(3, 1), end(1), ...edge.reverse()];
    round(shape, true);
    g.globalCompositeOperation = 'destination-out';
    fill('#000');
    g.globalCompositeOperation = 'source-over';
    g.globalAlpha = 0.94;
    fill(fade([H.x, H.y - r], [spine[5].x, spine[5].y], '#fcb863', '#fdaa5b', '#fd9d53'));
    g.globalAlpha = 1;

    g.save();
    g.clip();
    // Folds that rise from the hem, and the side that lies behind
    const [ux, uy] = [cross(5)[1], -cross(5)[0]];
    const on = u => {
      const q = hold(back < 0 ? u : 1 - u, 0, 1) * (HEM - 1);
      const [a, b] = [hem[Math.floor(q)], hem[Math.min(HEM - 1, Math.floor(q) + 1)]];
      return [mix(a.x, b.x, q % 1), mix(a.y, b.y, q % 1)];
    };
    for (const [u, l, w, h] of [[0.36, 0.17, 0.1, 14], [0.64, 0.12, 0.08, 11], [0.9, 0.13, 0.07, 14]]) {
      const [a, b, m] = [on(u - l), on(u + w), on(u)];
      const q = [m[0] + ux * h + back * 1.5, m[1] + uy * h];
      g.beginPath();
      g.moveTo(a[0] - ux * 6, a[1] - uy * 6);
      g.bezierCurveTo(a[0] + ux * h * 0.5, a[1] + uy * h * 0.5, q[0] + back * 3.2 - ux * h * 0.45, q[1] - uy * h * 0.45, ...q);
      g.bezierCurveTo(q[0] - ux * h * 0.5 + back * 0.6, q[1] - uy * h * 0.5, b[0] + ux * h * 0.3, b[1] + uy * h * 0.3, b[0] - ux * 6, b[1] - uy * 6);
      fill(fade(q, m, 'rgb(250 146 80 / .55)', 'rgb(249 134 71 / .9)'));
    }
    if (t > 0.05) {
      const [a, b, c, e, f] = [side(2, back), side(3, back), side(4, back), hem[back < 0 ? 0 : HEM - 1], hem[back < 0 ? 4 : HEM - 5]];
      g.beginPath();
      g.moveTo(...a);
      g.quadraticCurveTo(b[0] - back * 7 * t, b[1], (c[0] + f.x) / 2, (c[1] + f.y) / 2 - 3);
      g.lineTo(f.x, f.y + 6);
      g.lineTo(e.x + back * 9, e.y + 9);
      g.lineTo(c[0] + back * 9, c[1]);
      fill(`rgb(249 134 71 / ${0.55 * t})`);
    }
    g.translate(H.x, H.y);
    g.rotate(tilt);
    g.translate(-8.4, -10.6 * high);
    g.rotate(-0.62);
    oval(0, 0, 4.3, 1.95, '#fedda6');
    g.restore();
    round(shape, true);
    stroke(1.1);
    if (O.sleep > 0.5) hand(near, '#fda958');

    // The face comes last, nothing covers it
    g.save();
    g.translate(H.x, H.y);
    g.rotate(tilt);
    const [T, D, open] = [O.turn, O.dark, 1 - O.lid];
    for (const s of [-1, 1]) {
      const x = T * 4.3 + s * 6.9 * (1 - 0.06 * T * s);
      const n = 1 - 0.08 * T * s;
      if (open < 0.22) {
        bow(x, 1.1, 3.4, 1.35);
        continue;
      }
      if (D < 0.97) oval(x, 0.6, mix(4, 3, D) * n, mix(5.7, 4.6, D) * open, '#fff', 0.85 * (1 - D * 0.4));
      const [px, py] = [x + O.gaze[0] * 1.55 * (1 - D), 0.6 + O.gaze[1] * 1.7 * (1 - D) * open];
      g.save();
      g.beginPath();
      g.ellipse(x, 0.6, mix(4, 3.2, D) * n, mix(5.7, 4.8, D) * open, 0, 0, 7);
      g.clip();
      oval(px, py, mix(2.6, 3.05, D) * n, mix(3.7, 4.65, D) * open, '#22262e');
      oval(px + 0.5, py - 1.5 * open, 0.72, 0.8 * open, `rgb(255 255 255 / ${1 - D})`);
      g.restore();
    }
    const mx = T * 4.7;
    if (O.mouth < 0.2) bow(mx, 9, 3, 1.3);
    else {
      const [w, h] = [mix(2.6, 4.1, O.mouth), mix(2.6, 5.6, O.mouth)];
      g.beginPath();
      g.moveTo(mx - w, 8);
      g.quadraticCurveTo(mx, 9.2, mx + w, 8);
      g.quadraticCurveTo(mx + w * 1.05, 8 + h, mx, 8 + h);
      g.quadraticCurveTo(mx - w * 1.05, 8 + h, mx - w, 8);
      g.closePath();
      fill('#22262e');
      stroke(0.9);
      g.clip();
      oval(mx - 0.3, 8.4 + h, 2.5, 1.9, `rgb(233 120 72 / ${soft((O.mouth - 0.55) / 0.4)})`);
    }
    g.restore();

    // z z z
    const zs = (O.sleep - 0.6) * 2.5 * hold(NAP - O.quiet, 0, 1);
    for (let i = 0; i < 3 && zs > 0; i++) {
      const u = (time * 0.3 + i / 3) % 1;
      const n = 1.7 + u * 2.5;
      const [x, y] = [H.x + (O.turn >= 0 ? 1 : -1) * (13 + u * 13 + Math.sin(u * 7 + i) * 1.6), H.y - 17 - u * 25];
      g.beginPath();
      g.moveTo(x - n, y - n);
      g.lineTo(x + n, y - n);
      g.lineTo(x - n, y + n);
      g.lineTo(x + n, y + n);
      stroke(1.25, `rgb(240 130 62 / ${Math.sin(Math.PI * u) * zs})`);
    }
  }

  // ---- when it is painted

  const NAP = 60; // so long one sees it breathe. Then it sleeps on without moving, which costs nothing
  let next = 0;
  let last = 0;

  function beat(t) {
    next = 0;
    if (!host.isConnected || away) return;
    const d = Math.min(0.07, (t - last) / 1000);
    last = t;
    const n = Math.max(1, Math.ceil(d / 0.005));
    for (let i = 0; i < n; i++) live(d / n);
    paint();
    if (O.quiet < NAP + 0.2) next = setTimeout(requestAnimationFrame, O.sleep > 0.98 ? 80 : 8, beat); // about 60 pictures a second, and 10 while it sleeps
  }

  function start() {
    if (!O.set || !host.isConnected || away) return;
    if (still.matches) { // no movement: it is just where it belongs
      if (O.goal) Object.assign(O, { x: O.goal[0], y: O.goal[1], vx: 0, vy: 0 });
      for (let i = 0; i < 200; i++) live(0.01);
      return paint();
    }
    if (next) return;
    last = performance.now();
    next = 1;
    requestAnimationFrame(beat);
  }

  /** Puts it into the page, above everything else. */
  function show(from) {
    if (!host.isConnected) document.documentElement.append(host);
    const now = document.querySelector('dialog:modal') ?? document.querySelector('[popover]:popover-open:not(claude-mark)');
    if (!host.matches(':popover-open')) host.showPopover();
    else if (now && now !== over) {
      host.hidePopover(); // something opened above it
      host.showPopover();
    }
    over = now;
    all.style.zoom = 1 / (host.currentCSSZoom || 1); // a website may enlarge all of itself, and the ghost would miss its goal
    if (!O.set) { // it comes out of its corner, or goes on where it was on the page before
      const [x, y] = from ? spot(...from) : home();
      Object.assign(O, { set: true, x: x / Z, y: y / Z, look: [innerWidth / 2 / Z, innerHeight / 2 / Z], seen: slept ? 1 : 0 });
    }
    start();
  }

  // ---- what it does

  /** Its corner. When the website has something of its own there, for example a chat, it takes the other one. */
  function home() {
    const y = innerHeight - (FLOOR + 5) * Z;
    const taken = x => {
      for (let e = document.elementFromPoint(x, y + 20); e && e !== document.body; e = e.parentElement) {
        const r = e.getBoundingClientRect();
        if (/fixed|sticky/.test(getComputedStyle(e).position) && r.width < innerWidth / 2) return true;
      }
    };
    const [right, left] = [innerWidth - 58, 58];
    return [taken(right) && !taken(left) ? left : right, y];
  }

  /** Where it floats to touch something: beside it, so the words stay free. */
  function spot(x, y) {
    const r = document.elementFromPoint(x, y)?.closest('button, a, [role=button], [role=link], [role=tab], [role=menuitem]')?.getBoundingClientRect();
    const beside = r && r.height < 90 && r.width > 60 ? 63 : 44;
    return [x + beside * (x + beside + 45 > innerWidth ? -1 : 1), hold(y - 21 * Z, 30, innerHeight - 40)];
  }

  let idle;
  function aim([x, y]) {
    clearTimeout(idle);
    const to = [x / Z, y / Z];
    if (Math.hypot(to[0] - O.x, to[1] - O.y) > 60) O.pull += 4;
    O.goal = to;
    O.tired = false;
    O.lid = Math.min(O.lid, 0.5);
  }

  /** Nothing to do: it flies to its corner and sleeps there until it is needed. */
  function nap() {
    const at = home();
    aim(at);
    O.reach = null;
    O.casting = 0;
    O.look = [(at[0] + (at[0] > innerWidth / 2 ? -200 : 200)) / Z, (at[1] + 40) / Z];
    if (!still.matches) idle = setTimeout(() => ((O.tired = true), start()), 450);
    else O.tired = true;
    host.dataset.ghost = 'sleeps';
    start();
  }
  function wait(ms) {
    clearTimeout(idle);
    idle = setTimeout(nap, ms);
  }

  /** Where the text in a field ends, as well as one can tell from outside. Of a password only the length counts. */
  function written(field) {
    const r = field.getBoundingClientRect();
    const s = getComputedStyle(field);
    const n = k => parseFloat(s[k]) || 0;
    const line = n('lineHeight') || n('fontSize') * 1.3 || 20;
    if (field.isContentEditable) {
      const at = getSelection();
      const caret = at?.rangeCount ? at.getRangeAt(0).getBoundingClientRect() : r;
      const q = caret.height && caret.height < 80 ? caret : { right: r.left + 60, top: r.top, height: Math.min(r.height, line) };
      return { from: Math.max(r.left, q.right - 160), to: hold(q.right, r.left, r.right), y: q.top + q.height / 2, h: q.height, r };
    }
    const [left, right] = [r.left + n('borderLeftWidth') + n('paddingLeft'), r.right - n('borderRightWidth') - n('paddingRight')];
    const text = field.localName === 'select' ? (field.selectedOptions[0]?.text ?? '') : field.type === 'password' ? '•'.repeat(field.value.length) : String(field.value ?? '');
    const rows = text.split('\n');
    pen.font = `${s.fontStyle} ${s.fontWeight} ${s.fontSize} ${s.fontFamily}`;
    const long = Math.min(right - left, pen.measureText(rows.at(-1).slice(-400)).width);
    const from = s.direction === 'rtl' || /right|end/.test(s.textAlign) ? right - long : s.textAlign === 'center' ? (left + right - long) / 2 : left;
    const y = field.localName === 'textarea' ? Math.min(r.bottom - line / 2 - 2, r.top + n('borderTopWidth') + n('paddingTop') + (rows.length - 0.5) * line) : r.top + r.height / 2;
    return { from, to: from + long, y, h: n('fontSize') * 1.4 || 21, r };
  }

  /** Claude has written there. The light runs over the new text once, however long it is. */
  const ends = new WeakMap(); // field -> where its text ended before
  function wrote(field) {
    const { from, to, y, h, r } = written(field);
    if (r.width < 8 || r.height < 8 || r.bottom < 0 || r.top > innerHeight) return;
    const start_ = ends.get(field);
    ends.set(field, to);
    const x0 = start_ > from && start_ < to ? start_ : from;
    const n = hold(Math.round((to - x0) / 9), 1, 24);
    const step = (to - x0) / n;
    const took = Math.min(0.24, n * 0.05);
    O.look = [to / Z, y / Z];
    aim([Math.min(to + 48, Math.max(r.right - 4, to + 30), innerWidth - 40), hold(y + 19 - FLOOR * Z, 30, innerHeight - 40)]);
    O.at = [to / Z, y / Z];
    O.casting = time + took + 0.1;
    O.reach = null;
    for (let i = 0; i < n; i++) {
      const [t, x] = [time + (took * i) / n, x0 + i * step];
      glows.push({ x0: x / Z, x1: (x + step) / Z, y: y / Z, h: h / Z, t });
      if (Math.random() < 0.75) sparks.push({ x: (x + Math.random() * step) / Z, y: (y + (Math.random() * 0.35 - 0.2) * h) / Z, vx: (Math.random() - 0.5) * 9, vy: -8 - Math.random() * 10, t, life: 0.5 + Math.random() * 0.4, r: 0.55 + Math.random() * 0.75 });
    }
    const at = [...glows.flatMap(q => [q.x0, q.x1]), O.at[0]]; // all that still glows, also in the field before
    const rows = [...glows.map(q => q.y), O.at[1]];
    place = [Math.min(...at) - 14, Math.min(...rows) - 34, Math.max(...at) - Math.min(...at) + 34, Math.max(...rows) - Math.min(...rows) + 54];
    start();
  }
  for (const type of ['input', 'change']) addEventListener(type, e => {
    if (performance.now() > works || !host.isConnected) return;
    const field = e.composedPath()[0];
    if (field?.matches?.('textarea, select, [contenteditable], input:not([type=checkbox], [type=radio], [type=file], [type=range], [type=color], [type=hidden])')) wrote(field);
  }, true);
  addEventListener('resize', () => host.isConnected && (O.tired ? nap() : start()));

  const doing = {
    /** A step begins. */
    work() {
      works = performance.now() + 20_000;
      host.dataset.ghost = 'works';
      if (O.tired) O.tired = false;
      wait(20_000); // if nobody says that it is over, because the connection broke
    },
    /** Claude thinks about the next step. It stays there for a moment. */
    rest() {
      works = performance.now() + 400;
      wait(5000);
    },
    move(x, y) {
      O.look = [x / Z, y / Z];
      aim(spot(x, y));
    },
    press(x, y) {
      doing.move(x, y);
      O.reach = [x / Z, y / Z];
      O.casting = 0;
      const translate = `${x}px ${y}px`;
      ring.animate([{ translate, opacity: 0.8, scale: 0.5 }, { translate, opacity: 0, scale: 1.5 }], { duration: 380, easing: 'ease-out' });
    },
    sleep: () => O.tired || nap(),
  };
  return (what, { x, y, from }) => {
    if (what === 'leave') return void host.remove(); // the user went to another tab
    if (what === 'hide' || what === 'show') { // for a picture: the next one that the browser draws is without it
      away = what === 'hide';
      host.classList.toggle('away', away);
      return void start();
    }
    show(from);
    doing[what](x, y);
    if (what === 'move' || what === 'press') doing.work();
    start();
  };
}

/** What a page has to run for it. A page that still has an older one, from before an update, gets this one instead. */
const code = `(${inPage})()`;
const id = createHash('sha256').update(code).digest('hex').slice(0, 12);
export const drawing = (what, more = {}, known = false) => {
  const run = `(${JSON.stringify(what)}, ${JSON.stringify(more)})`;
  return known ? `void claudeMark${run}` : `document.documentElement instanceof HTMLElement ? void (globalThis.claudeMark?.id === '${id}' ? claudeMark : (globalThis.claudeMark?.('leave', {}), (globalThis.claudeMark = Object.assign(${code}, { id: '${id}' }))))${run} : 0`;
};

/**
 * Draws it. "ask" sends a command to the page, "me" remembers what this tab has already. Nothing here may ever hold up what Claude does, so
 * problems are only passed over. When the page has it already, the command is on its way before this returns, so it comes before the click.
 */
export async function mark(ask, page, me, what, more) {
  for (let i = 0; i < 2; i++) {
    try {
      me.world ??= ask('Page.createIsolatedWorld', { frameId: page, worldName: 'claude-mark' }, me.session).then(r => (me.world = r.executionContextId));
      const contextId = typeof me.world === 'number' ? me.world : await me.world;
      const { result, exceptionDetails } = await ask('Runtime.evaluate', { contextId, expression: drawing(what, more, me.has === id) }, me.session);
      if (!exceptionDetails) {
        if (result?.type === 'undefined') me.has = id;
        return true;
      }
      me.has = undefined;
    } catch {
      me.world = me.has = undefined; // another website came into the tab meanwhile
    }
  }
  return false;
}
