// DMaster 接管扩展：下载转交 + 音视频嗅探
// 与本机 DMaster（默认 http://127.0.0.1:51800）通信，DMaster 不在时自动放行浏览器下载。

const DEFAULT_PORT = 51800;
const SEEN_TTL_MS = 10 * 60 * 1000;

const MEDIA_EXT = /\.(m3u8|mpd|mp4|flv|webm|mov|mkv|mp3|m4a|aac|ogg|opus)(\?|#|$)/i;
const SEGMENT_EXT = /\.(ts|m4s|m4f|aac)(\?|#|$)/i;

const seen = new Map();      // url -> 时间戳
let buffer = [];             // 待上报的嗅探结果
let flushTimer = null;
let badgeCount = 0;

// ---------------- 配置 ----------------

async function getConfig() {
  const cfg = await chrome.storage.local.get(["port", "takeover", "sniff", "confirm"]);
  return {
    port: Number(cfg.port) || DEFAULT_PORT,
    takeover: cfg.takeover !== false,
    sniff: cfg.sniff !== false,
    // 默认开启：像 IDM 那样，点下载先弹确认窗
    confirm: cfg.confirm !== false
  };
}

async function post(port, path, body) {
  const res = await fetch(`http://127.0.0.1:${port}${path}`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body)
  });
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  return res.json();
}

async function cookieHeader(url) {
  try {
    const list = await chrome.cookies.getAll({ url });
    return list.map((c) => `${c.name}=${c.value}`).join("; ");
  } catch {
    return "";
  }
}

function setBadge() {
  const text = badgeCount > 0 ? String(badgeCount) : "";
  chrome.action.setBadgeText({ text });
  chrome.action.setBadgeBackgroundColor({ color: "#2D7FF9" });
}

// ---------------- 下载接管 ----------------

chrome.downloads.onCreated.addListener((item) => {
  void handleDownload(item);
});

// GitHub Release 会 302 到 release-assets…/{GUID}，浏览器给的 suggested filename 可能只有 GUID。
// 优先用带扩展名的 suggested filename，其次用原始 URL（item.url）的最后一段。
function pickFileName(item) {
  const fromPath = (p) => {
    if (!p) return "";
    try {
      const u = new URL(p, "https://placeholder.invalid");
      return decodeURIComponent(u.pathname.split("/").pop() || "");
    } catch {
      return "";
    }
  };

  const usable = (n) => {
    if (!n || !/\.[a-z0-9]{1,8}$/i.test(n)) return false;
    const stem = n.replace(/\.[^.]+$/, "");
    return !/^[0-9a-f]{32,}$/i.test(stem)
        && !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(stem)
        && !/^\d{10,}$/.test(stem);
  };

  const chromeName = item.filename ? String(item.filename).split(/[\\/]/).pop() : "";
  if (usable(chromeName)) return chromeName;

  const original = fromPath(item.url);
  if (usable(original)) return original;

  const finalName = fromPath(item.finalUrl);
  if (usable(finalName)) return finalName;

  return undefined;
}

async function handleDownload(item) {
  const cfg = await getConfig();
  if (!cfg.takeover) return;

  const url = item.finalUrl || item.url || "";
  if (!/^https?:/i.test(url)) return;
  if (item.byExtensionId) return;   // 扩展自己触发的下载不接管

  let tabInfo = null;
  try {
    const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
    tabInfo = tab || null;
  } catch { /* 忽略 */ }

  const pageUrl = item.referrer || tabInfo?.url || "";

  const fileName = pickFileName(item);
  const cookie = await cookieHeader(url);

  try {
    // 勾了「下载前弹出确认窗」就走 /prompt：DMaster 弹窗让用户确认文件名和目录（IDM 那种）。
    // 顺序很重要——先把窗口调出来，成功了再取消浏览器自己的下载；
    // 反过来的话，DMaster 没运行就把这次下载弄丢了。
    const result = cfg.confirm
      ? await post(cfg.port, "/prompt", {
          url,
          referer: /^https?:/i.test(pageUrl) ? pageUrl : undefined,
          cookie: cookie || undefined,
          userAgent: navigator.userAgent,
          fileName,
          pageTitle: (tabInfo?.title || "").slice(0, 300) || undefined
        })
      : await post(cfg.port, "/add", {
          url,
          referer: /^https?:/i.test(pageUrl) ? pageUrl : undefined,
          cookie: cookie || undefined,
          userAgent: navigator.userAgent,
          fileName
        });

    if (result && result.ok) {
      try { await chrome.downloads.cancel(item.id); } catch { /* 可能已经完成 */ }
      try { await chrome.downloads.erase({ id: item.id }); } catch { /* 忽略 */ }
    }
  } catch {
    // DMaster 没启动：保持浏览器自己的下载，不打扰用户
  }
}

