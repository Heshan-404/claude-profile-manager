// Lets Claude Code use the user's own browser. Claude Code starts this program with every chat, so it stays small:
// it only says which tools there are. The connector itself is loaded when the chat uses the browser for the first time.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { here, isOn, lines, myProfile, read, version } from './shared.mjs';

const instructions = `The user's own browser (Chrome, Brave or Edge), in the browser profile they picked in Claude Profile Manager. It is signed in to their sites.
Use it when the user asks for their own browser, or when a page needs their sign-ins. You see and control only tabs you opened, the user's other tabs stay private.
Work with do_steps: it opens a tab in the background and does several steps in one call. Put in all steps you can foresee, because with every call you read this whole chat again. The answer shows what is new on the page.
Read cheaply: take_snapshot gives a short outline, with "find" only what you look for, with "uid" one part, with "text" an article. Pictures are for how something looks, and click_at for things without a uid. To load more of an endless page, press End.
What you do happens under the user's accounts: ask before you send, buy, publish or delete something there. Close your tabs with your last call (close), unless the user wants to see them.`;

/** The manager puts a helper into Claude Code that has only these tools. Claude is told of it only when it is there. */
const helper = path.join(process.env.CLAUDE_CONFIG_DIR ?? path.join(os.homedir(), '.claude'), 'agents', 'my-browser.md');
const forHelper = '\nA job of more than about six calls belongs to the agent my-browser. It has only this browser and starts empty, so every step costs a fraction, and your tabs are its tabs too.';

/** Tools of the connector that do not fit here: they change the user's window, open developer windows in it or are only for building websites. */
const hidden = new Set(['resize_page', 'open_devtools', 'reveal_in_devtools', 'get_devtools_comments', 'resolve_devtools_comment', 'lighthouse_audit', 'performance_start_trace', 'performance_stop_trace', 'performance_analyze_insight', 'performance_analyze_custom_track', 'screencast_start', 'screencast_stop', 'take_heapsnapshot', 'set_logpoints', 'get_css_styles']);
/**
 * do_steps does what these do, and several of it at once. Every tool in the list costs, and one step at a time is the expensive way,
 * so Claude is not told of them. They still work for a chat that knows them from before an update.
 */
const covered = new Set(['click', 'hover', 'fill', 'fill_form', 'press_key', 'type_text', 'wait_for', 'new_page', 'navigate_page']);

