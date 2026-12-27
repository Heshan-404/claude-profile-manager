# How Claude Profile Manager works

Runs several Claude accounts side by side on Windows. Every profile has its own sign-in, chats, taskbar button and icon colour. Unofficial, not made by Anthropic.

## How it works
- It always starts the official, unchanged Claude and only gives each extra profile its own data folder (`--user-data-dir`). So all profiles run the same Claude and update together.
- Windows installs a Claude update only when no Claude window is open in any profile. "Restart all" closes the open profiles, waits for the update and opens them again.
- A small helper without a window (`--watch`) gives the windows of extra profiles their own taskbar button. It ends 90 seconds after the last extra profile closes.
- The same helper gives the star that every open Claude has beside the clock the colour and the name of its profile, Main too (`TrayIcons.cs`). It sends Windows a new picture and text for the icon that Claude made. The star is Claude's own file (`resources\Tray-Win32-Dark.ico`), only coloured, and a little lighter or darker where the taskbar needs it; a Claude without that file gets the icon with its tile. Claude puts its white star back when the taskbar turns light or dark or starts anew; the helper notices that within 2 seconds. With only Main open there is no helper, so the icon stays white after a new start of Claude.
- The manager has one window; a second start brings it forward. Closed in the middle of something (restart, removal, import), it finishes that without a window first. A process that hangs while closing is gone after three seconds, and it never blocks the next start.
- Icons are made on the PC from the installed Claude's own icon. Nothing from Claude is part of this program.
- Links from the browser (`claude://`), for example after a Google sign-in, go to Main unless Windows is told to use this program for them. Then it asks which profile a link is for. The setup window offers that at the first installation ("Google sign-in for every profile"), later it is in the settings menu.

## Importing and syncing chats
Only chats of Claude's Code tab. Normal chats are stored online in their own account.
- All profiles read the messages of a Code chat from the same file (`%USERPROFILE%\.claude\projects`). Only the list of chats is separate. "Import chats" gives Claude its own link `claude://resume?session=...`, and Claude adds the chat to the other profile's list. Nothing is copied.
- A main chat takes its sub-sessions along, on all levels, but no archived ones. One in which Claude is working stays, and the page says so; one that gets busy while the others come in is tried once more at the end. Which chat stands under which follows Claude's sidebar: started from it, a fork of it, or put there with "Nest under".
- Claude's link cannot say where an imported chat belongs. So the program notes it (`SubSessions`, `%USERPROFILE%\.claude-profiles\sub-sessions\waiting.txt`) and does it while the profile is closed, because an open Claude keeps its list in memory and would write over it: right before it opens the profile, or by the helper. That is why the profile that they came into restarts once after the import. The manager does this by itself when nobody is disturbed: its window is not in front, and Claude has no working chat, nothing in the background, no timer and no Cowork task there (`CodeProcess.AtWork`). Otherwise the page and the main window offer "Restart", and ask first when that would stop something. It adds one field, `displayParentSessionId`, to the entry that Claude made for the chat. "Nest under" in Claude's sidebar writes the same field, and Claude uses it only to show the chat there. The entry as it was is kept beside the note for 30 days. When anything is not as expected, the entry stays as it is and the chat stands on its own; "Nest under" then does it by hand.
- An open Claude does not read the file again by itself. So the helper (`ChatSync`) looks every 1 to 2 seconds. When one profile has finished writing in a shared chat, it ends the idle Claude Code process of the other profile, which still remembers the old chat (exit code 0; Claude starts it again by itself), and shows the chat again if it is on that window's screen, without bringing the window to the front.
- Claude deletes the messages when a chat is deleted in one profile. The helper keeps a second copy of shared chats in `%USERPROFILE%\.claude-profiles\shared-chats` and puts the messages back while another profile still has the chat. An hour after only one profile has the chat, the copy goes; removing the program takes all copies away. It stops copying when less than 1 GB is free.
- A message uses the account of the profile it is sent from.

