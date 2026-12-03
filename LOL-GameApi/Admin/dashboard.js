"use strict";

const $ = id => document.getElementById(id);
const time = new Intl.DateTimeFormat("zh-CN", { timeZone: "Asia/Shanghai", hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" });
const date = new Intl.DateTimeFormat("zh-CN", { timeZone: "Asia/Shanghai", month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" });
const fmt = (value, full = false) => value ? (full ? date : time).format(new Date(value)) : "—";
const number = new Intl.NumberFormat("zh-CN");
const put = (id, text) => { $(id).textContent = text; };
const el = (tag, text) => {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  return node;
};

let active = "live", page = 0, members = [], timer, running = false, queued = false, engagementAt = 0;
const pageSize = 30;

function renderBreakdown(id, items) {
  $(id).replaceChildren(...(items.length ? items.map(item => {
    const row = el("li");
    row.append(el("span", item.label), el("strong", number.format(item.count)));
    return row;
  }) : [el("li", "暂无数据")]));
}

function filterOptions(id, key) {
  const select = $(id), previous = select.value;
  const values = [...new Set(members.map(row => row[key]))].sort((a, b) => a.localeCompare(b, "zh-CN", { numeric: true }));
  const options = values.map(value => {
    const option = el("option", value);
    option.value = value;
    return option;
  });
  if (options.map(option => option.value).join("\u0000") !== [...select.options].slice(1).map(option => option.value).join("\u0000")) {
    select.replaceChildren(el("option", "全部"), ...options);
    select.options[0].value = "";
    select.value = values.includes(previous) ? previous : "";
  }
}

function renderMembers() {
  const region = $("region-filter").value, version = $("version-filter").value;
  const rows = members.filter(row => (!region || region === row.region) && (!version || version === row.version));
  const pages = Math.max(1, Math.ceil(rows.length / pageSize));
  page = Math.min(page, pages - 1);
  $("prev").disabled = page === 0;
  $("next").disabled = page + 1 >= pages;
  put("page-count", `第 ${page + 1}/${pages} 页 · ${number.format(rows.length)} 条`);
  const content = rows.slice(page * pageSize, (page + 1) * pageSize).map(row =>
    tableRow([row.identified ? "账号" : "安装会话", row.region, row.version, row.status, fmt(row.lastSeen)]));
  if (!content.length) {
    const row = tableRow(["没有符合条件的在线记录"]);
    row.firstChild.colSpan = 5;
    content.push(row);
  }
  $("members").replaceChildren(...content);
}

function tableRow(values) {
  const row = el("tr");
  row.append(...values.map(value => el("td", value)));
  return row;
}

function chartNode(tag, attributes, label) {
  const node = document.createElementNS("http://www.w3.org/2000/svg", tag);
  for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
  if (label !== undefined) node.textContent = label;
  return node;
}

function renderTrend(data) {
  const points = data.trend, chart = $("trend-chart");
  if (!points.length) {
    chart.replaceChildren();
    put("trend-note", "尚无分钟采样。趋势在本次服务启动后重新统计。");
    return;
  }
  const peak = Math.max(...points.map(point => point.installs));
  const playerPeak = Math.max(...points.map(point => point.players));
  const upper = Math.max(1, peak, playerPeak);
  const end = Date.parse(data.at), start = end - 3600000;
  const x = at => 50 + (Date.parse(at) - start) * 630 / 3600000;
  const y = count => 146 - count * 116 / upper;
  const nodes = [];
  for (const label of [0, upper]) {
    nodes.push(chartNode("line", { x1: 50, x2: 680, y1: y(label), y2: y(label), class: "axis" }));
    nodes.push(chartNode("text", { x: 44, y: y(label) + 4, "text-anchor": "end", class: "tick" }, label));
  }
  for (const offset of [0, 1800000, 3600000]) {
    nodes.push(chartNode("text", { x: 50 + offset * 630 / 3600000, y: 170, "text-anchor": "middle", class: "tick" }, fmt(start + offset).slice(0, 5)));
  }
  for (const key of ["installs", "players"]) {
    if (points.length > 1) nodes.push(chartNode("polyline", { points: points.map(p => `${x(p.at)},${y(p[key])}`).join(" "), class: key }));
    for (const p of points) {
      const dot = chartNode("circle", { cx: x(p.at), cy: y(p[key]), r: 3, class: key + "-dot" });
      dot.append(chartNode("title", {}, `${fmt(p.at)} · ${key === "installs" ? "助手" : "玩家"} ${p[key]}`));
      nodes.push(dot);
    }
  }
  chart.replaceChildren(...nodes);
  put("trend-note", `分钟采样峰值：助手 ${peak} · 玩家 ${playerPeak} · ${points.length} 个采样点；仅覆盖本次启动后的数据。`);
  chart.setAttribute("aria-label", $("trend-note").textContent);
}

function details(id, entries) {
  $(id).replaceChildren(...entries.map(([label, value]) => {
    const row = el("div");
    row.append(el("dt", label), el("dd", value));
    return row;
  }));
}

function renderLive(data) {
  for (const [id, value] of Object.entries({
    "online-installs": data.onlineInstalls, "online-players": data.identifiedPlayers,
    "online-anonymous": data.anonymousInstalls, "online-connections": data.connections
  })) put(id, number.format(value));
  members = data.members;
  filterOptions("region-filter", "region");
  filterOptions("version-filter", "version");
  renderMembers();
  renderTrend(data);
  renderBreakdown("versions", data.versions);
  renderBreakdown("regions", data.regions);
  const unknown = data.versions.find(row => row.label === "未知")?.count ?? 0;
  if (data.targetVersion) {
    // Exact target matches; do not label other versions as old without comparing their numeric components.
    const target = data.versions.find(row => row.label === data.targetVersion)?.count ?? 0;
    const parts = version => /^\d{1,10}(\.\d{1,10}){1,3}$/.test(version) ? version.split(".").map(Number) : null;
    const expected = parts(data.targetVersion);
    let older = 0;
    for (const row of data.versions) {
      const actual = parts(row.label);
      if (!actual || !expected) continue;
      const index = [0, 1, 2, 3].find(i => (actual[i] ?? -1) !== (expected[i] ?? -1));
      if (index !== undefined && (actual[index] ?? -1) < (expected[index] ?? -1)) older += row.count;
    }
    const percentage = data.onlineInstalls ? `${(100 * target / data.onlineInstalls).toFixed(1)}%` : "—";
    put("rollout", `目标 ${data.targetVersion}：在线 ${target}（${percentage}） · 更旧 ${older} · 未知 ${unknown}。这是在线占比，不是升级率。`);
  } else {
    put("rollout", `按当前在线安装统计 · 未知 ${unknown}。配置目标客户端版本后可查看发版占比。`);
  }
  const upstream = data.dataDragon;
  details("connections", [
    ["API 版本", data.serverVersion ?? "未知"], ["本次统计起点", fmt(data.startedAt, true)],
    ["连接容量", `${data.connections} / ${data.capacity}`], ["事件起算", fmt(data.events.since, true)],
    ["未过期连接断开", data.events.disconnects], ["心跳超时", data.events.presenceTimeouts]
  ]);
  details("dragon", [
    ["缓存状态", !upstream.hasCache ? "尚无缓存" : upstream.isStale ? "缓存过期" : "缓存可用"],
    ["最近成功刷新", fmt(upstream.lastSuccess, true)], ["最近刷新失败", fmt(upstream.lastFailure, true)],
    ["连续失败次数", upstream.consecutiveFailures], ["下次允许重试", fmt(upstream.nextRetry, true)]
  ]);
  put("live-state", `已更新 · ${fmt(data.at)}`);
  $("live-state").classList.remove("warning");
}

function renderEngagement(data) {
  $("engagement-rows").replaceChildren(...[["今日", data.today], ["近 7 个自然日（含今天）", data.sevenDays]].map(([label, x]) =>
    tableRow([label, number.format(x.messages), number.format(x.senderInstalls), number.format(x.recruitments)])));
  put("engagement-state", `统计更新于 ${fmt(data.at, true)} · 保留 ${data.retentionDays} 天${data.partialSevenDays ? " · 当前保留策略未覆盖完整统计区间" : ""}`);
}

async function read(path) {
  const response = await fetch(path, { cache: "no-store", credentials: "same-origin", signal: AbortSignal.timeout(6500) });
  if (!response.ok) throw new Error(`HTTP ${response.status}`);
  return response.json();
}

async function refresh() {
  clearTimeout(timer);
  if (document.hidden) return;
  if (running) { queued = true; return; }
  running = true;
  const load = async (path, render, onError) => {
    try { render(await read(path)); } catch (error) { onError(error); }
  };
  const requests = [load("/admin/api/live", renderLive, error => {
    put("live-state", `刷新失败 · ${error.message}`);
    $("live-state").classList.add("warning");
  })];
  if (active === "engagement" && Date.now() - engagementAt > 55000) {
    requests.push(load("/admin/api/engagement", data => { renderEngagement(data); engagementAt = Date.now(); },
      error => put("engagement-state", `互动统计刷新失败：${error.message}。若有旧数据则继续显示。`)));
  }
  await Promise.all(requests);
  running = false;
  const delay = queued ? 0 : 8000;
  queued = false;
  if (!document.hidden) timer = setTimeout(refresh, delay);
}

document.querySelectorAll("[data-view]").forEach(button => button.addEventListener("click", () => {
  active = button.dataset.view;
  document.querySelectorAll("[data-view]").forEach(other => {
    const selected = other === button;
    other.setAttribute("aria-pressed", String(selected));
    $(other.dataset.view).hidden = !selected;
  });
  if (active === "engagement") refresh();
}));
for (const id of ["region-filter", "version-filter"]) $(id).addEventListener("change", () => { page = 0; renderMembers(); });
$("prev").addEventListener("click", () => { page--; renderMembers(); });
$("next").addEventListener("click", () => { page++; renderMembers(); });
document.addEventListener("visibilitychange", refresh);
refresh();