const text = description => ({ type: 'string', description });
const steps = {
  name: 'do_steps',
  description: 'Works in a tab: opens a page, clicks, fills, types, presses keys, waits, all in one call. Put in every step you can foresee, that is much cheaper than single calls. Each step is checked first. If the page is not as expected, it stops there and says why. The answer has only what is new on the page, with uids for the next call.',
  inputSchema: {
    type: 'object',
    properties: {
      steps: {
        type: 'array',
        minItems: 1,
        description: 'One after the other. Each has one of open, click, fill, type, press, hover, wait. Things are named by uid or by words on them, a part is enough (Save for "Save changes"), also as in the outline (button "Save").',
        items: {
          type: 'object',
          properties: {
            open: text('Loads this URL, without pageId in a new tab in the background. Also: back, forward, reload'),
            click: text('uid or words'),
            fill: text('uid or name of a field, list or checkbox'),
            value: text('For fill: the text, the choice, or true/false'),
            type: text('Text for the field that has the cursor'),
            press: text('A key or several, like Enter or Control+A'),
            hover: text('uid or words'),
            wait: text('Until these words are on the page'),
            in: text('If several things have the same words: words from the entry or dialog it is in'),
            double: { type: 'boolean', description: 'Double click' },
          },
          additionalProperties: false,
        },
      },
      pageId: { type: 'number', description: 'The tab. Not needed if you have only one, or if the first step opens a new one' },
      find: text('What you want to know from the page then: only lines with these words are given. Several with |, like price|delivery'),
      picture: { type: 'boolean', description: 'Also a picture at the end' },
      close: { type: 'boolean', description: 'Then close the tab, when you need it no more. The answer is the same' },
    },
    required: ['steps'],
    additionalProperties: false,
  },
};
/** What Claude reads about the tools, where this is shorter or says more than the connector's own words: it pays for every word. */
const words = {
  list_pages: { is: "Lists the tabs you opened in the user's browser. Their other tabs are not shown." },
  close_page: { is: 'Closes a tab you opened.' },
  select_page: { is: 'Shows one of your tabs to the user, with bringToFront.', params: { bringToFront: 'true' } },
  take_snapshot: {
    is: 'The page as a short outline. Lines start with the uid that do_steps and the others take. Long pages are cut, and the outline says where.',
    less: ['verbose'],
    more: { find: text('Only the entries with these words, several with |. Cheapest way to a fact, button or field.'), uid: text('Only this part of the page, in more detail'), text: { type: 'boolean', description: 'The main text for reading, without uids' }, from: { type: 'integer', description: 'With text: skip so many characters' } },
    params: { filePath: 'Save the whole page text to this file instead' },
  },
  take_screenshot: { is: 'A picture of what is in view in the tab.', less: ['omitBackground', 'format', 'quality'], params: { uid: 'Only this element', fullPage: 'The whole page, also what is not in view. Small to read on long pages.', filePath: 'Save it to this file instead' } },
  click_at: { is: 'Clicks at a place in the last picture of the tab (take_screenshot without uid and fullPage). For maps, drawings and other things without a uid.', less: ['includeSnapshot'], params: { x: 'From the left edge of the picture', y: 'From its top edge', dblClick: 'Double click' } },
  drag: { is: 'Drags one element onto another.', less: ['includeSnapshot'], params: { from_uid: 'What to drag', to_uid: 'Where to drop it' } },
  upload_file: { is: 'Puts files of this PC into a file field.', less: ['includeSnapshot'], params: { uid: 'The file field, or the button that opens the file window', filePaths: 'Full paths of files on this PC' } },
  handle_dialog: { is: 'Answers a window of the browser: alert, confirm or prompt.', params: { action: 'accept is OK, dismiss is Cancel', promptText: 'The answer to a prompt' } },
  emulate: {
    is: 'Shows the tab as on another device or with other settings. Each call replaces all of them, without any the tab is as before.',
    less: ['forcedColors', 'prefersContrast', 'extraHttpHeaders'],
    params: { networkConditions: 'A slower network', cpuThrottlingRate: 'So many times slower', geolocation: 'latitude,longitude', userAgent: 'Another user agent', colorScheme: 'Dark or light', prefersReducedMotion: 'Less movement', viewport: 'width x height x pixel ratio, like 390x844x3,mobile,touch (also ,landscape)' },
  },
  evaluate_script: {
    is: 'Runs JavaScript in the page and gives what it returns, as JSON.',
    less: ['format'],
    params: { function: 'Like () => document.title, or async (el) => el.innerText with args', sourcePath: 'A file with the script, instead of function', args: 'uids of elements for the function', filePath: 'Save the result to this file instead', dialogAction: 'accept (default), dismiss, or the answer to a prompt', waitForStableDom: 'false if it only reads. Default true.' },
  },
  get_network_request: { is: 'One request with its headers and contents.', params: { reqid: 'From list_network_requests', requestFilePath: 'Save what was sent to this file instead', responseFilePath: 'Save the answer to this file instead' } },
  get_console_message: { is: 'One message of the console in full.', params: { msgid: 'From list_console_messages' } },
  list_console_messages: { is: 'The messages in the console since the page was loaded.', params: { pageSize: 'Default 30', pageIdx: 'From 0', types: 'Only these kinds', includeStackTraces: 'Also where they come from' }, less: ['includePreservedMessages'] },
  list_network_requests: { is: 'The latest requests of the tab since the page was loaded.', params: { pageSize: 'Default 30', pageIdx: 'From 0', resourceTypes: 'Only these kinds' }, less: ['includePreservedRequests'] },
};
const everywhere = { pageId: 'The tab' };

