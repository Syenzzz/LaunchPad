const BRIDGE_BASE = "http://127.0.0.1:47891";

const statusBadge = document.getElementById("statusBadge");
const tabCurrent = document.getElementById("tabCurrent");
const tabBookmarks = document.getElementById("tabBookmarks");
const currentPanel = document.getElementById("currentPanel");
const bookmarksPanel = document.getElementById("bookmarksPanel");

const siteFavicon = document.getElementById("siteFavicon");
const siteFallback = document.getElementById("siteFallback");
const siteUrlEl = document.getElementById("siteUrl");
const titleInput = document.getElementById("titleInput");
const importBtn = document.getElementById("importBtn");

const bookmarkSearch = document.getElementById("bookmarkSearch");
const bookmarkList = document.getElementById("bookmarkList");
const groupByFolderCheck = document.getElementById("groupByFolder");
const importBookmarksBtn = document.getElementById("importBookmarksBtn");
const feedbackEl = document.getElementById("feedback");

let currentTab = { url: "", title: "", favicon: "" };
let bridgeOnline = false;
let allBookmarks = [];
let existingUrls = new Set();
let selectedUrls = new Set();
let bookmarksLoaded = false;

function showFeedback(message, type = "") {
  if (!message) {
    feedbackEl.className = "feedback hidden";
    feedbackEl.textContent = "";
    return;
  }
  feedbackEl.textContent = message;
  feedbackEl.className = `feedback ${type}`.trim();
}

function isSupportedUrl(url) {
  return typeof url === "string" && (url.startsWith("http://") || url.startsWith("https://"));
}

function switchTab(mode) {
  const showBookmarks = mode === "bookmarks";
  tabCurrent.classList.toggle("active", !showBookmarks);
  tabBookmarks.classList.toggle("active", showBookmarks);
  currentPanel.classList.toggle("hidden", showBookmarks);
  bookmarksPanel.classList.toggle("hidden", !showBookmarks);
  showFeedback("");
  if (showBookmarks && !bookmarksLoaded) {
    loadBookmarks();
  }
}

async function init() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  const url = tab?.url || "";
  const title = (tab?.title || "").trim();
  const favicon = tab?.favIconUrl || "";
  currentTab = { url, title, favicon };

  siteUrlEl.textContent = url || "无可用网址";
  siteUrlEl.title = url;
  titleInput.value = title;

  if (favicon && isSupportedUrl(favicon)) {
    siteFavicon.src = favicon;
    siteFavicon.classList.remove("hidden");
    siteFallback.classList.add("hidden");
    siteFavicon.onerror = () => {
      siteFavicon.classList.add("hidden");
      siteFallback.classList.remove("hidden");
    };
  } else if (isSupportedUrl(url)) {
    try {
      const host = new URL(url).hostname.replace(/^www\./i, "");
      siteFallback.textContent = (host[0] || "W").toUpperCase();
    } catch {
      siteFallback.textContent = "W";
    }
  }

  try {
    const query = isSupportedUrl(url) ? `?url=${encodeURIComponent(url)}` : "";
    const res = await fetch(`${BRIDGE_BASE}/api/status${query}`);
    if (!res.ok) throw new Error("status failed");
    const data = await res.json();
    bridgeOnline = Boolean(data.ok);
    statusBadge.textContent = "已连接";
    statusBadge.className = "badge online";

    if (!isSupportedUrl(url)) {
      titleInput.disabled = true;
      importBtn.disabled = true;
      showFeedback("当前标签页不支持直接导入，可切换到「收藏夹」导入。", "");
    } else if (data.exists) {
      importBtn.textContent = "已在 LaunchPad 中";
      importBtn.disabled = true;
      showFeedback("当前网址已收录在启动台中。", "ok");
    } else {
      importBtn.disabled = false;
      titleInput.focus();
      titleInput.select();
    }
  } catch {
    bridgeOnline = false;
    statusBadge.textContent = "未连接";
    statusBadge.className = "badge offline";
    importBtn.disabled = true;
    showFeedback("请先运行本地 LaunchPad，再点击导入。", "err");
  }
}

async function importCurrent() {
  if (!bridgeOnline || !isSupportedUrl(currentTab.url)) return;
  importBtn.disabled = true;
  importBtn.textContent = "正在导入…";
  try {
    const res = await fetch(`${BRIDGE_BASE}/api/import-url`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        url: currentTab.url,
        title: titleInput.value.trim(),
        favicon: currentTab.favicon
      })
    });
    const data = await res.json();
    if (res.ok && data.ok) {
      importBtn.textContent = "已导入";
      existingUrls.add(currentTab.url);
      showFeedback(data.message || "已导入到 LaunchPad", "ok");
    } else {
      importBtn.disabled = false;
      importBtn.textContent = "导入到 LaunchPad";
      showFeedback(data.message || "导入失败", "err");
    }
  } catch {
    importBtn.disabled = false;
    importBtn.textContent = "导入到 LaunchPad";
    showFeedback("连接 LaunchPad 失败，请确认程序正在运行。", "err");
  }
}

function flattenBookmarks(nodes, currentFolder = "", depth = 0, out = []) {
  for (const node of nodes) {
    if (node.url) {
      if (isSupportedUrl(node.url)) {
        out.push({
          folder: currentFolder || "收藏夹栏",
          title: (node.title || node.url).trim(),
          url: node.url.trim()
        });
      }
      continue;
    }

    if (Array.isArray(node.children)) {
      const name = depth >= 1 ? node.title?.trim() : "";
      const nextFolder = name ? (currentFolder ? `${currentFolder} › ${name}` : name) : currentFolder;
      flattenBookmarks(node.children, nextFolder, depth + 1, out);
    }
  }
  return out;
}

