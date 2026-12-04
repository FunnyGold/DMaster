// DMaster 浮动下载按钮
// 在网页里的「直链」视频/音频旁边浮一个「下载此视频」按钮，点了直接进 DMaster。
// 只在扩展的「嗅探网页音视频」开着时出现。
// MSE（blob:）视频不显示按钮 —— 那类站点的真实地址是 m3u8/mpd，
// 交给后台的 webRequest 嗅探去收集（用户可在「媒体嗅探」窗口里下载）。

(function () {
  if (window.__dmasterFloatLoaded) return;
  window.__dmasterFloatLoaded = true;

  const HOST_ID = "dmaster-float-host";
  const MIN_W = 240;
  const MIN_H = 135;
  const OFFSET = 10;

  let host = null;
  let shadow = null;
  let btn = null;
  let label = null;
  let curVideo = null;
  let enabled = true;
  let rafPending = false;

  // ---------------- 开关（跟扩展的 sniff 选项联动）----------------

  function refreshEnabled() {
    try {
      chrome.storage.local.get(["sniff"], (cfg) => {
        enabled = cfg.sniff !== false;
        if (!enabled) hide();
        else schedule();
      });
    } catch {
      // 扩展被重载/更新后，页面里的旧 content script 会失去上下文，忽略即可
    }
  }

  try {
    refreshEnabled();
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area === "local" && changes.sniff) refreshEnabled();
    });
  } catch { /* 忽略 */ }

  // ---------------- 工具 ----------------

  const isDirect = (u) => /^https?:/i.test(u || "");

  function pickSrc(video) {
    if (isDirect(video.currentSrc)) return video.currentSrc;
    if (isDirect(video.src)) return video.src;
    for (const s of video.querySelectorAll("source")) {
      if (isDirect(s.src)) return s.src;
    }
    return "";
  }

  function isAudioOnly(video) {
    if (!video) return false;
    if (video.videoWidth > 0) return false;
    return /audio\//i.test(video.currentSrc || "") || video.tagName === "AUDIO";
  }

  function eligible(video) {
    if (!video || video.tagName !== "VIDEO") return false;

    const r = video.getBoundingClientRect();
    if (r.width < MIN_W || r.height < MIN_H) return false;
    if (r.bottom <= 0 || r.top >= innerHeight) return false;
    if (r.right <= 0 || r.left >= innerWidth) return false;

    // readyState < 1 说明连元数据都没有，多半是还没开始加载的占位
    if (video.readyState < 1) return false;

    return !!pickSrc(video);
  }

  // ---------------- 按钮（shadow DOM，避免被页面样式干扰）----------------

  function ensureHost() {
    if (host && document.documentElement.contains(host)) return;

    host = document.createElement("div");
    host.id = HOST_ID;
    host.style.cssText = "all:initial;position:fixed;z-index:2147483647;display:none;";
    shadow = host.attachShadow({ mode: "closed" });

    const style = document.createElement("style");
    style.textContent = [
      ":host{all:initial}",
      "button{display:flex;align-items:center;gap:6px;",
      "font:500 13px/1 -apple-system,'Segoe UI','Microsoft YaHei',sans-serif;",
      "color:#fff;background:rgba(24,30,42,.82);",
      "border:1px solid rgba(255,255,255,.20);border-radius:8px;",
      "padding:8px 12px;cursor:pointer;white-space:nowrap;",
      "backdrop-filter:blur(6px);box-shadow:0 4px 14px rgba(0,0,0,.35);",
      "transition:background .14s,transform .14s}",
      "button:hover{background:#2D7FF9;border-color:#2D7FF9;transform:translateY(-1px)}",
      "button:active{transform:translateY(0)}",
      "button[data-state=busy]{background:rgba(24,30,42,.7);cursor:default}",
      "button[data-state=ok]{background:#1F9D6B;border-color:#1F9D6B;cursor:default}",
      "button[data-state=err]{background:#E04F4F;border-color:#E04F4F;cursor:default}",
      "svg{flex:none}"
    ].join("");

    btn = document.createElement("button");
    btn.type = "button";
    btn.dataset.state = "idle";
    btn.innerHTML =
      '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" ' +
      'stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round">' +
      '<path d="M12 3v12"/><path d="M7 11l5 5 5-5"/><path d="M4 21h16"/></svg><span></span>';
    label = btn.querySelector("span");
    btn.addEventListener("click", onClick, true);

    shadow.append(style, btn);
    document.documentElement.appendChild(host);
  }

  function labelText() {
    return isAudioOnly(curVideo) ? "下载此音频" : "下载此视频";
  }

  function show(video) {
    ensureHost();
    curVideo = video;
    label.textContent = labelText();
    btn.dataset.state = "idle";
    host.style.display = "block";
    place();
  }

  function hide() {
    if (host) host.style.display = "none";
    curVideo = null;
  }

  function place() {
    if (!curVideo || !host || host.style.display === "none") return;

    const r = curVideo.getBoundingClientRect();
    if (r.bottom <= 0 || r.top >= innerHeight || r.right <= 0 || r.left >= innerWidth) {
      host.style.display = "none";
      return;
    }

    host.style.display = "block";

    // 贴视频右上角内侧；按钮大致 130 宽，留一点余量防止越界
    const left = Math.min(innerWidth - 150, Math.max(0, r.right - 140));
    const top = Math.max(0, r.top + OFFSET);

    host.style.left = Math.round(left) + "px";
    host.style.top = Math.round(top) + "px";
  }

  // 扫描节流：MutationObserver 在聊天/直播这类页面上每帧都有回调，
  // 每帧都做一次 querySelectorAll + getBoundingClientRect（强制布局）代价太高。
  // 用"最多每 150ms 一次 + 首帧立即"的策略，按钮的跟随感够用，也不会拖慢页面。
  const SCAN_MIN_INTERVAL_MS = 150;
  let lastScanAt = 0;

  function schedule() {
    if (rafPending) return;
    rafPending = true;

    const wait = Math.max(0, SCAN_MIN_INTERVAL_MS - (Date.now() - lastScanAt));

    const run = () => {
      requestAnimationFrame(() => {
        rafPending = false;
        lastScanAt = Date.now();
        scan();
      });
    };

    if (wait === 0) run();
    else setTimeout(run, wait);
  }

  // ---------------- 找当前最该显示按钮的那个视频 ----------------

  function scan() {
    if (!enabled) { hide(); return; }

    const vids = document.querySelectorAll("video");
    let best = null;
    let bestScore = 0;

    for (const v of vids) {
      if (!eligible(v)) continue;

      const r = v.getBoundingClientRect();
      // 正在播放的优先，其次面积大的
      const score = r.width * r.height * (v.paused ? 1 : 1.6);
      if (score > bestScore) { bestScore = score; best = v; }
    }

    if (!best) { hide(); return; }

    if (best !== curVideo) show(best);
    else place();
  }

  // ---------------- 点击 ----------------

  function onClick(e) {
    e.preventDefault();
    e.stopPropagation();

    if (!curVideo || btn.dataset.state !== "idle") return;

    const url = pickSrc(curVideo);
    if (!url) return;

    btn.dataset.state = "busy";
    label.textContent = "提交中…";

    const title = (document.title || "").replace(/\s+/g, " ").trim().slice(0, 120);

    const payload = {
      url,
      referer: location.href,
      userAgent: navigator.userAgent,
      // 页面标题当「链接文字」用：浮动按钮贴在 <video> 上，没有 <a> 文字可取
      pageTitle: title || undefined,
      fileName: title || undefined
    };

    try {
      chrome.runtime.sendMessage({ type: "floatDownload", payload }, (res) => {
        const err = chrome.runtime.lastError;

        if (err || !res || !res.ok) {
          btn.dataset.state = "err";
          label.textContent = err ? "扩展未响应" : (res && res.error) || "提交失败";
        } else {
          btn.dataset.state = "ok";
          label.textContent = "已在 DMaster 中打开";
        }

        setTimeout(() => {
          if (btn.dataset.state !== "idle") {
            btn.dataset.state = "idle";
            label.textContent = labelText();
          }
        }, 2200);
      });
    } catch {
      btn.dataset.state = "err";
      label.textContent = "扩展未响应";
      setTimeout(() => {
        btn.dataset.state = "idle";
        label.textContent = labelText();
      }, 2200);
    }
  }

  // ---------------- 事件绑定 ----------------

  const opts = { passive: true };
  addEventListener("scroll", schedule, opts);
  addEventListener("resize", schedule, opts);

  // loadedmetadata / play / pause 不冒泡，要捕获
  addEventListener("loadedmetadata", schedule, true);
  addEventListener("play", schedule, true);
  addEventListener("pause", schedule, true);

  // SPA 经常动态插入播放器
  try {
    new MutationObserver(schedule).observe(document.documentElement, {
      childList: true,
      subtree: true
    });
  } catch { /* 忽略 */ }

  schedule();
})();