// ---------------- 右键菜单 ----------------

const MENU_DOWNLOAD = "dm-download";
const MENU_SELECTION = "dm-download-selection";
const MENU_SCAN = "dm-scan";

function setupMenus() {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: MENU_DOWNLOAD,
      title: "使用 DMaster 下载",
      contexts: ["link", "image", "video", "audio", "page", "frame"]
    }, () => {
      const first = chrome.runtime.lastError?.message;

      chrome.contextMenus.create({
        id: MENU_SELECTION,
        title: "使用 DMaster 下载选定链接",
        contexts: ["selection"]
      }, () => {
        const second = chrome.runtime.lastError?.message;

        chrome.contextMenus.create({
          id: MENU_SCAN,
          title: "深度扫描此页的资源",
          contexts: ["page"]
        }, () => {
          const third = chrome.runtime.lastError?.message;

          // 记录下来，排查“菜单没出现”时能一眼看出是没建成还是没触发
          chrome.storage.local.set({
            menus: { at: Date.now(), errors: [first, second, third].filter(Boolean) }
          });
        });
      });
    });
  });
}

chrome.runtime.onInstalled.addListener(setupMenus);
chrome.runtime.onStartup.addListener(setupMenus);

chrome.contextMenus.onClicked.addListener((info, tab) => {
  void handleMenuClick(info, tab);
});

async function handleMenuClick(info, tab) {
  const cfg = await getConfig();
  if (!cfg.takeover) return;

  const pageUrl = /^https?:/i.test(tab?.url || "") ? tab.url : undefined;

  if (info.menuItemId === MENU_SCAN) {
    if (!pageUrl) return;

    try {
      await post(cfg.port, "/scan", {
        url: pageUrl,
        referer: pageUrl,
        cookie: (await cookieHeader(pageUrl)) || undefined,
        userAgent: navigator.userAgent
      });
    } catch {
      flashBadge();
    }
    return;
  }

  if (info.menuItemId === MENU_SELECTION) {
    const items = await selectionLinks(tab);
    if (items.length === 0) { flashBadge(); return; }

    try {
      await post(cfg.port, "/prompt-links", {
        pageUrl,
        referer: pageUrl,
        cookie: (await cookieHeader(items[0].url)) || undefined,
        userAgent: navigator.userAgent,
        items
      });
    } catch {
      flashBadge();
    }
    return;
  }

  const url = info.linkUrl || info.srcUrl || info.frameUrl || info.pageUrl;
  if (!url) return;

  const linkText = (info.linkText || "").replace(/\s+/g, " ").trim();
  const pageTitle = (tab?.title || "").replace(/\s+/g, " ").trim();
  const pageDate = await pageDateOf(tab?.id);

  try {
    await post(cfg.port, "/prompt", {
      url,
      referer: pageUrl,
      cookie: (await cookieHeader(url)) || undefined,
      userAgent: navigator.userAgent,
      fileName: linkText || undefined,
      // 分开放：窗口里要单独显示「链接文字」，还要能选它当下载描述
      linkText: linkText || undefined,
      pageTitle: pageTitle || undefined,
      // 页面上的发布/更新日期，用户可以拿它当前缀
      pageDate: pageDate || undefined,
      source: linkText || pageTitle || ""
    });
  } catch {
    flashBadge();
  }
}

/**
 * 抓当前页面的发布日期，优先 JSON-LD，其次 OG/meta，最后 <time datetime>。
 * 返回 "YYYY-MM-DD" 或空串；注入失败也不影响下载。
 */