## Use my browser
Claude's own browser extension belongs to one Claude account. This page lets Claude Code of every profile work in the user's own Chrome, Brave or Edge instead, each in the browser profile that is picked for it. The usage stays with the profile that sends the message.
- The browsers are listed in `src/Chrome/browsers.json`, for the program and the small programs alike. Everything else is the same for all of them, because they are built on Chromium; in the code "Chrome" means whichever it is. Google promises its connector only for Chrome; Brave and Edge are checked with version 159. Firefox is built differently and cannot work this way.
- Google's connector (`chrome-devtools-mcp`, BSD-3) does the work in the browser. Always one fixed version: `MyChrome.cs` downloads it from npm at the first pick (2.4 MB) and accepts only the published file (SHA-512). It needs Node.js 22.12 or newer.
- Claude Code gets one user-wide entry, `my-browser`, through its own command `claude mcp add`. All profiles share it. With the last "Off", and when this program is removed, the entry goes.
- The browser asks "Allow remote debugging?" for every new connection. So `src/Chrome/hub.mjs` keeps one connection per browser for all chats, and one click lasts until the browser is closed. It listens on a pipe of this Windows user, never on the network, writes down nothing about web pages, and ends by itself (browser closed, nobody uses it any more, or 8 hours without use).
- A chat sees and controls only the tabs it opened itself and windows these opened. Everything that reaches further is refused: other tabs, all cookies, downloads, extensions, the browser's own settings (`beyond` and `allowed` in `hub.mjs`).
- New tabs open in the background in the picked browser profile, also when another one was used last. Chrome draws background tabs only once a second, so while a chat works in a tab, a stream of tiny pictures that nobody looks at keeps it awake.
- While a chat works in the tab that the user has in front, a small ghost shows it (`mark.mjs`): it flies to what Claude clicks and touches it, floats beside the text that Claude writes and lets it glow for a moment, and sleeps in a corner of the window when there is nothing to do. It is painted into the page with a canvas of its own, apart from the website's scripts, and takes no clicks. Its body hangs on a soft spine and its hem on a row of small weights, so the cloth moves by itself.
- Nobody waits for the ghost. A click goes to the page at once, and the ghost flies to wherever Claude is by then. Before version 1.6 every click in the visible tab waited for a cursor; six clicks took 2.7 seconds and take 1.6 now.
- Asleep it needs about 17 % of one processor core, after a minute nothing any more: it goes on sleeping without moving. There is none in tabs in the background while Claude works there. With Windows' animation effects off it does not fly, it is just where it belongs.
- Claude's own pictures and texts never contain the ghost. Before a picture `hub.mjs` hides it and lets the browser draw the page once more, because a stream of pictures begins with what was drawn last.
- `do_steps` (`steps.mjs`) does several things with one call, because with every call Claude reads its whole chat again. The page is looked at before each step; when it is not as Claude expects it, the rest is not done. The answer says only what is new on the page. All rules and the measured numbers are in `docs/STEPS.md`.
- `src/Claude/my-browser.md` is a helper for Claude Code (a "subagent"). It is put into `~/.claude/agents` together with the entry above and goes with it; a file of the user's own with that name stays as it is. Longer browser jobs then run in the helper's own small chat, and the big one gets only the result.
- Claude's tabs come into one tab group per Claude profile ("Claude", "Claude · Studio" in the profile's colour), if the user has added the small extension in `src/Chrome/Claude tab group`. Only an extension can make a group, and only the user can add one. Every new tab starts on the extension's page, joins the group there and goes on to the website; the page leaves no trace in the history of the tab. Its only permission is `tabGroups`. Its id follows from the `key` in its manifest, so never change that key. The browser switches the extension off when "Developer mode" is off.
- What Claude reads is kept short, because every word costs: `outline.mjs` turns the page into an outline of at most about 6,000 characters (about 3,000 tokens; Google's own text was up to twenty times longer), says where something is left out, and gives any part, a search or the plain text when Claude asks for it. Menus are one line, and only named again when something in them is new. Pictures are at most 1280 pixels wide (about 1,100 tokens). Tools that a chat rarely needs, or that `do_steps` does better, are not offered (`my-browser.mjs`).
- `chat.mjs` changes a few things in Google's connector while it runs: slow websites get 30 seconds instead of 10, and the tab stays; rich text editors get their text by the keyboard; a list shows its options at once. A new version of the connector needs all tests of this part again.
- `my-browser.mjs` is what Claude Code starts with every chat. It stays small (about 20 MB) and loads the connector only when the chat uses the browser.
- Chats and the helper that keeps the connection must speak the same language. When that changes, raise the number in `pipe` (`shared.mjs`): chats that were open during an update go on with the older helper, new chats get a new one, and the browser asks once more.
- A chat finds out its Claude profile by the place of the Claude Code that started it. If that fails, it gets the browser only when all profiles use the same browser profile.
- This program never starts a browser, never ticks its setting and never clicks "Allow". Only the user does.

## Updates of this program
- Every copy looks at one page on GitHub (`PublicPage` in `src/Core/Updates.cs`): the window when it opens and every 6 hours, the helper 2 minutes after it starts and every 6 hours.
- As it comes, a new version is only announced: by the bar in the window, which stays until it is installed and shows how far the download is, and by a message from Windows (once a week) when nobody has the window in front. "Update automatically" (setup window or settings menu) installs it when the window closes or while it is closed.
- The page holds the setup file and a note (`update.txt`): version, size, SHA-256 and one sentence about what is new, signed with a key that exists only on the publisher's PC. A copy accepts nothing else, and nothing older than itself.
- The new version first has to open its own window and find the same number of profiles. Then it takes the place of the program file. If anything fails, the version before stays or comes back, and that version is not tried again by itself.
- Only the program file changes. Claude, the profile folders, the sign-ins and the chats are never touched, and open profiles stay open. The list of profiles is copied to `profiles.json.before-update` first.

## Where things are
- Profiles and the list: `%USERPROFILE%\.claude-profiles` (`profiles.json`, one folder per profile, `manager.log`)
- Program: `%LOCALAPPDATA%\Programs\Claude Profile Manager`

## Build
Only needs what is part of Windows (.NET Framework 4.8, C# 5).
- `build.cmd` makes `dist\Claude Profile Manager Setup.exe`. That one file is the installer, the update and the program.
- `build.cmd dev` makes the test version in `obj\Dev\bin`.

## Known limits
- Not tested with a real Claude update while several profiles are open, or with the older (non-Store) Claude installer.
- When this program handles `claude://` links, Claude finishes connector sign-ins in the browser instead of inside the app.
- Imports and syncing depend on how Claude stores Code chats (checked with Claude 20.3155.1 and Claude Code 2.1.358). They need Claude's own link; without it the import page says that Claude did not take the chat.
- Imported sub-sessions stand under their main chat only after a start of that profile. The manager does it at the end of the import, or offers it. When Main was closed and opened with Claude's own icon and the helper did not run, it takes one more start. Sub-sessions that were imported before version 1.6 stay where they are.
- An imported family only looks like one: Claude gives every imported chat a new id, so a main chat gets no notes from its imported sub-sessions and cannot reach them under their old ids. The old profile still has the real links. While it is open, it can wake its own copy of the main chat and write into the same messages, also by itself when a usage limit ends.
- "Use my browser" depends on the browser's own setting "Allow remote debugging" (checked with Chrome, Brave and Edge 159). Chats that were open before it was switched on do not have it, and chats that were open during an update keep the tools they had. The helper `my-browser` is known only in chats that start after it was added.
- A website that forbids all scripts in itself shows no ghost.
- Chrome and Edge save tab groups by themselves. When the browser is closed while Claude's tabs are open, the group stays as an entry in the bookmarks bar. No program can take it away; Brave opens the tabs and the group again.
- Write in one profile at a time. Messages sent in both at the same moment split the chat.
- `/clear` and an older kind of rewind give a chat a new id. Then it is no longer shared and can be imported again.
- When a deleted chat is put back, its messages come back, but not the saved outputs of its subagents and tools.
- The setup file is not signed, so Windows SmartScreen warns when it was downloaded.
