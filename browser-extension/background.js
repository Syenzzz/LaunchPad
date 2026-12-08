const BRIDGE_BASE = "http://127.0.0.1:47891";
const MENU_PAGE_ID = "launchpad-import-page";
const MENU_LINK_ID = "launchpad-import-link";

function createMenus() {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: MENU_PAGE_ID,
      title: "导入当前网页到 LaunchPad",
      contexts: ["page"]
    });
    chrome.contextMenus.create({
      id: MENU_LINK_ID,
      title: "导入此链接到 LaunchPad",
      contexts: ["link"]
    });
  });
}

chrome.runtime.onInstalled.addListener(createMenus);
chrome.runtime.onStartup.addListener(createMenus);

async function flashBadge(tabId, text, color) {
  try {
    await chrome.action.setBadgeBackgroundColor({ tabId, color });
    await chrome.action.setBadgeText({ tabId, text });
    setTimeout(() => {
      chrome.action.setBadgeText({ tabId, text: "" }).catch(() => {});
    }, 2400);
  } catch {
    // Ignore if tab closed
  }
}

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  const isLink = info.menuItemId === MENU_LINK_ID;
  const targetUrl = isLink ? info.linkUrl : (info.pageUrl || tab?.url || "");
  if (!targetUrl || (!targetUrl.startsWith("http://") && !targetUrl.startsWith("https://"))) {
    if (tab?.id) await flashBadge(tab.id, "!", "#C44848");
    return;
  }

  const title = isLink ? (info.selectionText || "") : (tab?.title || "");
  const favicon = isLink ? "" : (tab?.favIconUrl || "");

  try {
    const res = await fetch(`${BRIDGE_BASE}/api/import-url`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ url: targetUrl, title, favicon })
    });
    const data = await res.json();
    if (tab?.id) {
      if (res.ok && data.ok) {
        await flashBadge(tab.id, data.added ? "✓" : "•", data.added ? "#2E9E6B" : "#6B7280");
      } else {
        await flashBadge(tab.id, "!", "#C44848");
      }
    }
  } catch {
    if (tab?.id) await flashBadge(tab.id, "!", "#C44848");
  }
});