async function pageDateOf(tabId) {
  if (tabId == null) return "";

  try {
    const [res] = await chrome.scripting.executeScript({
      target: { tabId },
      func: () => {
        const clean = (v) => String(v || "").trim().replace(/\s+/g, " ");

        for (const el of document.querySelectorAll('script[type="application/ld+json"]')) {
          try {
            const j = JSON.parse(el.textContent || "");
            const list = Array.isArray(j) ? j : [j];
            for (const o of list) {
              const d = clean(o && (o.datePublished || o.uploadDate || o.dateCreated));
              if (d) return d.slice(0, 10);
            }
          } catch { }
        }

        const metaOf = (n) => clean(
          document.querySelector('meta[property="' + n + '"],meta[name="' + n + '"]')?.content
        );

        const fromMeta = metaOf("article:published_time") || metaOf("og:published_time") ||
                         metaOf("datePublished") || metaOf("date") || metaOf("pubdate");
        if (fromMeta) return fromMeta.slice(0, 10);

        const t = document.querySelector("time[datetime]");
        const dt = clean(t && t.getAttribute("datetime"));
        if (dt) return dt.slice(0, 10);

        return "";
      }
    });

    const d = (res && res.result) || "";
    return /^\d{4}-\d{2}-\d{2}$/.test(d) ? d : "";
  } catch {
    return "";
  }
}

/** DMaster 没开或接口报错时，在扩展图标上亮个红叹号。 */
function flashBadge() {
  chrome.action.setBadgeText({ text: "!" });
  chrome.action.setBadgeBackgroundColor({ color: "#E04F4F" });
}

/** 取选区里所有 <a href>（连链接文字一起），再补上选中文本里裸写的网址。 */
async function selectionLinks(tab) {
  if (!tab?.id) return [];

  try {
    const [result] = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: () => {
        const found = [];
        const seen = new Set();

        const push = (url, text) => {
          if (!url || seen.has(url)) return;
          if (!/^https?:/i.test(url)) return;
          seen.add(url);
          found.push({
            url,
            text: (text || "").replace(/\s+/g, " ").trim().slice(0, 200)
          });
        };

        const selection = window.getSelection();

        if (selection && selection.rangeCount > 0) {
          for (let i = 0; i < selection.rangeCount; i++) {
            const range = selection.getRangeAt(i);
            const node = range.commonAncestorContainer;
            const root = node.nodeType === 1 ? node : node.parentElement;

            if (root) {
              for (const anchor of root.querySelectorAll("a[href]")) {
                if (range.intersectsNode(anchor)) push(anchor.href, anchor.textContent);
              }
            }

            const start = range.startContainer;
            const element = start.nodeType === 1 ? start : start.parentElement;
            const enclosing = element ? element.closest("a[href]") : null;
            if (enclosing) push(enclosing.href, enclosing.textContent);
          }
        }

        const text = selection ? selection.toString() : "";
        for (const match of text.matchAll(/https?:\/\/[^\s<>"'）)】\]，。；、]+/gi)) {
          push(match[0], "");
        }

        return found;
      }
    });

    return result?.result || [];
  } catch {
    return [];
  }
}

// ---------------- 音视频嗅探 ----------------

chrome.webRequest.onHeadersReceived.addListener(
  (details) => {
    void sniff(details);
  },
  {
    urls: ["<all_urls>"],
    types: ["media", "xmlhttprequest", "object", "other", "main_frame", "sub_frame"]
  },
  ["responseHeaders"]
);