function fit(tool) {
  const w = words[tool.name] ?? {};
  const schema = { ...tool.inputSchema, properties: { ...tool.inputSchema.properties, ...w.more } };
  for (const k of w.less ?? []) delete schema.properties[k];
  delete schema.$schema; // it says only which grammar this is written in
  for (const [k, p] of Object.entries(schema.properties)) schema.properties[k] = { ...p, description: w.params?.[k] ?? everywhere[k] ?? p.description };
  return { ...tool, description: w.is ?? tool.description, inputSchema: schema };
}
const list = path.join(here, 'tools.json');
const say = m => process.stdout.write(JSON.stringify(m) + '\n');
let hello;
let connector;

/** Loads Google's connector and tells it what Claude Code said at the start. */
function load() {
  connector ??= (async () => {
    const profile = myProfile(); // both take a moment, so they go side by side
    const { start } = await import('./chat.mjs');
    let first;
    const ready = new Promise(done => (first = done));
    const give = await start(await profile, m => {
      const only = m.result?.content?.length === 1 && m.result.content[0];
      if (only && only.type === 'text' && !only.text.trim()) only.text = 'No tab of yours is open. Open one with do_steps.';
      if (m.id === 'start') first();
      else say(m);
    });
    give({ jsonrpc: '2.0', id: 'start', method: 'initialize', params: hello });
    await ready;
    give({ jsonrpc: '2.0', method: 'notifications/initialized' });
    return give;
  })();
  connector.catch(() => (connector = undefined));
  return connector;
}

/** The list of tools, as the connector gives it. It is asked once and then kept in a file. */
async function tools() {
  const known = read(list);
  if (known?.version === version) return known.tools;
  const { start } = await import('./chat.mjs');
  const all = await new Promise((ok, no) => {
    start('main', m => {
      if (m.id === 'start') ok(m.result?.tools);
    }).then(give => {
      give({ jsonrpc: '2.0', id: 'hello', method: 'initialize', params: { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'claude-profile-manager', version: '1' } } });
      give({ jsonrpc: '2.0', method: 'notifications/initialized' });
      give({ jsonrpc: '2.0', id: 'start', method: 'tools/list', params: {} });
    }, no);
  });
  const mine = [steps, ...all.filter(t => !hidden.has(t.name) && !covered.has(t.name)).map(fit)];
  try {
    fs.writeFileSync(list, JSON.stringify({ version, tools: mine }));
  } catch { /* then it is asked again next time */ }
  return mine;
}

async function answer(m) {
  switch (m.method) {
    case 'initialize': {
      hello = m.params;
      const known = ['2025-11-25', '2025-06-18', '2025-03-26', '2024-11-05'];
      return {
        protocolVersion: known.includes(hello.protocolVersion) ? hello.protocolVersion : known[0],
        capabilities: { tools: {} },
        serverInfo: { name: 'my-browser', title: 'My browser', version },
        ...((await isOn()) ? { instructions: instructions + (fs.existsSync(helper) ? forHelper : '') } : {}),
      };
    }
    case 'ping':
      return {};
    case 'tools/list':
      return { tools: (await isOn()) ? await tools() : [] };
    case 'tools/call':
      if (hidden.has(m.params?.name)) return { isError: true, content: [{ type: 'text', text: `${m.params.name} is not available in the user's own browser.` }] };
      try {
        (await load())(m);
        return undefined; // the connector answers
      } catch (e) {
        return { isError: true, content: [{ type: 'text', text: `The connector for the browser could not be loaded: ${e.message}` }] };
      }
    default:
      throw new Error('Method not found');
  }
}

if (process.argv[2] === 'prepare') {
  // Asked by the manager after the download: everything loads, and the list of tools is there.
  fs.rmSync(list, { force: true });
  const found = await tools();
  process.stdout.write(`${found.length} tools\n`);
  process.exit(found.length > 10 && read(list) ? 0 : 1);
}

lines(process.stdin, async text => {
  const m = JSON.parse(text);
  if (m.method === undefined || m.id === undefined) {
    if (m.method !== 'notifications/initialized') (await connector?.catch(() => undefined))?.(m); // answers to the connector's own questions
    return;
  }
  try {
    const result = await answer(m);
    if (result) say({ jsonrpc: '2.0', id: m.id, result });
  } catch (e) {
    say({ jsonrpc: '2.0', id: m.id, error: { code: -32601, message: e.message } });
  }
});
process.stdin.on('end', () => process.exit(0));
process.on('unhandledRejection', e => console.error(e));
