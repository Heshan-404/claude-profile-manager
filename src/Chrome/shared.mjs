// What the small programs for the user's browser have in common: where things are, what was picked in Claude Profile Manager,
// and what the browser's own files say. Nothing here changes anything.
import { execFile } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';

export const here = import.meta.dirname; // …\.claude-profiles\chrome

/** Google's connector, exactly this version. The manager downloads it and checks that it is the published one. */
export const version = '1.17.0';
export const connector = path.join(here, `connector-${version}`, 'out', 'Default', 'gen', 'src');

const profilesFolder = path.dirname(here);
const local = process.env.LOCALAPPDATA ?? path.join(process.env.USERPROFILE, 'AppData', 'Local');

/** A problem that Claude can explain to the user in its own words. */
export class Problem extends Error {}

export function read(file) {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
  } catch {
    return undefined;
  }
}

/** The browsers it works with. All of them are built on Chromium, as Chrome is, and keep their files the same way. */
const browsers = read(path.join(here, 'browsers.json')) ?? {};

/** One of them, as its own files on this PC describe it. The CPM_ variables are only for the tests, which use empty browsers of their own. */
export function browser(id) {
  const { name, folder, program } = browsers[id];
  const forTests = what => process.env[`CPM_${id.toUpperCase()}_${what}`];
  const data = forTests('DATA') ?? path.join(local, folder, 'User Data');
  return {
    id,
    name,
    /** The place where the user lets Claude in. */
    address: `${id}://inspect/#remote-debugging`,
    /**
     * Where the chats find the shared connection to it. It is on this PC only and different for every Windows user. The number goes up
     * when the two talk to each other in another way: chats that were open during an update go on with the older connection.
     */
    pipe: '\\\\.\\pipe\\claude-my-browser-' + createHash('sha256').update(`${here.toLowerCase()} ${id} 3`).digest('hex').slice(0, 24),
    /** It keeps this file open as long as it runs. */
    isOpen: () => fs.existsSync(path.join(data, 'lockfile')),
    /** Whether it has this profile. While it writes its list, the file cannot be read for a moment. */
    async has(folder) {
      for (let i = 0; i < 20; i++) {
        const all = read(path.join(data, 'Local State'))?.profile?.info_cache;
        if (all) return Boolean(all[folder]);
        await pause(100);
      }
      return false;
    },
    /** Where it answers once "Allow remote debugging" is ticked there. */
    answersAt() {
      try {
        const [port, where] = fs.readFileSync(path.join(data, 'DevToolsActivePort'), 'utf8').split('\n').map(x => x.trim());
        return Number(port) > 0 && where ? { port: Number(port), where } : undefined;
      } catch {
        return undefined;
      }
    },
    program() {
      const places = [process.env.ProgramFiles, process.env['ProgramFiles(x86)'], local].filter(Boolean).map(p => path.join(p, folder, 'Application', program));
      return [forTests('EXE'), ...places].find(p => p && fs.existsSync(p));
    },
    extra: JSON.parse(forTests('ARGS') ?? '[]'),
  };
}

/** Calls "each" with every line that arrives. */
export function lines(stream, each) {
  let parts = [];
  stream.on('data', piece => {
    let from = 0;
    for (let end; (end = piece.indexOf(10, from)) >= 0; from = end + 1) {
      parts.push(piece.subarray(from, end));
      const line = Buffer.concat(parts).toString('utf8').trim();
      parts = [];
      if (line) each(line);
    }
    if (from < piece.length) parts.push(piece.subarray(from));
  });
}

/** The Claude profiles as the manager keeps them. "chrome" is what was picked for it: the browser and the folder of its profile, like "brave/Profile 3". */
export const claudeProfiles = () => read(path.join(profilesFolder, 'profiles.json'))?.profiles;

/**
 * The browser and its profile that are picked for this Claude profile, or undefined when it is off.
 * When nobody knows which Claude profile it is, there is an answer only if it is the same for all of them.
 */
export function picked(id, all = claudeProfiles() ?? []) {
  const mine = id ? all.filter(p => p.id === id) : all;
  const pick = mine[0]?.chrome;
  if (!pick || !mine.every(p => p.chrome === pick)) return undefined;
  const [, browser = 'chrome', folder] = /^(?:([a-z]+)\/)?(.+)$/.exec(pick);
  return browsers[browser] && { browser, folder };
}

/**
 * The first page of every tab that Claude opens, when the user has added the small extension "Claude tab group" to the browser:
 * only an extension can make a tab group. Its id follows from the key in its manifest.
 */
export const groupPage = (() => {
  const key = read(path.join(here, 'Claude tab group', 'manifest.json'))?.key;
  const id = key && createHash('sha256').update(Buffer.from(key, 'base64')).digest('hex').slice(0, 32).replace(/./g, x => String.fromCharCode(97 + parseInt(x, 16)));
  return id && `chrome-extension://${id}/tab.html`;
})();

let mine;
/** The Claude profile this chat runs in. Every profile has its own copy of Claude Code, so the place of the program that started us tells it. */
export function myProfile() {
  // Windows takes a second or two for this answer, so it is asked only when a chat needs it, and only once.
  mine ??= new Promise(done => {
    const shell = path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe');
    execFile(shell, ['-NoProfile', '-NonInteractive', '-Command', `(Get-Process -Id ${process.ppid}).Path`], { windowsHide: true, timeout: 20_000 }, (_, out) => {
      const program = String(out ?? '').trim().toLowerCase();
      const extra = (claudeProfiles() ?? []).find(p => p.id !== 'main' && program.startsWith(path.join(profilesFolder, p.id).toLowerCase() + '\\'));
      done(program ? extra?.id ?? 'main' : undefined);
    });
  });
  return mine;
}

/** Whether this chat may use a browser. Mostly it is on or off for all profiles, and nobody has to be asked. */
export async function isOn() {
  const all = claudeProfiles() ?? [];
  const on = all.filter(p => p.chrome).length;
  return on === all.length ? on > 0 : on > 0 && Boolean(picked(await myProfile()));
}

export const pause = ms => new Promise(done => setTimeout(done, ms));
