const $ = (id) => document.getElementById(id);

async function render() {
  let info;
  try {
    info = await chrome.runtime.sendMessage({ type: "status" });
  } catch {
    // 后台被浏览器回收/扩展刚更新时 sendMessage 会直接抛，别让弹窗整页空白
    info = undefined;
  }

  if (!info) {
    $("dot").classList.remove("on");
    $("status").textContent = "后台没响应，重新打开一次弹窗试试";
    return;
  }

  $("dot").classList.toggle("on", !!info.connected);
  $("status").textContent = info.connected
    ? `已连接 DMaster · 端口 ${info.port}`
    : `未连接（DMaster 没开？）· 端口 ${info.port}`;

  $("takeover").checked = !!info.takeover;
  $("confirm").checked = info.confirm !== false;
  $("sniff").checked = !!info.sniff;
  $("port").value = info.port;
}

async function save(partial) {
  const port = Number($("port").value) || 51800;

  await chrome.storage.local.set({
    takeover: $("takeover").checked,
    confirm: $("confirm").checked,
    sniff: $("sniff").checked,
    port: Math.min(65535, Math.max(1024, port)),
    ...partial
  });

  await render();
}

$("takeover").addEventListener("change", () => void save());
$("confirm").addEventListener("change", () => void save());
$("sniff").addEventListener("change", () => void save());
$("save").addEventListener("click", () => void save());

$("reset").addEventListener("click", async () => {
  await chrome.runtime.sendMessage({ type: "resetBadge" });
  await render();
});

void render();