async function sniff(details) {
  if (details.tabId < 0) return;

  // 404/403 的响应也可能带着 video/mp4 的头，别把错误页当资源报上去
  if (typeof details.statusCode === "number" && details.statusCode >= 400) return;

  const contentType = header(details.responseHeaders, "content-type") || "";
  const length = parseInt(header(details.responseHeaders, "content-length") || "0", 10);

  const isPlaylist = /mpegurl|dash\+xml/i.test(contentType);
  const isMediaType = /^(video|audio)\//i.test(contentType);
  const isMediaUrl = MEDIA_EXT.test(details.url);

  if (!isPlaylist && !isMediaType && !isMediaUrl) return;

  // HLS 分片数量太多，跳过小分片噪音
  if (SEGMENT_EXT.test(details.url) && length > 0 && length < 1_000_000) return;

  // 小文件多半是广告/预览图
  if (!isPlaylist && length > 0 && length < 200_000) return;

  const kind = /mpegurl|\.m3u8/i.test(contentType) || /\.m3u8(\?|#|$)/i.test(details.url)
    ? "hls"
    : /dash|\.mpd/i.test(contentType) || /\.mpd(\?|#|$)/i.test(details.url)
      ? "dash"
      : /^audio\//i.test(contentType)
        ? "audio"
        : "video";

  if (seen.has(details.url)) return;
  seen.set(details.url, Date.now());
  if (seen.size > 800) pruneSeen();

  buffer.push({
    url: details.url,
    contentType: contentType || undefined,
    size: length > 0 ? length : undefined,
    kind,
    tabId: details.tabId
  });

  if (!flushTimer) flushTimer = setTimeout(() => { void flush(); }, 800);
}

function header(headers, name) {
  if (!headers) return null;
  const hit = headers.find((h) => h.name.toLowerCase() === name);
  return hit ? hit.value : null;
}

function pruneSeen() {
  const now = Date.now();
  for (const [url, time] of seen) {
    if (now - time > SEEN_TTL_MS) seen.delete(url);
  }
}

async function flush() {
  flushTimer = null;

  const items = buffer;
  buffer = [];
  if (items.length === 0) return;

  const cfg = await getConfig();
  if (!cfg.sniff) return;

  const pageCache = new Map();
  const groups = new Map();

  for (const item of items) {
    let pageUrl = pageCache.get(item.tabId);

    if (pageUrl === undefined) {
      pageUrl = "";
      try {
        const tab = await chrome.tabs.get(item.tabId);
        pageUrl = tab?.url || "";
      } catch { /* tab 可能已关闭 */ }
      pageCache.set(item.tabId, pageUrl);
    }

    const key = pageUrl || item.url;
    if (!groups.has(key)) groups.set(key, { pageUrl, items: [] });
    groups.get(key).items.push(item);
  }

  for (const [, group] of groups) {
    const cookie = await cookieHeader(group.items[0].url);

    try {
      const result = await post(cfg.port, "/media", {
        pageUrl: group.pageUrl || undefined,
        referer: group.pageUrl || undefined,
        cookie: cookie || undefined,
        items: group.items.map((i) => ({
          url: i.url,
          contentType: i.contentType,
          size: i.size,
          kind: i.kind,
          pageUrl: group.pageUrl || undefined
        }))
      });

      const count = Number(result?.count) || 0;
      if (count > 0) {
        badgeCount += count;
        setBadge();
      }
    } catch {
      // DMaster 未运行，丢弃这批结果
    }
  }
}

// ---------------- 与弹窗交互 ----------------

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg?.type === "status") {
    void (async () => {
      const cfg = await getConfig();
      let connected = false;
      try {
        const res = await fetch(`http://127.0.0.1:${cfg.port}/ping`);
        const data = await res.json();
        connected = !!data?.ok;
      } catch { connected = false; }

      sendResponse({ ...cfg, connected, badge: badgeCount });
    })();
    return true;
  }

  // 网页里浮动按钮点下来的下载：不再直接提交，交给 DMaster 弹「新建任务」确认窗
  if (msg?.type === "floatDownload") {
    void (async () => {
      const cfg = await getConfig();
      const p = msg.payload || {};

      if (!cfg.takeover) {
        sendResponse({ ok: false, error: "接管已关闭" });
        return;
      }
      if (!/^https?:/i.test(p.url || "")) {
        sendResponse({ ok: false, error: "地址无效" });
        return;
      }

      try {
        const cookie = await cookieHeader(p.url);
        const pageDate = await pageDateOf(sender?.tab?.id);
        const title = (p.pageTitle || "").replace(/\s+/g, " ").trim();

        // 走 /prompt 而不是 /add：DMaster 那边会弹确认窗，让用户挑文件名和目录
        await post(cfg.port, "/prompt", {
          url: p.url,
          referer: p.referer,
          cookie: cookie || undefined,
          userAgent: p.userAgent || navigator.userAgent,
          fileName: p.fileName,
          linkText: title || undefined,
          pageTitle: title || undefined,
          pageDate: pageDate || undefined,
          source: title || ""
        });

        sendResponse({ ok: true });
      } catch {
        sendResponse({ ok: false, error: "DMaster 没在运行" });
      }
    })();
    return true;
  }

  if (msg?.type === "resetBadge") {
    badgeCount = 0;
    setBadge();
    sendResponse({ ok: true });
    return false;
  }

  return false;
});
