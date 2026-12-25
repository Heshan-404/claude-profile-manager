// Every tab that Claude opens starts on this page. Its connection to the browser (hub.mjs) calls this function once, and the tab
// joins the group with this name: the one that is open already, or a new one. Then the tab goes on to the website.
globalThis.joinGroup = async ({ title, color }) => {
  const tab = await chrome.tabs.getCurrent();
  const [open] = (await chrome.tabGroups.query({ title })).sort((a, b) => (b.windowId === tab.windowId) - (a.windowId === tab.windowId));
  if (open) return await chrome.tabs.group({ tabIds: tab.id, groupId: open.id });
  const groupId = await chrome.tabs.group({ tabIds: tab.id, createProperties: { windowId: tab.windowId } });
  await chrome.tabGroups.update(groupId, { title, color });
  return groupId;
};