async function loadBookmarks() {
  bookmarksLoaded = true;
  bookmarkList.innerHTML = '<div class="bm-empty">正在读取收藏夹…</div>';
  try {
    const tree = await chrome.bookmarks.getTree();
    allBookmarks = flattenBookmarks(tree);

    if (bridgeOnline && allBookmarks.length > 0) {
      const urls = [...new Set(allBookmarks.map(b => b.url))];
      const res = await fetch(`${BRIDGE_BASE}/api/check-urls`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ urls })
      });
      if (res.ok) {
        const data = await res.json();
        existingUrls = new Set(data.existing || []);
      }
    }
    renderBookmarks();
  } catch {
    bookmarkList.innerHTML = '<div class="bm-empty">无法读取浏览器收藏夹</div>';
  }
}

function updateBookmarkButton() {
  const count = selectedUrls.size;
  importBookmarksBtn.textContent = count > 0 ? `导入所选 (${count})` : "导入所选";
  importBookmarksBtn.disabled = !bridgeOnline || count === 0;
}

function renderBookmarks() {
  const query = bookmarkSearch.value.trim().toLowerCase();
  const filtered = allBookmarks.filter(b =>
    !query
    || b.title.toLowerCase().includes(query)
    || b.folder.toLowerCase().includes(query)
    || b.url.toLowerCase().includes(query)
  );

  bookmarkList.innerHTML = "";
  if (filtered.length === 0) {
    bookmarkList.innerHTML = '<div class="bm-empty">没有匹配的收藏夹项目</div>';
    updateBookmarkButton();
    return;
  }

  const groups = new Map();
  for (const item of filtered) {
    if (!groups.has(item.folder)) groups.set(item.folder, []);
    groups.get(item.folder).push(item);
  }

  for (const [folder, items] of groups) {
    const selectable = items.filter(i => !existingUrls.has(i.url));
    const allChecked = selectable.length > 0 && selectable.every(i => selectedUrls.has(i.url));

    const header = document.createElement("label");
    header.className = "folder-header";
    const folderCb = document.createElement("input");
    folderCb.type = "checkbox";
    folderCb.checked = allChecked;
    folderCb.disabled = selectable.length === 0;
    folderCb.addEventListener("change", () => {
      for (const item of selectable) {
        if (folderCb.checked) selectedUrls.add(item.url);
        else selectedUrls.delete(item.url);
      }
      renderBookmarks();
    });

    const folderName = document.createElement("span");
    folderName.textContent = folder;
    const folderCount = document.createElement("span");
    folderCount.className = "folder-count";
    folderCount.textContent = `${items.length} 项`;

    header.append(folderCb, folderName, folderCount);
    bookmarkList.appendChild(header);

    for (const item of items) {
      const exists = existingUrls.has(item.url);
      const row = document.createElement("label");
      row.className = `bm-row${exists ? " exists" : ""}`;

      const cb = document.createElement("input");
      cb.type = "checkbox";
      cb.checked = exists || selectedUrls.has(item.url);
      cb.disabled = exists;
      cb.addEventListener("change", () => {
        if (cb.checked) selectedUrls.add(item.url);
        else selectedUrls.delete(item.url);
        updateBookmarkButton();
      });

      const textWrap = document.createElement("div");
      textWrap.className = "bm-text";
      const titleEl = document.createElement("div");
      titleEl.className = "bm-title";
      titleEl.textContent = item.title;
      const urlEl = document.createElement("div");
      urlEl.className = "bm-url";
      urlEl.textContent = item.url;
      textWrap.append(titleEl, urlEl);

      row.append(cb, textWrap);
      if (exists) {
        const tag = document.createElement("span");
        tag.className = "bm-tag";
        tag.textContent = "已添加";
        row.appendChild(tag);
      }
      bookmarkList.appendChild(row);
    }
  }

  updateBookmarkButton();
}

async function importSelectedBookmarks() {
  if (!bridgeOnline || selectedUrls.size === 0) return;
  const pickedMap = new Map();
  for (const item of allBookmarks) {
    if (selectedUrls.has(item.url) && !pickedMap.has(item.url)) {
      pickedMap.set(item.url, { url: item.url, title: item.title, folder: item.folder });
    }
  }
  const items = [...pickedMap.values()];
  if (items.length === 0) return;

  importBookmarksBtn.disabled = true;
  importBookmarksBtn.textContent = "正在导入…";
  try {
    const res = await fetch(`${BRIDGE_BASE}/api/import-batch`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        items,
        groupByFolder: groupByFolderCheck.checked
      })
    });
    const data = await res.json();
    if (res.ok && data.ok) {
      for (const item of items) {
        existingUrls.add(item.url);
        selectedUrls.delete(item.url);
      }
      renderBookmarks();
      showFeedback(data.message || "导入完成", "ok");
    } else {
      updateBookmarkButton();
      showFeedback(data.message || "导入失败", "err");
    }
  } catch {
    updateBookmarkButton();
    showFeedback("连接 LaunchPad 失败，请确认程序正在运行。", "err");
  }
}

tabCurrent.addEventListener("click", () => switchTab("current"));
tabBookmarks.addEventListener("click", () => switchTab("bookmarks"));
importBtn.addEventListener("click", importCurrent);
titleInput.addEventListener("keydown", (event) => {
  if (event.key === "Enter" && !importBtn.disabled) importCurrent();
});
bookmarkSearch.addEventListener("input", renderBookmarks);
importBookmarksBtn.addEventListener("click", importSelectedBookmarks);

init();
