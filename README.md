# Claude Profile Manager

Use several Claude accounts side by side on Windows. Every profile has its own sign-in, its own chats and its own colour, in the taskbar and beside the clock.

<img src="guide/profiles.png" width="340" alt="The window with the profiles Main, Profile 2 and Studio, each with a button to open it">

Unofficial. Not made by Anthropic. Needs Windows 10 or 11.

## Install

1. Install the [Claude desktop app](https://claude.com/download) and sign in once.
2. Download **[Claude-Profile-Manager-Setup.exe](https://github.com/Heshan-404/claude-profile-manager/releases/latest/download/Claude-Profile-Manager-Setup.exe)** and open it. If your browser asks whether to keep the file, choose **Keep**.
3. If Windows says "Windows protected your PC", click **More info**, then **Run anyway**. It says so for every small program without a paid certificate.
4. Leave **Google sign-in for every profile** ticked and click **Install**. Windows then asks which app to use: choose **Claude Profile Manager**, then **Always**.

<img src="guide/setup.png" width="320" alt="The setup window with two tick boxes and the button Install">

## Add an account

1. Click **New profile**, type a name, pick a colour and click **Create and open**.
2. A second Claude opens. Sign in there with your other account.

<img src="guide/new-profile.png" width="340" alt="A new profile gets a name and a colour">

From then on the profile is like an app of its own. It is in the Start menu as "Claude (its name)", and you can pin its button to the taskbar. You don't need to open the manager first.

## Take chats along

A chat of the Code tab can be in two profiles. Click **Import chats**, choose from which profile to which, tick the chats and click **Import**.

<img src="guide/import.png" width="340" alt="The list of chats, three of them ticked">

- It is one chat in both profiles: new messages appear in both by themselves.
- A message uses the account of the profile you send it from.
- Write in one profile at a time.

## Let Claude use your own browser

Claude Code can work in your own Chrome, Brave or Edge, signed in to your websites, from every profile. You can watch it, and your other tabs stay private.

<img src="guide/browser.png" width="720" alt="A browser with a tab group named Claude. In one of its tabs Claude fills in a form: the page has an orange frame, a label says Claude is working, and Claude's cursor is on the button">

1. Install [Node.js](https://nodejs.org/en/download) (22.12 or newer) if you don't have it.
2. In the manager, open the settings menu (the gear), choose **Use my browser** and pick a browser profile for each Claude profile.
3. Do the two steps that the page then shows: paste the address into your browser and tick the box there. Once is enough.
4. Start a new chat in the Code tab and ask, for example: *Open my browser, go to YouTube and search for lofi music.* The browser asks whether Claude may use it: click **Allow**. It asks once after every start of the browser. If it asks when you did not want anything from Claude, click **Cancel**.

<img src="guide/browser-steps.png" width="340" alt="The page Use my browser with the two steps for the browser">

**Claude's tabs in a named group.** Click **Put Claude's tabs in a named group** on the same page and follow the three steps. They add a small extension that can only make tab groups. "Developer mode" has to stay on there. Everything else works without the extension too, and you can remove it on the same page of the browser.

<img src="guide/tab-group-steps.png" width="340" alt="The three steps that add the small extension">

- Claude sees only the tabs it opens itself. What it does there happens under your name, so it is told to ask before it sends, buys or deletes something.
- It uses Google's free connector, which is downloaded the first time (2.4 MB).
- To save your usage, Claude gets a page as a short text of about 3,000 tokens at most, and asks for more only where it needs it. A picture costs about 1,100.
- If Chrome was closed while Claude's tabs were open, it keeps the group in the bookmarks bar. Right-click it there to delete it.

## Updates

A message tells you when there is a new version. Click **Update**, or switch on **Update automatically** in the settings menu (the gear). Open profiles stay open, and your accounts and chats stay as they are. The last line of that menu shows which version you have.

## What it does on your PC

- It starts the Claude app that is already installed and does not change it.
- It keeps your extra profiles in `%USERPROFILE%\.claude-profiles`. Removing the program (Windows Settings, Apps) keeps them, unless you choose otherwise.
- It looks for new versions on this page. It sends nothing about you, your accounts or your chats.
