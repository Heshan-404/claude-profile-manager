# Several steps in one call, and answers with only what changed (version 1.6)

Several steps go in one call, every step is checked before it is done, and when the page is not as expected, nothing more is done and Claude gets what is there now.

## The tool `do_steps`
Input:
- `steps`: a list, done one after the other. Each step is an object with one of these:
  - `{"open": "https://…"}` loads a page, `back`, `forward` and `reload` work too. In the tab `pageId`, or in a new background tab when no `pageId` is given.
  - `{"click": target}`, `{"hover": target}`
  - `{"fill": target, "value": "text"}` also for lists (the option's text) and checkboxes ("true"/"false")
  - `{"type": "text"}` types into the field that has the cursor
  - `{"press": "Enter"}` a key or several together
  - `{"wait": "words"}` until these words are on the page
- `pageId`: the tab. Not needed when the first step opens a page, or when the chat has only one tab.
- `find`: also give the lines of the page with these words at the end.
- `picture`: true to get a picture at the end.

A target is a uid from an outline (`3_17`), the words on the thing (`Save`), or a line as the outline writes it (`button "Save"`).
- Words: first what is called exactly so, then what starts so, then what contains it; capital letters do not count. For `fill` only fields count, for `click` things one can click come before plain text. It waits up to 5 seconds for it to appear.
- Several things with these words: nothing is clicked, the answer lists them with their uids and what stands around them. Several links to the same address count as one.
- A uid whose element was replaced by the page: the thing with the same role and name takes its place when there is exactly one. Otherwise it stops.

Before a click, hover or fill: the thing is on the page, it is not disabled (waits up to 3 seconds), it is scrolled into view, and nothing lies on top of it (waits up to 1.5 seconds). Otherwise it stops and says what is in the way.

It stops before the next step when
- a window of the browser asks something (alert, confirm, prompt),
- a new tab opened,
- another page was loaded and the next step names a uid,
- a dialog opened and the next step is `press` (Enter could confirm something nobody has read),
- a field that was filled in this call is marked invalid and the next step is a click or `press`,
- `type` has no field with the cursor,
- a step fails, or the call takes longer than 60 seconds.

The answer (one text, then the picture if asked for):
- First line: `Done: 4 steps.` or `Done: 2 of 4 steps. Step 3, click "Confirm", was not done: <why>`
- `A new tab opened: page 3, <address>` / `The page asks (confirm): "<text>". Answer with handle_dialog.` where it applies
- After another page was loaded: a short outline of it (up to about 2,500 characters). Otherwise `New or changed:` with only the lines that are new or different (up to about 1,200 characters), or `Nothing changed on the page.` What only got a new uid but looks the same is not a change.
- The uids in the answer can be used in the next call.
- With `find`: the lines with these words, instead of the outline or changes.

## The single tools
`click`, `click_at`, `hover`, `fill`, `fill_form`, `press_key`, `type_text`, `drag`, `upload_file`, `handle_dialog`, `navigate_page` and `new_page` answer in the same way: what was done in one line, then only what changed, or the short outline of a new page. They do not list the other tabs any more.

They are not in the list that Claude reads any more when `do_steps` does the same, but older chats can still call them. The list is 10,900 characters long, in 1.5.0 it was 17,619.

## Added while building
- `close`: true closes the tab after the last step, but not when a step was not done.
- `find` takes several words with `|` between them, says which of them are nowhere, and gives a whole sentence around a hit in running text.
- What the page said, or a window that was open only for a moment between two steps, is told ("After step 2 the page said: …").
- After a step that sends something the page gets time: up to 6 seconds for requests to the same site, up to 4 seconds for "Loading…" and moving bars.
- Elements that the page replaced are found again by role, name and place. A thing that comes back as it was is "There again as before".
- A window in front is named, and only its own part of the page is told.
- Menus are one line, a second time only "as on the page before" or what is new in them. Lists show their choices in one line.

## What it saves
Measured on 25 December 2026 with Opus as a helper, the same words for both, all answers right:

| Job | Version | Calls | Characters read | Time |
|---|---|---|---|---|
| Fill in and save two orders, count the waiting ones | 1.5.0 | 21 | 11,500 to 11,700 | 74 to 90 s |
| | 1.6 | 4 to 5 | 5,100 to 5,200 | 45 to 55 s |
| Read three long articles, answer a question about each | 1.5.0 | 12 | 13,900 | 35 s |
| | 1.6 | 3 | 7,000 | 17 s |

In a chat that is already 100,000 tokens long, the first job costs about $0.35 with 1.5.0 and about $0.11 with 1.6 (reading again $0.20, new text $8, writing $20 per million tokens). About five of the 21 calls came from a fault: `fill` never worked on drop-down lists in 1.5.0.
