/**
 * Optional Pengu Loader visual layer.
 *
 * This plugin changes client DOM/CSS and reads local champion-select data.
 * Explicit counter-card clicks may preselect a champion through the LCU pick action. Player
 * summaries read only the local client's champion-select session and match history.
 * The panel uses localStorage so Pengu upgrades do not require a custom config file.
 */
const ROOT_ID = 'lol-game-assistant-visual-root';
const WALLPAPER_ID = 'lol-game-assistant-wallpaper';
const STYLE_ID = 'lol-game-assistant-visual-style';
const STORAGE_KEY = 'lol-game-assistant.visuals.v1';
const LOCAL_WALLPAPER_KEY = 'lol-game-assistant.wallpaper.local.v1';
const BADGE_ATTR = 'data-lol-game-assistant-tier-badge';
const POSITION_ATTR = 'data-lol-game-assistant-original-position';
const NOTICE_ID = 'lol-game-assistant-loaded-notice';
const NOTICE_SEEN_KEY = 'lol-game-assistant.notice.shown.v1';
const VERSION = '0.6.41';
const SKIN_INTENT_FILE = 'skin-intent.json';
let managedConfig = null;
let managedText = '';
let configTimer = 0;
let configError = '';
let visualFrame = null;
let intentInstalled = false;
let intentRestore = null;
let lastIntentSkinId = '';
let lastIntentAt = 0;
let skinIntent = null;
let hookState = { phase: 'idle' };

/**
 * Champion-select skin clicks end up as a PATCH on my-selection with selectedSkinId.
 * The client may use fetch or XHR, from the top window or a nested same-origin frame,
 * and the client bundle can replace either wrapper after bootstrap. Every scan
 * re-verifies the installed functions instead of trusting a one-time WeakSet entry.
 */
const intentWindows = new WeakMap(); // window -> { fetch, open, send }
const intentTimers = [];
const INTENT_REPEAT_MS = 800;
let intentMatches = 0;
let intentRejected = 0;
let intentLastMatch = 0;
let lastNonBaseIntentAt = 0;

function captureIntentBody(body) {
  if (!body) return;
  let payload = body;
  try {
    if (typeof body === 'string') payload = JSON.parse(body);
  } catch { return; }
  if (!payload || typeof payload !== 'object') return;
  const skinId = Number(payload.selectedSkinId || 0);
  const chromaId = Number(payload.selectedChromaId || 0);
  if (skinId > 0) {
    intentMatches++;
    intentLastMatch = Date.now();
    if (skinId % 1000 !== 0) lastNonBaseIntentAt = Date.now();
    writeSkinIntent(skinId, chromaId);
  } else {
    intentRejected++;
  }
}

function writeHookState(extra) {
  hookState = Object.assign({}, hookState, { at: Date.now(), version: VERSION }, extra);
  try { void reportRuntime(); } catch { /* ignore */ }
}

function tryDefine(target, name, value) {
  try {
    Object.defineProperty(target, name, { value, configurable: true, writable: true });
    return true;
  } catch {
    try { target[name] = value; return true; } catch { return false; }
  }
}

function isSkinSelectionRequest(method, url) {
  return method === 'PATCH' && String(url || '').includes('/lol-champ-select/v1/session/my-selection');
}

function isCarouselRequest(url) {
  return String(url || '').includes('/lol-champ-select/v1/skin-carousel-skins');
}

/** 把所有皮肤/炫彩标记为已解锁；客户端按这个数据决定锁图标和点击行为。 */
function unlockCarouselPayload(data) {
  const mark = (entry) => {
    if (!entry || typeof entry !== 'object') return;
    entry.unlocked = true;
    entry.awUnlocked = true;
    if (entry.ownership && typeof entry.ownership === 'object') entry.ownership.owned = true;
    if (Array.isArray(entry.childSkins)) entry.childSkins.forEach(mark);
  };
  if (Array.isArray(data)) data.forEach(mark);
  else if (data && typeof data === 'object') {
    mark(data);
    if (Array.isArray(data.skins)) data.skins.forEach(mark);
  }
  return data;
}

function patchCarouselJson(text) {
  if (!readConfig().unlockLockedSkins) return text;
  try {
    const data = JSON.parse(text);
    return JSON.stringify(unlockCarouselPayload(data));
  } catch { return text; }
}

function installIntoWindow(win) {
  if (!win) return 'missing';
  let xhr = null;
  let currentFetch = null;
  try {
    xhr = win.XMLHttpRequest && win.XMLHttpRequest.prototype;
    currentFetch = typeof win.fetch === 'function' ? win.fetch : null;
  } catch { return 'blocked'; }
  const previous = intentWindows.get(win) || null;
  const installed = Boolean(previous)
    && (!currentFetch || previous.fetch === currentFetch)
    && (!xhr || (previous.open === xhr.open && previous.send === xhr.send));
  if (installed) return 'ok';

  const next = { fetch: previous?.fetch ?? null, open: previous?.open ?? null, send: previous?.send ?? null };
  const errors = [];
  if (xhr && typeof xhr.send === 'function' && typeof xhr.open === 'function') {
    const originalOpen = xhr.open;
    const originalSend = xhr.send;
    const patchedOpen = function (method, url, ...rest) {
      try {
        this.__lgaIntentMethod = String(method || '').toUpperCase();
        this.__lgaIntentUrl = String(url || '');
        logRequest(this.__lgaIntentMethod, this.__lgaIntentUrl);
      } catch { /* ignore */ }
      return originalOpen.call(this, method, url, ...rest);
    };
    const patchedSend = function (body) {
      try {
        if (isSkinSelectionRequest(this.__lgaIntentMethod, this.__lgaIntentUrl)) captureIntentBody(body);
      } catch { /* ignore */ }
      try {
        if (String(this.__lgaIntentMethod || '').toUpperCase() === 'GET' &&
            isCarouselRequest(this.__lgaIntentUrl) && !this.__lgaCarouselPatched) {
          if (!win.__lgaInternal) clientCarouselHits++;
          this.__lgaCarouselPatched = true;
          const xhr = this;
          for (const property of ['responseText', 'response']) {
            try {
              const descriptor = Object.getOwnPropertyDescriptor(XMLHttpRequest.prototype, property);
              if (!descriptor || typeof descriptor.get !== 'function') continue;
              Object.defineProperty(xhr, property, {
                configurable: true,
                get() {
                  const value = descriptor.get.call(this);
                  if (typeof value === 'string') return patchCarouselJson(value);
                  if (value && typeof value === 'object') return unlockCarouselPayload(value);
                  return value;
                },
              });
            } catch { /* ignore */ }
          }
        }
      } catch { /* ignore */ }
      return originalSend.call(this, body);
    };
    if (tryDefine(xhr, 'open', patchedOpen)) next.open = patchedOpen; else errors.push('xhr.open');
    if (tryDefine(xhr, 'send', patchedSend)) next.send = patchedSend; else errors.push('xhr.send');
  } else {
    errors.push('xhr.missing');
  }
  if (currentFetch) {
    const originalFetch = currentFetch;
    const patchedFetch = function (input, init) {
      let url = '';
      let method = 'GET';
      try {
        url = typeof input === 'string' ? input : (input && input.url) || '';
        method = String((init && init.method) || (input && input.method) || 'GET').toUpperCase();
        logRequest(method, url);
        if (isSkinSelectionRequest(method, url)) captureIntentBody(init && init.body);
      } catch { /* ignore */ }
      const result = originalFetch.apply(win, arguments);
      if (!isCarouselRequest(url) || !readConfig().unlockLockedSkins ||
          !result || typeof result.then !== 'function') return result;
      return result.then(async (response) => {
        try {
          const text = await response.clone().text();
          const body = patchCarouselJson(text);
          const ResponseCtor = (win && win.Response) || Response;
          const headers = {};
          try { response.headers.forEach((value, key) => { headers[key] = value; }); } catch { /* ignore */ }
          carouselPatched++;
          if (!win.__lgaInternal) clientCarouselHits++;
          return new ResponseCtor(body, {
            status: response.status,
            statusText: response.statusText,
            headers,
          });
        } catch { return response; }
      });
    };
    if (tryDefine(win, 'fetch', patchedFetch)) next.fetch = patchedFetch; else errors.push('fetch');
  } else {
    errors.push('fetch.missing');
  }
  intentWindows.set(win, next);
  return errors.length ? 'partial:' + errors.join(',') : 'ok';
}

function scanIntentWindows(win, depth, prefix, results) {
  if (!active) return;
  results.push(prefix + '=' + installIntoWindow(win));
  if (depth >= 2) return;
  let count = 0;
  try { count = win.frames.length; } catch { return; }
  for (let index = 0; index < count; index++) {
    let child = null;
    try { child = win.frames[index]; } catch { results.push(prefix + '/' + index + '=blocked'); continue; }
    scanIntentWindows(child, depth + 1, prefix + '/' + index, results);
  }
}

/**
 * Rose 的做法：在 champ-select 插件初始化后包住它的 socket。
 * 1) skin-carousel-skins 事件里把皮肤标记为已解锁；
 * 2) 选中未拥有皮肤后 5 秒内，跳过把 skin-selector-info 拉回基础皮肤的事件。
 */
let rcpHookState = 'pending';
let rcpPatched = 0;

function installChampSelectSocketHook() {
  if (rcpHookState === 'ok' || rcpHookState === 'registered') return rcpHookState;
  try {
    if (!window.rcp || typeof window.rcp.postInit !== 'function') {
      rcpHookState = 'waiting';
      setTimeout(installChampSelectSocketHook, 500);
      return rcpHookState;
    }
    window.rcp.postInit('rcp-fe-lol-champ-select', (api) => {
      try {
        const socket = api && api.champSelectBinding && api.champSelectBinding.socket
          && api.champSelectBinding.socket._websocket;
        if (!socket || typeof socket.onmessage !== 'function') {
          rcpHookState = 'no-socket';
          writeHookState({ rcp: rcpHookState });
          return;
        }
        const parent = socket.onmessage;
        socket.onmessage = function (event) {
          try {
            const text = event && typeof event.data === 'string' ? event.data : '';
            if (text && text.indexOf('/lol-champ-select/v1/') >= 0) {
              const payload = JSON.parse(text);
              const body = Array.isArray(payload) ? payload[2] : null;
              const uri = body && String(body.uri || '');
              if (body && body.data && uri.indexOf('/skin-carousel-skins') >= 0 &&
                  readConfig().unlockLockedSkins) {
                unlockCarouselPayload(body.data);
                rcpPatched++;
                writeHookState({ rcp: 'ok', rcpPatched: rcpPatched });
                return parent.call(this, { data: JSON.stringify(payload) });
              }
              if (body && body.data && uri.indexOf('/skin-selector-info') >= 0 &&
                  Number(body.data.selectedSkinId || 0) % 1000 === 0 &&
                  Date.now() - lastNonBaseIntentAt < 5000) {
                return;
              }
            }
          } catch { /* ignore */ }
          return parent.call(this, event);
        };
        rcpHookState = 'ok';
        writeHookState({ rcp: 'ok', rcpPatched: rcpPatched });
      } catch {
        rcpHookState = 'error';
        writeHookState({ rcp: rcpHookState });
      }
    });
    rcpHookState = 'registered';
    writeHookState({ rcp: rcpHookState });
    return rcpHookState;
  } catch {
    rcpHookState = 'blocked';
    return rcpHookState;
  }
}
function installSkinIntentHook() {
  writeHookState({ phase: 'enter' });
  const scan = () => {
    if (!active) return;
    const results = [];
    try { scanIntentWindows(window, 0, 'top', results); }
    catch (error) { results.push('error:' + String((error && error.message) || error)); }
    const unlockFrames = [];
    try { scanUnlockWindows(window, 0, 'top', unlockFrames); }
    catch (error) { unlockFrames.push('error:' + String((error && error.message) || error)); }
    void prefetchCarousel(window);
    const chromaElements = [];
    const dumpStyle = (win, node) => {
      const pick = (style) => ({
        bg: String(style.backgroundImage || '').slice(-48),
        color: String(style.backgroundColor || ''),
        mask: String(style.maskImage || '').slice(-40),
        wmask: String(style.webkitMaskImage || '').slice(-48),
        content: String(style.content || '').slice(0, 60),
      });
      let out = {};
      try {
        out.own = pick(win.getComputedStyle(node));
        out.before = pick(win.getComputedStyle(node, '::before'));
        out.after = pick(win.getComputedStyle(node, '::after'));
      } catch { /* ignore */ }
      return out;
    };
    const parentChain = (node) => {
      const chain = [];
      let current = node;
      for (let i = 0; i < 3 && current; i++) {
        chain.push(String(current.className || current.tagName || '').slice(0, 40));
        current = current.parentElement;
      }
      return chain;
    };
    const collectChroma = (win, prefix, depth) => {
      if (!win || depth > 2 || chromaElements.length > 18) return;
      try {
        const doc = win.document;
        const nodes = deepQueryAll(doc, '[class*="chroma"], [class*="Chroma"]');
        for (const node of nodes.slice(0, 12)) {
          const rect = node.getBoundingClientRect();
          const entry = {
            frame: prefix,
            tag: node.tagName,
            cls: String(node.className || '').slice(0, 46),
            rect: [Math.round(rect.x), Math.round(rect.y), Math.round(rect.width), Math.round(rect.height)],
            style: dumpStyle(win, node),
            chain: parentChain(node),
            html: String(node.outerHTML || '').slice(0, 260),
          };
          try {
            const hit = doc.elementsFromPoint?.(rect.x + rect.width / 2, rect.y + rect.height / 2) || [];
            entry.hit = hit.slice(0, 3).map((item) => String(item.className || item.tagName || '').slice(0, 40));
          } catch { /* ignore */ }
          chromaElements.push(entry);
        }
      } catch { /* blocked */ }
      let count = 0;
      try { count = win.frames.length; } catch { return; }
      for (let i = 0; i < count; i++) {
        let child = null;
        try { child = win.frames[i]; } catch { continue; }
        collectChroma(child, prefix + '/' + i, depth + 1);
      }
    };
    try { collectChroma(window, 'top', 0); } catch { /* ignore */ }
    try {
      // 清掉之前注入的遮罩色块与自绘条，恢复客户端原样。
      for (const node of document.querySelectorAll('.lga-chroma-cover')) node.remove();
      document.getElementById('lga-chroma-strip')?.remove();
      document.getElementById('lga-inline-chromas')?.remove();
    } catch { /* ignore */ }
    writeHookState({
      phase: 'scan', windows: results, unlockFrames, chromaElements,
      unlock: unlockLastResult || null, unlockProbe, unlockClicks,
      carouselKeys: carouselSample, carouselPatched, clientCarouselHits, requestLog,
      matched: intentMatches, rejected: intentRejected, lastMatch: intentLastMatch || null,
    });
  };
  scan();
  intentTimers.push(window.setInterval(scan, 2000));
  intentRestore = () => { for (const timer of intentTimers) window.clearInterval(timer); intentTimers.length = 0; };
  intentInstalled = true;
}

function writeSkinIntent(skinId, chromaId) {
  const intentAt = Date.now();
  const intentKey = skinId + ':' + (chromaId || 0);
  // 同一个皮肤允许在冷却后重新点击：预挂载失败时用户再点一次必须产生新意图。
  if (intentKey === lastIntentSkinId && intentAt - lastIntentAt < INTENT_REPEAT_MS) return;
  lastIntentSkinId = intentKey;
  lastIntentAt = intentAt;
  skinIntent = { skinId, chromaId: chromaId || 0, championId: Math.floor(skinId / 1000), at: intentAt };
  if (context?.fs?.write) {
    try { void context.fs.write('skin-intent.json', JSON.stringify({ skinIntent })); } catch { /* ignore */ }
  }
  try { void reportRuntime(); } catch { /* ignore */ }
  try { localStorage.setItem('lol-game-assistant.skin-intent.v1', JSON.stringify(skinIntent)); } catch { /* ignore */ }
  writeHookState({
    phase: 'intent', skinId, chromaId: chromaId || 0,
    matched: intentMatches, rejected: intentRejected, lastMatch: intentLastMatch,
  });
}

/**
 * 选人页解锁：16.23 的皮肤按钮只认 skin.unlocked，未购买皮肤点下去是购买窗。
 * 这里拦截锁按钮的点击，直接向 LCU 写入 selectedSkinId（客户端会立刻把它显示为已选中），
 * 再由助手的游戏外换肤在游戏内渲染。
 */
const UNLOCK_TOAST_ID = 'lga-skin-unlock-toast';let unlockCache = { at: 0, list: null };
let unlockPending = false;
let unlockLastResult = null;
let unlockToastTimer = 0;

function normalizeSkinName(value) {
  return String(value || '').replace(/[\s·・]/g, '').toLowerCase();
}

/** 预览海报 URL 里的 5–6 位数字就是皮肤 ID（如 .../80/80012.jpg）。 */
function skinIdFromSplash(doc = document) {
  const values = [];
  deepQueryAll(doc, '.champion-preview video, .champion-preview img, [class*="champion-splash"] video, [class*="champion-splash"] img')
    .forEach((node) => values.push(node.currentSrc || node.src || ''));
  deepQueryAll(doc, '[class*="champion-splash"]').forEach((node) => {
    try { values.push(doc.defaultView.getComputedStyle(node).backgroundImage || ''); } catch { /* ignore */ }
  });
  for (const value of values) {
    const match = String(value).match(/(\d{5,6})/);
    if (match) return Number(match[1]);
  }
  return 0;
}

async function loadSkinCarousel(win = window) {
  const now = Date.now();
  if (unlockCache.list && now - unlockCache.at < 4000) return unlockCache.list;
  const list = await fetchJsonFrom(win, '/lol-champ-select/v1/skin-carousel-skins');
  unlockCache = { at: now, list: Array.isArray(list) ? list : null };
  return unlockCache.list;
}

async function resolveViewedSkin(doc = document, win = window) {
  const nameNode = deepQueryAll(doc, '.champion-skin-name')[0]
    || deepQueryAll(doc, '[class*="skin-name"]')[0] || null;
  const shown = normalizeSkinName(nameNode?.textContent);
  let list = null;
  try { list = await loadSkinCarousel(win); } catch { /* 列表不可用时退回海报 URL */ }
  if (list && shown) {
    const hit = list.find((item) => normalizeSkinName(item?.name) === shown)
      || list.find((item) => normalizeSkinName(item?.name).endsWith(shown))
      || list.find((item) => normalizeSkinName(item?.name).startsWith(shown));
    if (hit?.id > 0) return hit;
  }
  const fromSplash = skinIdFromSplash(doc);
  if (fromSplash > 0) return list?.find((item) => item?.id === fromSplash) || { id: fromSplash, name: '' };
  return null;
}

async function selectChampionSkin(win, skinId, chromaId = 0) {
  const sender = win && typeof win.fetch === 'function' ? win.fetch : fetch;
  const body = chromaId > 0
    ? { selectedSkinId: skinId, selectedChromaId: chromaId }
    : { selectedSkinId: skinId };
  const response = await sender.call(win || undefined, '/lol-champ-select/v1/session/my-selection', {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });
  if (!response.ok) throw new Error(`HTTP ${response.status}`);
}

async function fetchJsonFrom(win, url, options = {}) {
  if (!win || typeof win.fetch !== 'function') return fetchJson(url, options);
  win.__lgaInternal = (win.__lgaInternal || 0) + 1;
  try {
    const response = await win.fetch.call(win, url, options);
    if (!response.ok) throw new Error(`请求失败：HTTP ${response.status}`);
    return response.status === 204 ? null : await response.json();
  } finally { win.__lgaInternal = Math.max(0, (win.__lgaInternal || 1) - 1); }
}

function showUnlockToast(text, error = false) {
  if (!active || !document.body) return;
  let node = document.getElementById(UNLOCK_TOAST_ID);
  if (!node) {
    node = document.createElement('div');
    node.id = UNLOCK_TOAST_ID;
    document.body.appendChild(node);
  }
  node.textContent = text;
  node.dataset.error = error ? '1' : '0';
  window.clearTimeout(unlockToastTimer);
  unlockToastTimer = window.setTimeout(() => { document.getElementById(UNLOCK_TOAST_ID)?.remove(); }, 2600);
}

async function unlockViewedSkin(doc = document, win = window) {
  if (unlockPending) return;
  unlockPending = true;
  try {
    const skin = await resolveViewedSkin(doc, win);
    if (!skin?.id) throw new Error('未识别当前预览的皮肤');
    await selectChampionSkin(win, skin.id);
    unlockLastResult = { at: Date.now(), id: skin.id, name: skin.name || '', ok: true };
    writeHookState({ phase: hookState.phase, unlock: unlockLastResult });
  } catch (error) {
    unlockLastResult = { at: Date.now(), ok: false, error: String((error && error.message) || error) };
    writeHookState({ phase: hookState.phase, unlock: unlockLastResult });
  } finally {
    unlockPending = false;
  }
}

function itemFingerprint(item) {
  if (!item) return null;
  const attrs = {};
  try {
    for (const name of item.getAttributeNames()) {
      const value = String(item.getAttribute(name) || '');
      if (value.length <= 120) attrs[name] = value;
    }
  } catch { /* ignore */ }
  const imgs = [];
  try {
    for (const node of item.querySelectorAll('img')) {
      const src = node.currentSrc || node.src || '';
      if (src) imgs.push(src.slice(-60));
    }
    for (const node of item.querySelectorAll('[style*="background"]')) {
      const style = node.getAttribute('style') || '';
      if (style.length <= 160) imgs.push(style);
    }
  } catch { /* ignore */ }
  let text = '';
  try { text = String(item.textContent || '').replace(/\s+/g, ' ').trim().slice(0, 60); } catch { /* ignore */ }
  return { attrs, imgs: imgs.slice(0, 4), text };
}

function recordUnlockClick(event, handled, item = null) {
  try {
    const path = (typeof event.composedPath === 'function' ? event.composedPath() : [])
      .filter((node) => node && node.nodeType === 1)
      .slice(0, 8)
      .map((node) => String(node.tagName || '') + '.' + String(node.className || '').slice(0, 70));
    const interesting = handled || Boolean(item) || path.some((entry) => /skin|unlock|carousel/i.test(entry));
    if (!interesting) return;
    unlockClicks.push({ at: Date.now(), handled, path, item: itemFingerprint(item) });
    if (unlockClicks.length > 5) unlockClicks.shift();
    writeHookState({ phase: hookState.phase, unlock: unlockLastResult || null, unlockClicks });
  } catch { /* ignore */ }
}

function findChromaButton(event) {
  try {
    const path = typeof event.composedPath === 'function' ? event.composedPath() : [];
    for (const node of path) {
      if (node && node.nodeType === 1 && node.classList && node.classList.contains('chroma-button')) return node;
    }
  } catch { /* ignore */ }
  return null;
}

function findSkinItem(event) {
  try {
    const path = typeof event.composedPath === 'function' ? event.composedPath() : [];
    for (const node of path) {
      if (node && node.nodeType === 1 && node.classList && node.classList.contains('skin-selection-item')) return node;
    }
  } catch { /* ignore */ }
  return null;
}

/** 从缩略图元素本身解析皮肤 ID：属性、图片 URL、背景图都试一遍。 */
function skinIdFromItem(item) {
  if (!item) return 0;
  const values = [];
  try {
    for (const name of item.getAttributeNames()) values.push(String(item.getAttribute(name) || ''));
  } catch { /* ignore */ }
  try {
    for (const node of item.querySelectorAll('img')) values.push(node.currentSrc || node.src || '');
    for (const node of item.querySelectorAll('[style]')) values.push(node.getAttribute('style') || '');
  } catch { /* ignore */ }
  for (const value of values) {
    const match = String(value).match(/(\d{5,6})/);
    if (match) return Number(match[1]);
  }
  return 0;
}

function onUnlockSkinClick(event) {
  if (!active || !readConfig().unlockLockedSkins) return;
  let onArrow = false;
  try {
    const path = typeof event.composedPath === 'function' ? event.composedPath() : [];
    onArrow = path.some((node) => node && node.nodeType === 1 && node.classList
      && (node.classList.contains('skin-selection-button') || node.classList.contains('lol-uikit-arrow-button')));
  } catch { /* ignore */ }
  if (onArrow) clearPreviewOverride();
  const chromaButton = findChromaButton(event);
  if (chromaButton) {
    recordUnlockClick(event, true);
    const doc = chromaButton.ownerDocument || document;
    const win = doc.defaultView || window;
    void unlockChroma(chromaButton, doc, win);
    return;
  }
  const item = findSkinItem(event);
  if (item) {
    const skinNum = skinNumFromItem(item);
    const entry = findCarouselSkin(skinNum);
    // 完全不拦事件：点击交给客户端自己处理（预览/切换），这里只负责把点击报给助手。
    recordUnlockClick(event, Boolean(entry), item);
    const doc = item.ownerDocument || document;
    const win = doc.defaultView || window;
    void unlockItemSkin(item, doc, win, entry);
    return;
  }
  const area = findUnlockArea(event);
  if (!area) {
    recordUnlockClick(event, false);
    return;
  }
  // 锁层已设为 pointer-events:none，正常不会走到这里；万一命中也不拦，保持原生行为。
  recordUnlockClick(event, false);
  const doc = area.ownerDocument || document;
  const win = doc.defaultView || window;
  void unlockViewedSkin(doc, win);
}

/** 从缩略图解析皮肤号：优先 URL 里的 /Skin<NN>/，再退回任意 5–6 位数字。 */
function skinNumFromItem(item) {
  if (!item) return 0;
  const values = [];
  try {
    for (const node of item.querySelectorAll('img')) values.push(node.currentSrc || node.src || '');
    for (const node of item.querySelectorAll('[style]')) values.push(node.getAttribute('style') || '');
    for (const name of item.getAttributeNames()) values.push(String(item.getAttribute(name) || ''));
  } catch { /* ignore */ }
  for (const value of values) {
    const named = String(value).match(/\/Skin(\d+)\//i);
    if (named) return Number(named[1]);
  }
  for (const value of values) {
    const digits = String(value).match(/(\d{5,6})/);
    if (digits) {
      const number = Number(digits[1]);
      return number >= 1000 ? number % 1000 : number;
    }
  }
  return 0;
}

async function currentChampionId(win) {
  try {
    const session = await fetchJsonFrom(win, '/lol-champ-select/v1/session');
    const cell = session?.localPlayerCellId;
    const me = (session?.myTeam || []).find((member) => member.cellId === cell);
    return me?.championId || 0;
  } catch { return 0; }
}

/** 当前预览的皮肤名（客户端不写内联背景，只能靠名字文本判断）。 */
function currentPreviewName(doc) {
  let best = '';
  for (const node of deepQueryAll(doc, '.champion-skin-name')) {
    const text = normalizeSkinName(node.textContent);
    if (text.length > best.length) best = text;
  }
  return best;
}

function previewIndex(list, doc) {
  const name = currentPreviewName(doc);
  if (!name) return -1;
  return list.findIndex((entry) => normalizeSkinName(entry?.name) === name);
}

/** 合成完整鼠标事件：客户端的箭头组件只认这套（含坐标与 pointer 序列）。 */
function synthesizeClick(win, element) {
  let rect = { left: 0, top: 0, width: 0, height: 0 };
  try { rect = element.getBoundingClientRect(); } catch { /* ignore */ }
  const base = {
    bubbles: true, cancelable: true, composed: true, view: win,
    clientX: rect.left + rect.width / 2, clientY: rect.top + rect.height / 2,
    button: 0,
  };
  const pointer = { ...base, pointerId: 1, pointerType: 'mouse', isPrimary: true, width: 1, height: 1 };
  try { element.dispatchEvent(new win.PointerEvent('pointerdown', { ...pointer, buttons: 1 })); } catch { /* ignore */ }
  try { element.dispatchEvent(new win.MouseEvent('mousedown', { ...base, buttons: 1 })); } catch { /* ignore */ }
  try { element.dispatchEvent(new win.PointerEvent('pointerup', { ...pointer, buttons: 0 })); } catch { /* ignore */ }
  try { element.dispatchEvent(new win.MouseEvent('mouseup', { ...base, buttons: 0 })); } catch { /* ignore */ }
  try { element.dispatchEvent(new win.MouseEvent('click', base)); } catch { /* ignore */ }
}

/** 用左右箭头把中间预览走到目标皮肤；每一步都校验是否真的移动。 */
/** 三种手段依次尝试，返回 { moved, method }。 */
/** 三种输入手段，按模式触发一次。 */
function firePreviewInput(mode, win, button, forward, doc) {
  if (mode === 'click') { try { button.click(); } catch { /* ignore */ } return; }
  if (mode === 'synthetic') { synthesizeClick(win, button); return; }
  const code = forward ? 'ArrowRight' : 'ArrowLeft';
  const node = doc.activeElement || doc.body || doc;
  for (const type of ['keydown', 'keyup']) {
    try {
      node.dispatchEvent(new win.KeyboardEvent(type, {
        key: code, code, keyCode: forward ? 39 : 37, which: forward ? 39 : 37,
        bubbles: true, cancelable: true, composed: true,
      }));
    } catch { /* ignore */ }
  }
}

/** 轮询等待预览名变化，返回是否真的变了。 */
async function waitPreviewChange(win, doc, before, timeout) {
  const wait = (ms) => new Promise((resolve) => win.setTimeout(resolve, ms));
  const deadline = Date.now() + timeout;
  while (Date.now() < deadline) {
    await wait(60);
    if (currentPreviewName(doc) !== before) return true;
  }
  return false;
}

/** 一次只走一格：点一下 → 等名字变化 → 再算剩余距离。 */
async function stepPreviewTo(doc, win, targetId, list) {
  const result = { moved: 0, method: 'none' };
  if (!Array.isArray(list) || list.length === 0) return result;
  const target = list.findIndex((entry) => entry.id === targetId);
  if (target < 0) return result;
  const wait = (ms) => new Promise((resolve) => win.setTimeout(resolve, ms));
  const buttonOf = (forward) => deepQueryAll(doc,
    forward ? '.skin-selection-button.right' : '.skin-selection-button.left')[0] || null;

  let method = 'none';
  for (const mode of ['click', 'synthetic', 'keyboard']) {
    const index = previewIndex(list, doc);
    if (index < 0 || index === target) return result;
    const forward = target > index;
    const button = buttonOf(forward);
    if (!button) return result;
    const before = currentPreviewName(doc);
    firePreviewInput(mode, win, button, forward, doc);
    if (await waitPreviewChange(win, doc, before, 800)) {
      method = mode;
      result.method = mode;
      result.moved = 1;
      break;
    }
  }
  if (method === 'none') return result;

  for (let guard = 0; guard < 40; guard++) {
    await wait(140);
    const index = previewIndex(list, doc);
    if (index < 0 || index === target) break;
    const forward = target > index;
    const button = buttonOf(forward);
    if (!button) break;
    const before = currentPreviewName(doc);
    firePreviewInput(method, win, button, forward, doc);
    if (!await waitPreviewChange(win, doc, before, 900)) break;
    result.moved++;
  }
  return result;
}
/** 记录中间预览的真实结构，供诊断。 */
function previewProbe(doc, entry) {
  const selectors = ['.champion-splash-background', '.champion-preview', '.champion-skin-name',
    '[class*="champion-splash"]', '[class*="splash"]'];
  return {
    splashPath: String(entry?.splashPath || '').slice(-80),
    chromaPreviewPath: String(entry?.chromaPreviewPath || '').slice(-80),
    nodes: selectors.map((selector) => {
      let list = [];
      try { list = deepQueryAll(doc, selector); } catch { /* ignore */ }
      const first = list[0] || null;
      return {
        selector,
        count: list.length,
        cls: first ? String(first.className || '').slice(0, 60) : '',
        bg: first ? String(first.style.backgroundImage || '').slice(-70) : '',
      };
    }),
  };
}

/** 把中间大预览切到被点中的皮肤（客户端不接受未拥有选择，不会自己切）。 */
function applyPreviewOverride(entry, item) {
  try {
    const doc = item?.ownerDocument || document;
    const splash = entry?.splashPath || entry?.chromaPreviewPath || '';
    const tile = (() => {
      const node = item?.querySelector?.('[style*="background-image"]');
      const match = String(node?.getAttribute('style') || '').match(/url\(([^)]+)\)/);
      return match ? match[1].replace(/["']/g, '') : '';
    })();
    const target = deepQueryAll(doc, '.champion-splash-background')[0]
      || deepQueryAll(doc, '[class*="champion-splash"]')[0];
    const nameNode = deepQueryAll(doc, '.champion-skin-name')[0] || null;
    if (!target && !nameNode) return;
    if (!previewSaved) {
      previewSaved = {
        node: target || null,
        background: target ? (target.style.backgroundImage || '') : '',
        name: nameNode ? nameNode.textContent : '',
      };
    }
    if (target) {
      const url = splash || tile;
      if (url) target.style.backgroundImage = `url("${url}")`;
    }
    if (nameNode && entry?.name) nameNode.textContent = entry.name;
  } catch { /* ignore */ }
}

function clearPreviewOverride() {
  if (!previewSaved) return;
  try {
    if (previewSaved.node) previewSaved.node.style.backgroundImage = previewSaved.background || '';
    if (previewSaved.name !== null) {
      const nameNode = deepQueryAll(document, '.champion-skin-name')[0];
      if (nameNode) nameNode.textContent = previewSaved.name;
    }
  } catch { /* ignore */ }
  previewSaved = null;
}

/** 点炫彩：取当前预览皮肤的 childSkins，按按钮位置对出 chromaId。 */
async function unlockChroma(button, doc, win) {
  try {
    let list = carouselCache.list;
    try { list = await fetchJsonFrom(win, '/lol-champ-select/v1/skin-carousel-skins'); } catch { /* 用量缓存 */ }
    if (Array.isArray(list)) carouselCache = { at: Date.now(), list };
    if (!Array.isArray(list) || list.length === 0) return;
    const shown = currentPreviewName(doc);
    let entry = list.find((item) => normalizeSkinName(item?.name) === shown) || null;
    if (!entry) {
      const index = previewIndex(list, doc);
      entry = index >= 0 ? list[index] : null;
    }
    if (!entry) return;
    const children = Array.isArray(entry.childSkins) ? entry.childSkins : [];
    const buttons = deepQueryAll(doc, '.chroma-button');
    const index = buttons.indexOf(button);
    const chroma = index >= 0 ? children[index] : null;
    try { button.__lgaChromaPreview = String(chroma?.chromaPreviewPath || chroma?.chromaPath || ''); }
    catch { /* ignore */ }
    const skinId = Number(entry.id) || 0;
    const chromaId = Number(chroma?.id) || 0;
    if (!skinId) return;
    writeSkinIntent(skinId, chromaId);
    // 和客户端自己点已拥有炫彩一样写会话，界面才会真正切过去。
    let httpError = '';
    try { await selectChampionSkin(win, skinId, chromaId); }
    catch (error) { httpError = String((error && error.message) || error); }
    unlockLastResult = { at: Date.now(), id: skinId, chromaId, ok: !httpError, mode: 'chroma-patch', error: httpError };
    try {
      const probe = {
        index,
        buttons: buttons.length,
        children: children.slice(0, 8).map((child) => ({ id: child?.id, name: String(child?.name || '').slice(0, 12), unlocked: child?.unlocked })),
        button: {
          cls: String(button.className || '').slice(0, 60),
          bg: String((button.querySelector?.('[style*="background-image"]')?.getAttribute('style') || '')).slice(-70),
          html: String(button.outerHTML || '').slice(0, 420),
          inner: String(button.innerHTML || '').slice(0, 900),
          styles: (() => {
            try {
              const view = button.ownerDocument.defaultView;
              const pick = (style) => ({
                bg: String(style.backgroundImage || '').slice(-70),
                mask: String(style.maskImage || '').slice(-50),
                webkitMask: String(style.webkitMaskImage || '').slice(-70),
                content: String(style.content || '').slice(0, 160),
              });
              const own = pick(view.getComputedStyle(button));
              const before = pick(view.getComputedStyle(button, '::before'));
              const after = pick(view.getComputedStyle(button, '::after'));
              const children = [];
              let nodes = [];
              try { nodes = Array.from(button.querySelectorAll('*')); } catch { /* ignore */ }
              for (const node of nodes.slice(0, 8)) {
                const cls = String(node.className || '').slice(0, 28);
                children.push({
                  cls,
                  own: pick(view.getComputedStyle(node)),
                  before: pick(view.getComputedStyle(node, '::before')),
                  after: pick(view.getComputedStyle(node, '::after')),
                });
              }
              return { own, before, after, children };
            } catch { return null; }
          })(),
          child: (() => { try { return JSON.stringify(chroma || {}).slice(0, 500); } catch { return ''; } })(),
        },
      };
      if (unlockClicks.length > 0) unlockClicks[unlockClicks.length - 1].chromaProbe = probe;
    } catch { /* ignore */ }
    writeHookState({ phase: hookState.phase, unlock: unlockLastResult, unlockClicks });
  } catch (error) {
    unlockLastResult = { at: Date.now(), ok: false, error: String((error && error.message) || error) };
    try { writeHookState({ phase: hookState.phase, unlock: unlockLastResult, unlockClicks }); } catch { /* ignore */ }
  }
}

async function unlockItemSkin(item, doc, win, entry = null) {
  try {
    let skinId = entry?.id || 0;
    if (!skinId) skinId = skinNumFromItem(item);
    if (skinId > 0 && skinId < 1000) {
      const championId = await currentChampionId(win);
      if (championId > 0) skinId = championId * 1000 + skinId;
    }
    if (!skinId) return;
    // 只上报意图：不写会话、不改界面、不拦事件，客户端点击行为保持原生。
    writeSkinIntent(skinId, 0);
    unlockLastResult = { at: Date.now(), id: skinId, ok: true, mode: 'intent-only' };
    writeHookState({ phase: hookState.phase, unlock: unlockLastResult, unlockClicks });
  } catch (error) {
    unlockLastResult = { at: Date.now(), ok: false, error: String((error && error.message) || error) };
    try { writeHookState({ phase: hookState.phase, unlock: unlockLastResult, unlockClicks }); } catch { /* ignore */ }
  }
}

const UNLOCK_STYLE_ID = 'lga-skin-unlock-style';
const unlockDocs = new WeakMap();
let unlockProbe = null;
let unlockClicks = [];
let previewSaved = null;
let carouselCache = { at: 0, list: null };
let carouselPatched = 0;
let clientCarouselHits = 0;
let requestLog = [];
function logRequest(method, url) {
  try {
    const text = String(url || '');
    if (!/champ-select|champion|inventory|loot|store/i.test(text)) return;
    requestLog.push(String(method || 'GET') + ' ' + text.slice(0, 90));
    if (requestLog.length > 14) requestLog.shift();
  } catch { /* ignore */ }
}
let carouselSample = null;

/** 预取皮肤列表，供点击时同步判断归属。 */
async function prefetchCarousel(win = window) {
  if (Date.now() - carouselCache.at < 3000) return;
  try {
    const list = await fetchJsonFrom(win, '/lol-champ-select/v1/skin-carousel-skins');
    if (Array.isArray(list)) {
      carouselCache = { at: Date.now(), list };
      if (!carouselSample && list.length > 0) {
        carouselSample = list.slice(0, 8).map((entry) => ({
          id: entry.id,
          name: String(entry.name || '').slice(0, 18),
          awUnlocked: entry.awUnlocked,
          unlocked: entry.unlocked,
          owned: entry.ownership ? entry.ownership.owned : undefined,
          isBase: entry.isBase,
          disabled: entry.disabled,
        }));
      }
    }
  } catch { /* 选人页外会 404，忽略 */ }
}

function findCarouselSkin(skinNum) {
  const list = carouselCache.list;
  // 缓存超过 5 秒视为不可信：宁可按已拥有放行，也不误拦正常切换。
  if (!list || !skinNum || Date.now() - carouselCache.at > 5000) return null;
  return list.find((entry) => entry && (entry.id % 1000) === skinNum) || null;
}

/** 只有明确“未拥有”才返回 true；字段缺失时按已拥有处理，交还客户端。 */
function isLockedSkin(entry) {
  if (!entry) return false;
  // 只认语义明确的字段；awUnlocked 含义未确认，先不参与判断。
  if (entry.unlocked === false) return true;
  if (entry.ownership && entry.ownership.owned === false) return true;
  if (entry.owned === false) return true;
  return false;
}

/** 深度查询：穿透 shadow DOM（客户端组件大量使用 shadow root）。 */
function deepQueryAll(root, selector, depth = 0) {
  const results = [];
  if (!root || depth > 6) return results;
  let list;
  try { list = root.querySelectorAll(selector); } catch { return results; }
  for (const node of list) results.push(node);
  let elements = [];
  try { elements = root.querySelectorAll('*'); } catch { return results; }
  for (const element of elements) {
    if (results.length > 400) break;
    if (element.shadowRoot) results.push(...deepQueryAll(element.shadowRoot, selector, depth + 1));
  }
  return results;
}

function findUnlockArea(event) {
  try {
    const path = typeof event.composedPath === 'function' ? event.composedPath() : [];
    for (const node of path) {
      if (node && node.nodeType === 1 && node.classList && node.classList.contains('unlock-skin-hit-area')) return node;
    }
  } catch { /* ignore */ }
  const target = event.target instanceof Element ? event.target : null;
  return target?.closest?.('.unlock-skin-hit-area') || null;
}

/** 把解锁用的样式注入指定文档（选人页可能在本帧，也可能在同源子帧）。 */
function ensureUnlockStyle(doc) {
  try {
    let style = doc.getElementById(UNLOCK_STYLE_ID);
    if (!style) {
      style = doc.createElement('style');
      style.id = UNLOCK_STYLE_ID;
      (doc.head || doc.documentElement).appendChild(style);
    }
    style.textContent = 'body.lga-skin-unlock .unlock-skin-hit-area{background:transparent!important;opacity:0!important;pointer-events:none!important}'
      + 'body.lga-skin-unlock .unlock-skin-hit-area img,body.lga-skin-unlock .unlock-skin-hit-area svg{opacity:0!important}'
      + '#lga-skin-unlock-toast{position:fixed;top:12%;left:50%;transform:translateX(-50%);z-index:2147483000;'
      + 'padding:8px 18px;border-radius:6px;background:rgba(12,16,24,.92);color:#fff;font-size:14px;'
      + 'line-height:20px;pointer-events:none;box-shadow:0 4px 16px rgba(0,0,0,.35)}'
      + '#lga-skin-unlock-toast[data-error="1"]{background:rgba(150,24,24,.94)}'
      + '.skin-selection-item.lga-skin-applied{outline:2px solid #4ea1ff!important;outline-offset:-2px;border-radius:4px}';
  } catch { /* ignore */ }
}

/** 在每个可访问窗口安装点击拦截；同一窗口换了文档会重新安装。 */
function ensureUnlockFrame(win) {
  if (!active || !win) return 'missing';
  let doc;
  try { doc = win.document; } catch { return 'blocked'; }
  if (!doc || !doc.body) return 'nodoc';
  const previous = unlockDocs.get(win);
  if (previous === doc) {
    try { doc.body.classList.toggle('lga-skin-unlock', readConfig().unlockLockedSkins); } catch { /* ignore */ }
    return 'ok';
  }
  try {
    doc.addEventListener('click', onUnlockSkinClick, true);
    unlockDocs.set(win, doc);
    doc.body.classList.toggle('lga-skin-unlock', readConfig().unlockLockedSkins);
    ensureUnlockStyle(doc);
    return 'ok';
  } catch { return 'blocked'; }
}

/** 扫描 2 层窗口，返回每个窗口的安装状态和命中的锁按钮数量。 */
function scanUnlockWindows(win, depth, prefix, results) {
  const state = ensureUnlockFrame(win);
  let areas = -1;
  try { areas = deepQueryAll(win.document, '.unlock-skin-hit-area').length; } catch { /* ignore */ }
  results.push(`${prefix}=${state}${areas >= 0 ? ':' + areas : ''}`);
  if (depth >= 2) return;
  let count = 0;
  try { count = win.frames.length; } catch { return; }
  for (let index = 0; index < count; index++) {
    let child;
    try { child = win.frames[index]; } catch { results.push(`${prefix}/${index}=blocked`); continue; }
    scanUnlockWindows(child, depth + 1, `${prefix}/${index}`, results);
  }
}


// 库存角标只读助手发来的短期标记，独立于客户端轮播的可用状态和选肤事件。
const SKIN_TILE = '.skin-selection-item:not(.skin-selection-item-placeholder) .skin-selection-thumbnail';
const CHROMA_TILE = '.jade-chroma-flyout-chroma-container .jade-chroma-flyout-chroma-image';
let ownership = null;
let revokedOwnershipUntil = 0;

function ownershipPath(value) {
  if (typeof value !== 'string' || !value.trim()) return '';
  try {
    const url = new URL(value.trim(), 'https://localhost/');
    return url.host ? decodeURI(url.pathname).toLowerCase() : '';
  } catch { return ''; }
}

function ownershipTilePath(node) {
  const css = node.ownerDocument.defaultView.getComputedStyle(node).backgroundImage;
  const match = /^url\(\s*(?:"([^"]+)"|'([^']+)'|([^"'()]+))\s*\)$/i.exec(css);
  return match ? ownershipPath(match[1] || match[2] || match[3]) : '';
}

async function ownedTilePaths(hint, puuid) {
  const catalog = await fetchJson('/lol-game-data/assets/v1/champions/' + hint.championId + '.json');
  const paths = new Map();
  function add(item) {
    const id = Number(item?.id);
    for (const source of [item?.tilePath, item?.chromaPath]) {
      const path = ownershipPath(source);
      if (!path) continue;
      // 多个条目共用图片时无法确认缩略图的归属。
      paths.set(path, paths.has(path) && paths.get(path) !== id ? 0 : id);
    }
  }
  for (const skin of catalog.skins || []) {
    add(skin);
    for (const chroma of skin.chromas || []) add(chroma);
  }
  for (const chroma of catalog.chromas || []) add(chroma);
  const marks = new Set(hint.marks);
  const encoder = new TextEncoder();
  const owned = new Set();
  await Promise.all(Array.from(paths, async ([path, id]) => {
    if (!Number.isSafeInteger(id) || Math.floor(id / 1000) !== hint.championId || id % 1000 === 0) return;
    const bytes = encoder.encode(hint.until + ':' + puuid + ':' + id);
    const digest = await crypto.subtle.digest('SHA-256', bytes);
    if (marks.has(btoa(String.fromCharCode(...new Uint8Array(digest))))) owned.add(path);
  }));
  return owned;
}

function verifiedOwnership(state) {
  return active && state && state === ownership && managedConfig?.enabled !== false &&
    managedConfig?.unlockLockedSkins !== false && state.hint.until > Date.now() &&
    Date.now() - state.verifiedAt < 5000 && state.paths?.size > 0;
}

function clearSkinOwnership() {
  const state = ownership;
  if (!state) return;
  ownership = null;
  window.clearTimeout(state.expiry);
  state.observer.disconnect();
  for (const badge of state.badges.values()) badge.remove();
  if (active && state.rendered) void reportRuntime();
}

function revokeSkinOwnership() {
  // 注销与配置更新可能不同步，下一轮轮询也不能重新接受同一份旧标识。
  revokedOwnershipUntil = managedConfig?.skinOwnership?.until || 0;
  clearSkinOwnership();
}

function renderSkinOwnership(state) {
  if (ownership !== state) return;
  state.observer.disconnect();
  const visible = new Set();
  function scan(win, depth) {
    if (depth > 4) return;
    let doc;
    try {
      doc = win.document;
      if (depth && !win.frameElement?.getClientRects().length) return;
    } catch { return; }
    for (const node of deepQueryAll(doc, SKIN_TILE + ',' + CHROMA_TILE)) {
      if (!visibleOwnedTile(state, node)) continue;
      const chroma = node.matches(CHROMA_TILE);
      let badge = state.badges.get(node);
      if (!badge || badge.parentNode !== node) {
        badge?.remove();
        badge = doc.createElement('span');
        badge.setAttribute('data-lga-skin-owned', '');
        badge.setAttribute('aria-label', '已拥有');
        badge.textContent = chroma ? '✓' : '✓ 已拥有';
        badge.style.cssText = 'position:absolute;pointer-events:none!important;user-select:none;z-index:8;' +
          'background:#106346;color:white;font:bold 11px/16px sans-serif;white-space:nowrap;text-align:center;' +
          (chroma ? 'border-radius:50%;width:16px;' : 'border-radius:4px;padding:0 4px;margin:3px;');
        if (win.getComputedStyle(node).position !== 'static') {
          badge.style.top = '0';
          badge.style.left = '0';
        }
        node.prepend(badge);
        state.badges.set(node, badge);
      }
      if (!badge.isConnected || !badge.getClientRects().length) continue;
      visible.add(node);
      state.observer.observe(node, { attributes: true, attributeFilter: ['style', 'class'], childList: true });
      const item = node.closest('.skin-selection-item,.jade-chroma-flyout-chroma-container');
      if (item) state.observer.observe(item, { attributes: true, attributeFilter: ['class'], childList: true });
    }
    for (let i = 0; i < win.frames.length; i++) scan(win.frames[i], depth + 1);
  }
  if (verifiedOwnership(state)) {
    try { scan(window, 0); } catch { visible.clear(); }
  }
  for (const [node, badge] of state.badges) {
    if (visible.has(node)) continue;
    badge.remove();
    state.badges.delete(node);
  }
  if (state.rendered !== (visible.size > 0)) {
    state.rendered = visible.size > 0;
    void reportRuntime();
  }
}

function visibleOwnedTile(state, node) {
  return node.isConnected && node.getClientRects().length &&
    node.checkVisibility?.({ visibilityProperty: true, opacityProperty: true }) !== false &&
    state.paths.has(ownershipTilePath(node));
}

// 客户端复用缩略图节点时立即移除失效标记，不在每次动画改动时遍历整个文档。
function pruneSkinOwnership(state) {
  if (state !== ownership) return;
  for (const [node, badge] of state.badges) {
    try {
      if (verifiedOwnership(state) && badge.parentNode === node &&
          node.matches(SKIN_TILE + ',' + CHROMA_TILE) && visibleOwnedTile(state, node)) continue;
    } catch { /* 子窗口可能已关闭。 */ }
    state.badges.delete(node);
    badge.remove();
  }
  if (state.rendered && !state.badges.size) {
    state.rendered = false;
    void reportRuntime();
  }
}

function ownershipMember(session) {
  if (!Number.isInteger(session?.localPlayerCellId) || session.localPlayerCellId < 0 || !Array.isArray(session.myTeam)) return null;
  return session.myTeam.find(member => member?.cellId === session.localPlayerCellId);
}

async function verifySkinOwnership(state) {
  state.checking = true;
  state.requestedAt = Date.now();
  try {
    const [summoner, session] = await Promise.all([
      fetchJson('/lol-summoner/v1/current-summoner'), fetchJson('/lol-champ-select/v1/session'),
    ]);
    if (state !== ownership) return;
    const puuid = summoner?.puuid?.trim().toLowerCase();
    const member = ownershipMember(session);
    if (!validPlayerId(puuid) || member?.championId !== state.hint.championId ||
        (member.puuid && member.puuid.trim().toLowerCase() !== puuid) || (state.puuid && state.puuid !== puuid)) {
      state.verifiedAt = 0;
      state.puuid = '';
      state.paths = null;
      return;
    }
    state.puuid = puuid;
    if (!state.paths) {
      const paths = await ownedTilePaths(state.hint, puuid);
      if (state !== ownership) return;
      const confirmed = await fetchJson('/lol-summoner/v1/current-summoner');
      if (confirmed?.puuid?.trim().toLowerCase() !== puuid || state !== ownership) return;
      state.paths = paths;
    }
    state.verifiedAt = state.requestedAt;
  } catch {
    state.verifiedAt = 0;
  } finally {
    state.checking = false;
    renderSkinOwnership(state);
  }
}

// 复用托管设置的每秒轮询，目录和摘要每份提示只计算一次。
function syncSkinOwnership() {
  const hint = managedConfig?.skinOwnership;
  if (!active || managedConfig?.enabled === false || managedConfig?.unlockLockedSkins === false ||
      !Number.isSafeInteger(hint?.championId) || hint.championId <= 0 ||
      !Number.isSafeInteger(hint.until) || hint.until === revokedOwnershipUntil ||
      hint.until <= Date.now() || hint.until > Date.now() + 25000 ||
      !Array.isArray(hint.marks) ||
      !hint.marks.length || !globalThis.crypto?.subtle || typeof TextEncoder !== 'function') {
    clearSkinOwnership();
    return;
  }
  const key = ownership?.hint === hint ? ownership.key : JSON.stringify(hint);
  if (ownership?.key !== key) {
    clearSkinOwnership();
    const state = ownership = {
      hint, key, badges: new Map(), rendered: false, verifiedAt: 0, requestedAt: 0,
      observer: new MutationObserver(() => pruneSkinOwnership(state)),
      expiry: window.setTimeout(() => { if (ownership === state) clearSkinOwnership(); }, hint.until - Date.now()),
    };
  }
  renderSkinOwnership(ownership);
  if (!ownership.checking && Date.now() - ownership.requestedAt >= 3000) void verifySkinOwnership(ownership);
}

function observeSkinIdentity() {
  if (!context?.socket?.observe) return;
  // 身份变化即撤销。新提示仍须通过本机账号和选人会话的读取校验。
  const handlers = {
    '/lol-login/v1/session': revokeSkinOwnership,
    '/lol-summoner/v1/current-summoner': (data) => {
      if (ownership && (!ownership.puuid || String(data?.puuid || '').trim().toLowerCase() !== ownership.puuid))
        revokeSkinOwnership();
    },
    '/lol-champ-select/v1/session': (data) => {
      const member = ownershipMember(data);
      if (ownership && (member?.championId !== ownership.hint.championId ||
          (member.puuid && ownership.puuid && String(member.puuid).trim().toLowerCase() !== ownership.puuid)))
        clearSkinOwnership();
    },
  };
  for (const [uri, handler] of Object.entries(handlers)) {
    try {
      subscriptions.push(context.socket.observe(uri, event => {
        if (event?.eventType === 'Delete') revokeSkinOwnership();
        else if (event) handler(event.data ?? event);
      }));
    } catch { /* 旧 Loader 由轮询复核。 */ }
  }
}

function pollManagedConfig() {
  if (!context?.visualControl || !active) return;
  try {
    const text = context.visualControl.readConfig();
    if (!text) { clearSkinOwnership(); stopDraft(); return; }
    if (text === managedText) {
      configError = '';
      syncSkinOwnership();
      if (!draftState && managedConfig?.draft) syncDraftConfig();
      return;
    }
    const config = JSON.parse(text);
    if (!config || typeof config !== 'object' || Array.isArray(config)) throw new Error('invalid config');
    const forceRefresh = config.refreshNonce && config.refreshNonce !== managedConfig?.refreshNonce;
    // 仅更新短期提示时不重复刷新壁纸、战绩或英雄评级。
    const visualSettings = value => JSON.stringify(value, (key, field) => key === 'skinOwnership' || key === 'draft' ? undefined : field);
    const visualsChanged = !managedConfig || visualSettings(config) !== visualSettings(managedConfig);
    managedConfig = config;
    managedText = text;
    configError = '';
    syncSkinOwnership();
    syncDraftConfig();
    if (forceRefresh) {
      counterCache.clear(); counterIndexAt = 0; closeCounter();
    }
    if (visualsChanged) applyVisuals();
    if (forceRefresh) {
      void detectMode(); refreshTiers(true); void refreshPlayerSession(true);
      applyWallpaper(readConfig().wallpaperUrl, true);
    }
    void reportRuntime();
  } catch { clearSkinOwnership(); stopDraft(); configError = '无法读取 sc助手视觉设置，继续使用上次设置'; }
}

const CACHE_TTL = 30 * 60 * 1000;
const MODE_NAMES = { ranked: '峡谷 / 排位', aram: '极地大乱斗', arena: '斗魂竞技场', urf: '无限火力' };

// 与 Sona 的客户端内挂载点保持一致；不同补丁的 DOM 只要仍保留这些组件名便可显示角标。
const BADGE_TARGETS = [
  { selector: '.champion-grid-champion-thumbnail', size: 22, left: -2, top: 0 },
  { selector: '.champion-card-component-click-target', size: 22, left: -2, top: 0 },
  { selector: '.bench-champion-icon', size: 18, left: -2, top: -2 },
  { selector: '.champion-icon-container', size: 20, left: -2, bottom: -2 },
];
const BADGE_TARGET_SELECTOR = BADGE_TARGETS.map((target) => target.selector).join(',');

let context = null;
let observer = null;
let mountedRoot = null;
let tierCache = new Map();
let tierRequestMode = '';
let tierCacheMode = '';
let tierGeneration = 0;
let tierPending = null;
let tierUpdatedAt = 0;
let active = false;
let lifecycle = 0;
let detectedMode = '';
let detectedQueue = '';
let detectedQueueId = 0;
let retryTimer = 0;
let refreshTimer = 0;
let heartbeatTimer = 0;
let failures = 0;
let lastError = '';
let storageError = '';
let heartbeatError = '';
let modePending = false;
let subscriptions = [];
let runtimeWrite = Promise.resolve();
const requests = new Set();

const defaults = {
  showBadges: true,
  showPlayerStats: true,
  showCounters: true,
  unlockLockedSkins: true,
  tierMode: 'auto',
  hideNavigation: false,
  wallpaperUrl: '',
  wallpaperName: '',
};

function readConfig() {
  try {
    const saved = managedConfig || JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}');
    if (managedConfig?.enabled === false) return { ...defaults, showBadges: false, showPlayerStats: false, showCounters: false };
    return {
      showBadges: typeof saved?.showBadges === 'boolean' ? saved.showBadges : defaults.showBadges,
      showPlayerStats: saved?.showPlayerStats !== false,
      showCounters: saved?.showCounters !== false,
      unlockLockedSkins: saved?.unlockLockedSkins !== false,
      tierMode: ['auto', ...Object.keys(MODE_NAMES)].includes(saved?.tierMode) ? saved.tierMode : 'auto',
      hideNavigation: saved?.hideNavigation === true,
      wallpaperUrl: saved?.wallpaperEnabled === false ? '' : saved?.wallpaperUrl === 'local' ? 'local' : validWallpaper(saved?.wallpaperUrl),
      wallpaperName: typeof saved?.wallpaperName === 'string' ? saved.wallpaperName : '',
    };
  } catch {
    return { ...defaults };
  }
}

function writeConfig(config) {
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(config));
    storageError = '';
  } catch { storageError = '无法保存设置，请检查客户端存储权限。'; }
  applyVisuals();
}

function isWallpaperPage(value) {
  try { const url = new URL(value); return /(^|\.)unsplash\.com$/i.test(url.hostname) && !url.hostname.startsWith('images.') && /\/photos\//.test(url.pathname); }
  catch { return false; }
}

function validWallpaper(value) {
  if (typeof value !== 'string' || !value.trim()) return '';
  try {
    const url = new URL(value.trim());
    return ['http:', 'https:'].includes(url.protocol) ? url.href : '';
  } catch { return ''; }
}

/** Pengu calls init before League client scripts: keep only the context, no DOM work. */
export function init(penguContext) {
  context = penguContext;
  // 客户端脚本会缓存 fetch/XHR 引用，必须在这里（脚本执行前）就装上钩子。
  try { installIntoWindow(window); } catch { /* ignore */ }
  try {
    let count = 0;
    try { count = window.frames.length; } catch { /* ignore */ }
    for (let index = 0; index < count; index++) {
      try { installIntoWindow(window.frames[index]); } catch { /* ignore */ }
    }
  } catch { /* ignore */ }
}

/** Pengu calls load after the client window is available. */
export function load() {
  if (active) return;
  active = true;
  lifecycle++;
  writeHookState({ phase: 'load-start', frames: (() => { try { return window.frames.length; } catch { return -1; } })() });
  if (context?.visualControl) {
    observeSkinIdentity();
    pollManagedConfig();
    configTimer = window.setInterval(pollManagedConfig, 1000);
  } else mountPanel();
  applyVisuals();
  observer = new MutationObserver(() => {
    if (visualFrame !== null) return;
    visualFrame = scheduleVisualFrame(() => {
      visualFrame = null;
      if (!active) return;
      if (!context?.visualControl && document.getElementById(ROOT_ID) !== mountedRoot) mountPanel();
      scheduleBadgeInjection();
      schedulePlayerInjection();
      scheduleWallpaperSync();
      suppressNativeChampionPreview();
      if (counterHost && (!counterHost.isConnected || resolveChampionId(counterHost) !== counterChampion)) closeCounter();
    });
  });
  observeDom();
  if (context?.socket?.observe) {
    for (const endpoint of ['/lol-gameflow/v1/session', '/lol-lobby/v2/lobby']) {
      try { subscriptions.push(context.socket.observe(endpoint, () => { void detectMode(); })); }
      catch { /* Polling remains available on older loaders. */ }
    }
  }
  startCounters();
  startPlayerStats();
  // 炫彩 UI 全部交还客户端，插件不再绘制。
  installSkinIntentHook();
  installChampSelectSocketHook();
  document.addEventListener('click', onUnlockSkinClick, true);
  void detectMode();
  refreshTimer = window.setInterval(() => {
    void detectMode();
    refreshTiers();
  }, 30000);
  heartbeatTimer = window.setInterval(() => {
    const state = updateStatus();
    void reportRuntime(state);
  }, 10000);
  window.addEventListener('beforeunload', unload);
  window.addEventListener('storage', onStorage);
  void reportRuntime();
  window.setTimeout(() => { if (active) { ensureStyle(); showLoadedNotice(); } }, 2500);
}

export function unload() {
  active = false;
  stopDraft();
  clearSkinOwnership();
  intentRestore?.();
  intentRestore = null;
  intentInstalled = false;
  lastIntentSkinId = 0;
  document.removeEventListener('click', onUnlockSkinClick, true);
  document.getElementById(UNLOCK_TOAST_ID)?.remove();
  stopCounters();
  stopPlayerStats();
  stopWallpaper();
  lifecycle++;
  tierGeneration++;
  tierPending = null;
  counterIndexPending = null;
  window.clearTimeout(badgeTimer);
  window.clearTimeout(retryTimer);
  window.clearInterval(refreshTimer);
  window.clearInterval(heartbeatTimer);
  window.clearInterval(configTimer);
  badgeTimer = retryTimer = refreshTimer = heartbeatTimer = 0;
  for (const request of requests) request.abort();
  for (const subscription of subscriptions) subscription?.disconnect?.();
  subscriptions = [];
  window.removeEventListener('beforeunload', unload);
  window.removeEventListener('storage', onStorage);
  observer?.disconnect();
  observer = null;
  visualFrame?.();
  visualFrame = null;
  document.getElementById(ROOT_ID)?.remove();
  mountedRoot = null;
  document.getElementById(STYLE_ID)?.remove();
  document.querySelectorAll(`[${BADGE_ATTR}]`).forEach((node) => node.remove());
  restorePositions();
  document.body?.classList.remove('lga-wallpaper', 'lga-hide-navigation', 'lga-counters', 'lga-skin-unlock');
  void reportRuntime();
}

function onStorage(event) { if (event.key === STORAGE_KEY) { syncPanel(); applyVisuals(); } }

function scheduleVisualFrame(callback) {
  if (typeof window.requestAnimationFrame === 'function') {
    const id = window.requestAnimationFrame(callback);
    return () => window.cancelAnimationFrame(id);
  }
  const id = window.setTimeout(callback, 16);
  return () => window.clearTimeout(id);
}

function observeDom() {
  observer?.observe(document.body ?? document.documentElement, {
    childList: true, subtree: true, attributes: true,
    attributeFilter: ['class', 'src', 'style', 'data-champion-id', 'data-champion-id-value', 'data-champion-id-string', 'champion-id', 'data-cell-id', 'cell-id', 'data-summoner-id', 'data-puuid', 'puuid', 'data-id'],
  });
}

async function fetchJson(url, options = {}) {
  const controller = new AbortController();
  requests.add(controller);
  const timeout = window.setTimeout(() => controller.abort(), 10000);
  try {
    const response = await fetch(url, { ...options, signal: controller.signal });
    if (!response.ok) throw new Error(`请求失败：HTTP ${response.status}`);
    return response.status === 204 ? null : await response.json();
  } finally { window.clearTimeout(timeout); requests.delete(controller); }
}

function modeFromQueue(queue) {
  const mode = String(queue?.gameMode || '').toUpperCase();
  const id = Number(queue?.id ?? queue?.queueId);
  if (mode.includes('ARAM') || mode.startsWith('KIWI') || [450, 2400, 3270].includes(id)) return 'aram';
  if (mode === 'CHERRY' || [1700, 1710].includes(id)) return 'arena';
  if (mode.includes('URF') || [900, 1900].includes(id)) return 'urf';
  if (mode === 'CLASSIC' || mode === 'PRACTICETOOL' || [400, 420, 430, 440, 490, 700, 830, 840, 850, 3140].includes(id)) return 'ranked';
  return '';
}

async function detectMode() {
  if (!active || modePending) return;
  modePending = true;
  const epoch = lifecycle;
  try {
    let queue;
    try {
      const session = await fetchJson('/lol-gameflow/v1/session');
      queue = session?.gameData?.queue;
    } catch { /* The lobby exists before a gameflow session is ready. */ }
    if (!active || epoch !== lifecycle) return;
    if (!queue || (!queue.id && !queue.gameMode)) {
      const lobby = await fetchJson('/lol-lobby/v2/lobby');
      queue = { id: lobby?.gameConfig?.queueId, gameMode: lobby?.gameConfig?.gameMode };
    }
    if (!active || epoch !== lifecycle) return;
    detectedMode = modeFromQueue(queue);
    detectedQueueId = Number(queue?.id) || 0;
    detectedQueue = queue?.id ? `队列 ${queue.id}` : '等待进入大厅';
  } catch {
    if (!active || epoch !== lifecycle) return;
    detectedMode = '';
    detectedQueueId = 0;
    detectedQueue = '等待客户端登录或大厅就绪';
  } finally {
    modePending = false;
    if (active && epoch === lifecycle) { refreshTiers(); prepareCounterData(); updateStatus(); refreshDraftUi(); }
  }
}

function selectedMode(config = readConfig()) { return config.tierMode === 'auto' ? detectedMode : config.tierMode; }

function refreshTiers(force = false) {
  if (!active || !readConfig().showBadges) return;
  const epoch = lifecycle;
  const mode = selectedMode();
  if (!mode) {
    window.clearTimeout(retryTimer);
    retryTimer = 0;
    lastError = '';
    tierGeneration++;
    tierPending = null;
    counterIndexPending = null;
    tierCache = new Map();
    tierCacheMode = '';
    document.querySelectorAll(`[${BADGE_ATTR}]`).forEach((node) => node.remove());
    restorePositions();
    updateStatus();
    return;
  }
  if (mode === tierRequestMode && (tierPending || (retryTimer && !force))) return;
  window.clearTimeout(retryTimer);
  retryTimer = 0;
  const pending = fetchTierData(mode, force);
  const generation = tierGeneration;
  void pending.then(() => {
    if (!active || epoch !== lifecycle || generation !== tierGeneration || mode !== selectedMode() || !readConfig().showBadges) return;
    failures = 0;
    lastError = '';
    scheduleBadgeInjection();
    updateStatus();
  }, (error) => {
    if (!active || epoch !== lifecycle || generation !== tierGeneration || mode !== selectedMode() || !readConfig().showBadges) return;
    lastError = error?.name === 'AbortError' ? '数据请求超时' : String(error?.message || error);
    failures++;
    updateStatus();
    retryTimer = window.setTimeout(() => { retryTimer = 0; refreshTiers(true); }, Math.min(60000, 2000 * 2 ** Math.min(failures - 1, 5)));
  });
}

function mountPanel() {
  const existing = document.getElementById(ROOT_ID);
  if (existing && existing === mountedRoot) return;
  // Client bootstrap can rewrite body HTML, retaining our markup but dropping listeners.
  existing?.remove();
  const config = readConfig();
  const root = document.createElement('section');
  root.id = ROOT_ID;
  root.innerHTML = `
    <button type="button" class="lga-toggle" title="LOL GameAssistant 视觉设置">✦</button>
    <div class="lga-panel" hidden>
      <strong>LOL GameAssistant · 视觉层</strong>
      <label><input data-key="showBadges" type="checkbox"> 选人 T 级角标</label>
      <label><input data-key="showPlayerStats" type="checkbox"> 选人开黑 / KDA / 胜率</label>
      <label><input data-key="showCounters" type="checkbox"> 英雄克制悬停卡片</label>
      <label>角标模式<select data-key="tierMode"><option value="auto">自动跟随客户端</option><option value="ranked">峡谷 / 排位</option><option value="aram">极地大乱斗</option><option value="arena">斗魂竞技场</option><option value="urf">无限火力</option></select></label>
      <label><input data-key="hideNavigation" type="checkbox"> 隐藏客户端导航菜单</label>
      <label>壁纸图片直链<input data-key="wallpaperUrl" type="url" placeholder="https://…/wallpaper.jpg"></label>
      <button type="button" data-action="local-wallpaper">选择本地图片</button>
      <button type="button" data-action="clear-wallpaper">清除壁纸</button>
      <input class="lga-file" type="file" accept="image/png,image/jpeg,image/webp,image/bmp,image/gif" hidden>
      <small class="lga-wallpaper-source"></small>
      <button type="button" data-action="refresh">刷新数据</button>
      <button type="button" data-action="reset">恢复默认</button>
      <output class="lga-status" aria-live="polite"></output>
      <small>v${VERSION} · 仅修改客户端展示。壁纸启用时收起首页活动宣传页，清空地址恢复。</small>
    </div>`;
  document.body.appendChild(root);
  mountedRoot = root;

  const panel = root.querySelector('.lga-panel');
  root.querySelector('.lga-toggle').setAttribute('aria-expanded', 'false');
  root.querySelector('.lga-toggle').addEventListener('click', (event) => {
    panel.hidden = !panel.hidden;
    event.currentTarget.setAttribute('aria-expanded', String(!panel.hidden));
    updateStatus();
  });
  root.querySelector('[data-action="refresh"]').addEventListener('click', () => { void detectMode(); refreshTiers(true); void refreshPlayerSession(true); applyWallpaper(readConfig().wallpaperUrl, true); });
  root.querySelector('[data-action="reset"]').addEventListener('click', () => { wallpaperSelection++; writeConfig({ ...defaults }); syncPanel(); });
  const fileInput = root.querySelector('.lga-file');
  root.querySelector('[data-action="local-wallpaper"]').addEventListener('click', () => { fileInput.value = ''; fileInput.click(); });
  fileInput.addEventListener('change', () => { if (fileInput.files?.[0]) void selectLocalWallpaper(fileInput.files[0]); });
  root.querySelector('[data-action="clear-wallpaper"]').addEventListener('click', () => {
    wallpaperSelection++;
    const next = readConfig();
    next.wallpaperUrl = next.wallpaperName = '';
    writeConfig(next);
    try { localStorage.removeItem(LOCAL_WALLPAPER_KEY); } catch { /* Clearing the active setting still restores the client. */ }
    syncPanel();
  });
  root.querySelectorAll('[data-key]').forEach((input) => {
    const key = input.dataset.key;
    if (input.type === 'checkbox') input.checked = Boolean(config[key]);
    else input.value = key === 'wallpaperUrl' && config[key] === 'local' ? '' : config[key] || '';
    input.addEventListener('change', () => {
      const next = readConfig();
      const value = input.type === 'checkbox' ? input.checked : input.value.trim();
      if (key === 'wallpaperUrl' && value && isWallpaperPage(value)) {
        input.setCustomValidity('这是照片介绍页，请右键照片复制图片地址（Unsplash 图片直链以 images.unsplash.com 开头）');
        input.reportValidity();
        return;
      }
      if (key === 'wallpaperUrl' && value && !validWallpaper(value)) {
        input.setCustomValidity('请输入 http 或 https 图片地址');
        input.reportValidity();
        return;
      }
      input.setCustomValidity('');
      if (key === 'wallpaperUrl') { wallpaperSelection++; next.wallpaperName = ''; }
      next[key] = value;
      writeConfig(next);
      syncWallpaperSource();
    });
  });
  syncWallpaperSource();
}

function syncPanel() {
  const config = readConfig();
  document.getElementById(ROOT_ID)?.querySelectorAll('[data-key]').forEach((input) => {
    if (input.type === 'checkbox') input.checked = config[input.dataset.key];
    else input.value = input.dataset.key === 'wallpaperUrl' && config.wallpaperUrl === 'local' ? '' : config[input.dataset.key];
    input.setCustomValidity('');
  });
  syncWallpaperSource();
}

function syncWallpaperSource() {
  const output = document.querySelector(`#${ROOT_ID} .lga-wallpaper-source`);
  if (!output) return;
  const config = readConfig();
  output.textContent = config.wallpaperUrl === 'local' ? `本地图片：${config.wallpaperName || '已保存'}（重启后保留）` : '支持图片链接或本地 JPG、PNG、WebP、BMP、GIF（静态）';
}

let wallpaperSelection = 0;
function fileDataUrl(file) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.onerror = () => reject(new Error('无法读取所选图片'));
    reader.readAsDataURL(file);
  });
}

async function selectLocalWallpaper(file) {
  const selection = ++wallpaperSelection;
  const currentLifecycle = lifecycle;
  try {
    if (!/^image\/(png|jpeg|webp|bmp|gif)$/.test(file.type)) throw new Error('请选择 JPG、PNG、WebP、BMP 或 GIF 图片');
    if (file.size > 20 * 1024 * 1024) throw new Error('图片超过 20 MB，请选择较小的图片');
    const image = new Image();
    image.src = await fileDataUrl(file);
    try { await image.decode(); } catch { throw new Error('无法解码图片，请选择有效的图片文件'); }
    const scale = Math.min(1, 2560 / Math.max(image.naturalWidth, image.naturalHeight));
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(image.naturalWidth * scale));
    canvas.height = Math.max(1, Math.round(image.naturalHeight * scale));
    const ctx = canvas.getContext('2d');
    ctx.fillStyle = '#07101b';
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(image, 0, 0, canvas.width, canvas.height);
    let data = canvas.toDataURL('image/jpeg', .85);
    if (data.length > 2 * 1024 * 1024) data = canvas.toDataURL('image/jpeg', .65);
    if (data.length > 2 * 1024 * 1024) throw new Error('图片压缩后仍过大，请选择较小的图片');
    if (!active || currentLifecycle !== lifecycle || selection !== wallpaperSelection) return;
    // Keep image bytes separate so frequent configuration reads remain small.
    try { localStorage.setItem(LOCAL_WALLPAPER_KEY, data); }
    catch { throw new Error('本地图片保存失败：客户端存储空间不足'); }
    const next = readConfig();
    next.wallpaperUrl = 'local';
    next.wallpaperName = file.name;
    writeConfig(next);
    if (readConfig().wallpaperUrl === 'local') applyWallpaper('local', true);
    syncPanel();
  } catch (error) {
    if (!active || currentLifecycle !== lifecycle || selection !== wallpaperSelection) return;
    wallpaperStatus = error.message || '本地图片加载失败';
    updateStatus();
  }
}

function runtimeSnapshot(config = readConfig()) {
  const renderedHint = verifiedOwnership(ownership) && ownership.rendered &&
    Array.from(ownership.badges.values()).some(badge => badge.isConnected) ? ownership.hint : null;
  return {
    managed: Boolean(context?.visualControl), revision: managedConfig?.revision || '',
    wallpaper: wallpaperStatus, configError, enabled: managedConfig?.enabled !== false,
    version: VERSION, active, timestamp: new Date().toISOString(),
    draft: draftState || undefined,
    panelMounted: Boolean(document.getElementById(ROOT_ID)), mode: selectedMode(config), queue: detectedQueue,
    badgesEnabled: config.showBadges,
    skinOwnershipBadges: true,
    skinOwnershipUntil: renderedHint?.until || 0,
    skinOwnershipChampion: renderedHint?.championId || 0,
    targets: document.querySelectorAll(BADGE_TARGET_SELECTOR).length,
    badges: document.querySelectorAll(`[${BADGE_ATTR}]`).length,
    countersEnabled: config.showCounters, counterMounted: Boolean(counterRoot?.isConnected),
    playerTargets: document.querySelectorAll(PLAYER_TARGETS).length,
    playerPanels: document.querySelectorAll(`[${PLAYER_ATTR}]`).length, playerError,
    entries: tierCache.size, updatedAt: tierUpdatedAt ? new Date(tierUpdatedAt).toISOString() : null,
    error: lastError || storageError,
    skinIntent, unlock: unlockLastResult, unlockEnabled: config.unlockLockedSkins, hookState,
  };
}

function updateStatus() {
  const output = document.querySelector(`#${ROOT_ID} .lga-status`);
  if (!output) return;
  const config = readConfig();
  const state = runtimeSnapshot(config);
  const text = [
    `插件已加载 · ${MODE_NAMES[state.mode] || state.queue || '等待模式识别'}`,
    state.badgesEnabled ? `数据 ${state.entries} 位英雄 · 找到 ${state.targets} 个头像 · 显示 ${state.badges} 个角标` : '角标已关闭',
    state.updatedAt ? `数据更新 ${new Date(state.updatedAt).toLocaleTimeString()}` : '',
    state.error ? `${state.error}（自动重试中，可手动刷新）` : '',
    config.showPlayerStats ? `选人信息 ${state.playerPanels} 人${state.playerError ? ` · ${state.playerError}` : ''}` : '选人信息已关闭',
    state.wallpaper,
    heartbeatError,
  ].filter(Boolean).join('\n');
  if (output.textContent !== text) output.textContent = text;
  return state;
}

// Managed Loader uses the bridge as its primary channel. Some builds expose
// a synchronous file mirror, others return a promise that can reject later.
async function mirrorRuntime(fs, json) {
  try { await fs.write('runtime.json', json); } catch { /* optional mirror */ }
}

function reportRuntime(state) {
  if (!context?.visualControl && !context?.fs?.write) { heartbeatError = '当前 Loader 未提供状态回传接口，请在客户端确认插件显示'; return; }
  let json;
  try { json = JSON.stringify(state ?? runtimeSnapshot()); }
  catch { heartbeatError = '状态回传失败'; return; }
  if (context?.visualControl) {
    if (context.fs?.write) void mirrorRuntime(context.fs, json);
    try { heartbeatError = context.visualControl.reportStatus(json) ? '' : '状态回传失败'; }
    catch { heartbeatError = '状态回传失败'; }
    return;
  }
  runtimeWrite = runtimeWrite.then(async () => {
    try {
      const ok = await context.fs.write('runtime.json', json);
      heartbeatError = ok ? '' : '无法写入运行状态，请检查插件目录权限';
    } catch { heartbeatError = '无法写入运行状态，请检查插件目录权限'; }
  });
  return runtimeWrite;
}

function applyVisuals() {
  const config = readConfig();
  document.body?.classList.toggle('lga-hide-navigation', config.hideNavigation);
  document.body?.classList.toggle('lga-counters', config.showCounters);
  document.body?.classList.toggle('lga-skin-unlock', config.unlockLockedSkins);
  ensureStyle();
  prepareCounterData();
  suppressNativeChampionPreview();
  if (!config.showCounters) closeCounter();
  applyWallpaper(config.wallpaperUrl);
  if (!config.showPlayerStats) clearInlineStats();
  if (config.showPlayerStats || draftState) { void refreshPlayerSession(); schedulePlayerInjection(); }
  else playerSession = null;
  window.clearTimeout(retryTimer);
  retryTimer = 0;
  if (config.showBadges) refreshTiers();
  else {
    tierGeneration++;
    tierPending = null;
    document.querySelectorAll(`[${BADGE_ATTR}]`).forEach((node) => node.remove());
    restorePositions();
  }
  updateStatus();
}

function ensureStyle() {
  let style = document.getElementById(STYLE_ID);
  if (!style) {
    style = document.createElement('style');
    style.id = STYLE_ID;
    document.head.appendChild(style);
  }
  style.textContent = `
    body.lga-counters .champion-preview { display: none !important; }
    #${DRAFT_BUTTON} {
      display: inline-flex; align-items: center; justify-content: center; flex: 0 0 auto; align-self: center;
      height: 28px; padding: 0 8px; margin-right: 6px; box-sizing: border-box; white-space: nowrap;
      border: 1px solid #b39860; border-radius: 2px; color: #f3dfaa; cursor: pointer;
      background: linear-gradient(#143746, #0a1d2b); font: 600 12px/1 "Microsoft YaHei UI", sans-serif;
    }
    #${DRAFT_BUTTON}::before { content: ''; margin-right: 6px; width: 5px; height: 5px; border: 1px solid currentColor; transform: rotate(45deg); }
    #${DRAFT_BUTTON}:hover:enabled, #${DRAFT_BUTTON}:focus-visible { color: #fff0cc; border-color: #ecc880; background: #17465a; }
    #${DRAFT_BUTTON}:disabled { border-color: #536069; color: #98a5ac; background: #11222c; cursor: default; }
    [${BENCH_MARK}] {
      position: absolute; inset: 0; display: flex; align-items: flex-end; justify-content: flex-end;
      pointer-events: none; box-sizing: border-box; z-index: 6; padding: 0 3px 1px; border-radius: inherit;
      font: 700 11px/1.4 "Segoe UI", sans-serif; color: #ffe6a3; text-shadow: 0 1px 2px #000, 0 0 4px #000;
    }
    [${BENCH_MARK}]:not([data-lga-bench-priority="0"]) { box-shadow: inset 0 0 0 2px #d9b664, 0 0 7px #e4b34666; }
    [${BENCH_MARK}][data-waiting="true"] { opacity: .6; }
    @media (prefers-reduced-motion: no-preference) {
      [${BENCH_MARK}][data-ready] { animation: lga-bench-ready 1.2s ease-out; }
      @keyframes lga-bench-ready { 0%, 40% { box-shadow: inset 0 0 0 2px #75f7d4, 0 0 9px #4de5d7aa; } }
    }
    body.lga-wallpaper { isolation: isolate; background: #07101b !important; }
    #${WALLPAPER_ID} { position: fixed; inset: 0; z-index: -1; pointer-events: none; background-position: center; background-size: cover; background-repeat: no-repeat; }
    body.lga-wallpaper #rcp-fe-viewport-root,
    body.lga-wallpaper .rcp-fe-viewport-main,
    body.lga-wallpaper .activity-center,
    body.lga-wallpaper #activity-center,
    body.lga-wallpaper .activity-center-application { background: transparent !important; }
    /* Home promotions are cross-origin iframes: their own opaque page cannot be themed.
       Only the home activity frame is hidden; other routes and modal frames stay intact. */
    body.lga-wallpaper #activity-center .managed-iframe,
    body.lga-wallpaper #activity-center .managed-iframe-wrapper,
    body.lga-wallpaper .activity-center__contents .managed-iframe-wrapper,
    body.lga-wallpaper .activity-center .managed-iframe,
    body.lga-wallpaper .activity-center .managed-iframe-wrapper,
    body.lga-wallpaper .activity-center-contents .managed-iframe-wrapper,
    body.lga-wallpaper .activity-center-contents iframe.ember-league-client-viewport { visibility: hidden !important; pointer-events: none !important; }
    body.lga-hide-navigation .navigation-bar,
    body.lga-hide-navigation lol-uikit-navigation-bar,
    body.lga-hide-navigation .rcp-fe-lol-navigation { display: none !important; }
    #${ROOT_ID} { position: fixed; right: 18px; bottom: 18px; z-index: 2147483647; color: #eaf6ff; font: 12px/1.4 Arial, sans-serif; }
    #${ROOT_ID} .lga-toggle { width: 34px; height: 34px; border: 1px solid #64c8ff; border-radius: 50%; color: #fff; background: #102d4d; cursor: pointer; box-shadow: 0 4px 16px #0008; }
    #${ROOT_ID} .lga-panel { position: absolute; right: 0; bottom: 42px; width: 260px; padding: 12px; border: 1px solid #3e8fbb; border-radius: 8px; background: #0a1b2de8; box-shadow: 0 8px 28px #000b; }
    #${ROOT_ID} .lga-panel label { display: block; margin-top: 8px; }
    #${ROOT_ID} .lga-panel input[type="url"] { display: block; box-sizing: border-box; width: 100%; margin-top: 4px; padding: 5px; color: #eaf6ff; background: #10263c; border: 1px solid #397da4; }
    #${ROOT_ID} .lga-panel small { display: block; margin-top: 9px; color: #a9bfd0; }
    #${ROOT_ID} .lga-panel[hidden] { display: none !important; }
    #${ROOT_ID} .lga-file { display: none !important; }
    #${ROOT_ID} .lga-panel button { margin: 10px 6px 0 0; padding: 5px 8px; background: #163c58; color: #eaf6ff; border: 1px solid #397da4; border-radius: 4px; cursor: pointer; }
    #${ROOT_ID} .lga-status { display: block; margin-top: 10px; color: #a9d5ec; white-space: pre-line; overflow-wrap: anywhere; }
    #lol-game-assistant-counters { position: fixed; z-index: 2147483646; width: 310px; max-height: min(620px, calc(100vh - 16px)); overflow: auto; box-sizing: border-box; padding: 12px; background: #091724f5; border: 1px solid #7b6942; border-radius: 4px; color: #dce9f7; font: 12px/1.4 Arial,sans-serif; box-shadow: 0 4px 18px #0009; }
    #lol-game-assistant-counters header { display: flex; align-items: center; gap: 8px; padding: 0; background: transparent; }
    #lol-game-assistant-counters strong { flex: 1; color: #f0e6d2; }
    #lol-game-assistant-counters button, #lol-game-assistant-counters select { background: #123046; border: 1px solid #456074; color: #e5d39c; border-radius: 3px; padding: 3px 6px; cursor: pointer; font: inherit; }
    #lol-game-assistant-counters button:disabled { opacity: .45; cursor: default; }
    #lol-game-assistant-counters h4 { font-size: 12px; margin: 10px 0 4px; color: #e5c77b; }
    #lol-game-assistant-counters .lga-counter-row { display: flex; align-items: center; gap: 6px; margin: 4px 0; }
    #lol-game-assistant-counters .lga-counter-row img { width: 25px; height: 25px; }
    #lol-game-assistant-counters .lga-counter-name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    #lol-game-assistant-counters .lga-counter-rate { font-variant-numeric: tabular-nums; color: #a9d5ec; }
    #lol-game-assistant-counters .lga-counter-note { color: #a9bfd0; margin-top: 7px; font-size: 11px; }
    #lol-game-assistant-counters [role="status"] { min-height: 17px; margin-top: 5px; overflow-wrap: anywhere; }
    [${PLAYER_ATTR}] { position: absolute; left: calc(100% + 10px); top: calc(100% - 18px); z-index: 2; box-sizing: border-box; width: 110px; padding: 0; border: 0; background: transparent; color: #dce9f7; font: 10px/1 Arial,sans-serif; white-space: nowrap; pointer-events: none; text-shadow: 0 1px 2px #000; }
    [${PLAYER_ATTR}][data-side="enemy"] { left: auto; right: calc(100% + 10px); text-align: right; }
    [${PLAYER_ATTR}] > div { overflow: hidden; text-overflow: ellipsis; }
    [${PLAYER_ATTR}] .lga-party { color: #e5c77b; }
    [${PLAYER_ATTR}] .lga-party[data-group="1"] { color: #72ddcf; }
    [${PLAYER_ATTR}] .lga-party[data-group="2"] { color: #d1a1ff; }
    [${BADGE_ATTR}] { position: absolute; z-index: 8; padding: 1px 2px; border: 0; color: #ffd56a; background: transparent; font: 700 10px/1 Arial; pointer-events: none; filter: drop-shadow(0 1px 2px rgba(0,0,0,.95)); }
    #${NOTICE_ID} { position: fixed; right: 18px; top: 18px; z-index: 2147483647; min-width: 236px; max-width: 340px; padding: 14px 16px; border: 1px solid #c9a227; border-radius: 10px; background: linear-gradient(160deg, rgba(10,22,34,.96), rgba(6,16,26,.96)); color: #f0e6d2; box-shadow: 0 10px 30px rgba(0,0,0,.55); font: 12px/1.5 "Microsoft YaHei", "Segoe UI", sans-serif; cursor: pointer; transition: opacity .5s ease, transform .5s ease; }
    #${NOTICE_ID}.lga-loaded-fade { opacity: 0; transform: translateY(-6px); }
    #${NOTICE_ID} .lga-loaded-title { margin-bottom: 8px; font-size: 13px; font-weight: 600; color: #e5c77b; }
    #${NOTICE_ID} .lga-loaded-list { margin: 0; padding-left: 16px; color: #cfe3f2; }
    #${NOTICE_ID} .lga-loaded-list li { margin: 2px 0; }
    #${NOTICE_ID} .lga-loaded-tip { margin-top: 10px; color: #8fa7ba; font-size: 11px; }
    /* 选人页解锁：未购买皮肤的锁标与暗罩在视觉上去掉，皮肤按钮改成直接选用。 */
    body.lga-skin-unlock .skin-selection-carousel .skin-selection-item.disabled:after { content: none !important; background: none !important; }
    body.lga-skin-unlock .skin-selection-carousel .skin-selection-item.disabled .skin-selection-thumbnail:after { opacity: 0 !important; }
    body.lga-skin-unlock .skin-selection-carousel .skin-selection-item.disabled { background: #1e2328 !important; }
    #${UNLOCK_TOAST_ID} { position: fixed; left: 50%; bottom: 170px; transform: translateX(-50%); z-index: 2147483647; padding: 6px 14px; border: 1px solid #3e8fbb; border-radius: 4px; background: #0a1b2de8; color: #eaf6ff; font: 12px/1.4 "Microsoft YaHei", Arial, sans-serif; pointer-events: none; box-shadow: 0 4px 14px #0009; }
    #${UNLOCK_TOAST_ID}[data-error="1"] { border-color: #b84a4a; color: #ffd7d7; }
  `;
}

/** Startup notice: list what the plugin actually enabled for this launch. */
function showLoadedNotice() {
  if (!active || !document.body) return null;
  try {
    if (window.sessionStorage.getItem(NOTICE_SEEN_KEY)) return null;
    window.sessionStorage.setItem(NOTICE_SEEN_KEY, '1');
  } catch { /* storage can be unavailable; still show once per load */ }
  if (document.getElementById(NOTICE_ID)) return null;
  const config = readConfig();
  const features = ['选人页皮肤解锁（皮肤 + 炫彩）', '皮肤选择上报（助手预挂载）'];
  if (config.showBadges) features.push('段位徽章');
  if (config.showPlayerStats) features.push('队友 KDA / 胜率');
  if (config.showCounters) features.push('英雄计数面板');
  if (config.hideNavigation) features.push('隐藏导航栏');
  if (config.wallpaperUrl) features.push('自定义壁纸');
  const node = document.createElement('div');
  node.id = NOTICE_ID;
  const title = document.createElement('div');
  title.className = 'lga-loaded-title';
  title.textContent = `sc助手视觉组件 v${VERSION} 已加载`;
  const list = document.createElement('ul');
  list.className = 'lga-loaded-list';
  for (const feature of features) {
    const item = document.createElement('li');
    item.textContent = feature;
    list.appendChild(item);
  }
  const tip = document.createElement('div');
  tip.className = 'lga-loaded-tip';
  tip.textContent = '点击关闭 · 每次启动提示一次';
  node.append(title, list, tip);
  node.addEventListener('click', () => node.remove());
  document.body.appendChild(node);
  window.setTimeout(() => {
    node.classList.add('lga-loaded-fade');
    window.setTimeout(() => node.remove(), 600);
  }, 9000);
  return node;
}

let badgeTimer = 0;
function scheduleBadgeInjection() {
  if (!active || badgeTimer) return;
  badgeTimer = window.setTimeout(() => { badgeTimer = 0; injectTierBadges(); }, 180);
}

/**
 * 直接挂到英雄选择缩略图和队伍英雄头像上。只读 DOM 中客户端已有的英雄 ID，
 * 不读游戏内存、不篡改任何 LCU 请求；数据来自 OP.GG 的公开统计接口。
 */
function injectTierBadges() {
  if (!active || !readConfig().showBadges) return;
  // Disconnect during our own DOM writes: observing inserted badges would loop forever.
  observer?.disconnect();
  try {
  document.querySelectorAll(BADGE_TARGET_SELECTOR).forEach((host) => {
    if (!(host instanceof HTMLElement)) return;
    const target = BADGE_TARGETS.find((item) => host.matches(item.selector));
    if (!target) return;
    const championId = resolveChampionId(host);
    const tier = tierCache.get(championId);
    const existing = host.querySelector(`:scope > [${BADGE_ATTR}]`);
    if (!tier) {
      existing?.remove();
      restorePosition(host);
      return;
    }
    if (existing?.textContent === tier) return;
    existing?.remove();
    ensurePositionContext(host);
    const badge = document.createElement('span');
    badge.setAttribute(BADGE_ATTR, 'true');
    badge.textContent = tier;
    badge.title = `OP.GG ${readConfig().tierMode} ${tier}（公开统计，可能有缓存）`;
    badge.style.left = `${target.left}px`;
    if (target.top !== undefined) badge.style.top = `${target.top}px`;
    if (target.bottom !== undefined) badge.style.bottom = `${target.bottom}px`;
    host.appendChild(badge);
  });
  updateStatus();
  } finally { if (active) observeDom(); }
}

function resolveChampionId(target) {
  const candidates = [
    target,
    target.parentElement,
    target.closest('.champion-card-component'),
    target.closest('.bench-champion'),
    target.closest('.champion-grid-champion'),
    target.closest('.grid-champion'),
    target.closest('[data-champion-id]'),
    target.closest('[data-champion-id-value]'),
    target.closest('[data-champion-id-string]'),
  ].filter(Boolean);

  const gridId = target.closest('.grid-champion')?.getAttribute('data-id');
  if (gridId && /^\d+$/.test(gridId)) return Number(gridId);
  for (const element of candidates) {
    for (const attribute of ['data-champion-id', 'data-champion-id-value', 'data-champion-id-string', 'champion-id']) {
      const value = element.getAttribute(attribute);
      if (value && /^\d+$/.test(value)) return Number(value);
    }
  }
  for (const element of candidates) {
    const image = element.querySelector('img[src*="champion-icons"]');
    const source = image?.getAttribute('src') || element.outerHTML || '';
    const match = source.match(/champion-icons\/(\d+)\.png/i);
    if (match) return Number(match[1]);
    const styled = element.querySelector('[style*="champion-icons"]');
    const background = `${element.style?.backgroundImage || ''} ${styled?.style?.backgroundImage || ''}`;
    const backgroundMatch = background.match(/champion-icons\/(\d+)\.png/i);
    if (backgroundMatch) return Number(backgroundMatch[1]);
  }
  return 0;
}

function ensurePositionContext(element) {
  if (getComputedStyle(element).position !== 'static') return;
  element.setAttribute(POSITION_ATTR, element.style.position);
  element.style.position = 'relative';
}

function restorePosition(element) {
  if (element.querySelector(`[${BADGE_ATTR}], [${PLAYER_ATTR}], [${BENCH_MARK}]`)) return;
  if (!element.hasAttribute(POSITION_ATTR)) return;
  if (element.style.position === 'relative') element.style.position = element.getAttribute(POSITION_ATTR);
  element.removeAttribute(POSITION_ATTR);
}

function restorePositions() { document.querySelectorAll(`[${POSITION_ATTR}]`).forEach(restorePosition); }

async function fetchTierData(mode, force = false) {
  const normalized = ['ranked', 'aram', 'arena', 'urf'].includes(mode) ? mode : 'ranked';
  if (tierRequestMode === normalized && tierPending) return tierPending;
  const generation = ++tierGeneration;
  tierRequestMode = normalized;
  tierPending = null;
  // Returning to ranked after another mode must not reuse a superseded request.
  if (normalized !== 'ranked') counterIndexPending = null;
  if (!force && tierCacheMode === normalized && Date.now() - tierUpdatedAt < CACHE_TTL) return;
  if (tierCacheMode !== normalized) {
    tierCache = new Map();
    tierCacheMode = '';
    document.querySelectorAll(`[${BADGE_ATTR}]`).forEach((node) => node.remove());
  }
  const request = (async () => {
    let champions;
    if (normalized === 'ranked') {
      champions = (await loadCounterIndex(force)).values();
    } else {
      const tier = normalized === 'arena' ? 'all' : 'gold_plus';
      const payload = await fetchJson(`https://lol-api-champion.op.gg/api/global/champions/${normalized}?tier=${tier}`);
      if (!Array.isArray(payload?.data)) throw new Error('OP.GG 数据格式不兼容');
      champions = payload.data;
    }
    if (generation !== tierGeneration) return;
    const next = new Map();
    for (const champion of champions) {
      const stats = normalized === 'ranked'
        ? [...(champion.positions || [])].filter((position) => Number.isFinite(position.stats?.tier_data?.tier)).sort((a, b) => a.stats.tier_data.tier - b.stats.tier_data.tier)[0]?.stats
        : champion.average_stats;
      const value = stats?.tier_data?.tier ?? stats?.tier;
      if (champion?.id > 0 && value !== null && value !== undefined && value !== '' && Number.isFinite(Number(value)) && Number(value) >= 0 && Number(value) <= 5) {
        next.set(Number(champion.id), Number(value) === 0 ? 'OP' : `T${Number(value)}`);
      }
    }
    tierCache = next;
    tierCacheMode = normalized;
    tierUpdatedAt = normalized === 'ranked' ? counterIndexAt : Date.now();
    document.querySelectorAll(`[${BADGE_ATTR}]`).forEach((node) => node.remove());
  })();
  tierPending = request;
  try { await request; }
  finally { if (generation === tierGeneration) tierPending = null; }
}

// Player information belongs to roster portraits, never to the champion picker grid.
const PLAYER_ATTR = 'data-lol-game-assistant-player-stats';
const PLAYER_TARGETS = '.champion-icon-container';
let playerSession = null;
let playerPoll = 0;
let playerTimer = 0;
let playerPending = null;
let playerError = '';
const playerHistory = new Map();

function startPlayerStats() {
  if (context?.socket?.observe) {
    try {
      subscriptions.push(context.socket.observe('/lol-champ-select/v1/session', event => {
        // 换英雄/换选人局时车盘内容会变，立即作废旧缓存并由下一轮扫描重取。
        carouselCache = { at: 0, list: null };
        if (event?.eventType === 'Delete') { clearPlayerStats(); return; }
        void prefetchCarousel(window);
        void refreshPlayerSession();
      }));
    } catch { /* Polling is available on older loaders. */ }
  }
  playerPoll = window.setInterval(() => { void refreshPlayerSession(); }, 3000);
  void refreshPlayerSession();
}

function clearInlineStats() {
  playerHistory.clear();
  document.querySelectorAll(`[${PLAYER_ATTR}]`).forEach(node => node.remove());
  restorePositions();
}

function clearPlayerStats() {
  playerPending = playerSession = null;
  clearInlineStats();
  refreshDraftUi();
}

function stopPlayerStats() {
  window.clearInterval(playerPoll);
  window.clearTimeout(playerTimer);
  playerPoll = playerTimer = 0;
  clearPlayerStats();
}

async function refreshPlayerSession(force = false) {
  if (!active || (!readConfig().showPlayerStats && !draftState) || playerPending) return;
  const request = playerPending = {};
  const epoch = lifecycle;
  try {
    const session = await fetchJson('/lol-champ-select/v1/session');
    if (!active || epoch !== lifecycle || request !== playerPending || (!readConfig().showPlayerStats && !draftState)) return;
    if (!Array.isArray(session?.myTeam)) { clearPlayerStats(); return; }
    playerSession = session;
    playerError = '';
    refreshDraftUi();
    // 悬停只需我方席位。关闭行内数据时不再为它单独读取战绩。
    if (!readConfig().showPlayerStats) return;
    const members = [...session.myTeam, ...(session.theirTeam || [])];
    const identities = new Set(members.map(member => member.puuid).filter(validPlayerId));
    for (const key of playerHistory.keys()) if (!identities.has(key)) playerHistory.delete(key);
    if (force) playerHistory.clear();
    schedulePlayerInjection();
    // Bound concurrency; champion/intent changes reuse history for the same player.
    const queue = [...identities].filter(id => !playerHistory.has(id) || playerHistory.get(id).retryAt <= Date.now());
    const pending = new Map(queue.map(puuid => [puuid, { loading: true }]));
    for (const [puuid, entry] of pending) playerHistory.set(puuid, entry);
    void Promise.all(Array.from({ length: Math.min(3, queue.length) }, async () => {
      while (queue.length && active && epoch === lifecycle) {
        const puuid = queue.shift();
        const entry = pending.get(puuid);
        if (playerHistory.get(puuid) !== entry) continue;
        try {
          const payload = await fetchJson(`/lol-match-history/v1/products/lol/${encodeURIComponent(puuid)}/matches?begIndex=0&endIndex=19`);
          if (!Array.isArray(payload?.games?.games)) throw new Error('战绩格式不兼容');
          if (active && epoch === lifecycle && playerHistory.get(puuid) === entry) playerHistory.set(puuid, { games: payload.games.games });
        } catch {
          if (active && epoch === lifecycle && playerHistory.get(puuid) === entry) playerHistory.set(puuid, { error: true, retryAt: Date.now() + 15000 });
        }
        schedulePlayerInjection();
      }
    }));
  } catch (error) {
    if (active && epoch === lifecycle && request === playerPending) {
      clearPlayerStats();
      playerError = '等待选人会话';
    }
  } finally { if (request === playerPending) playerPending = null; }
}

function validPlayerId(value) {
  return typeof value === 'string' && value.trim() !== '' && value !== '0' && !/^0{8}-0{4}-0{4}-0{4}-0{12}$/i.test(value);
}

function playerSummary(games, puuid, mode) {
  const valid = [];
  const seen = new Set();
  for (const game of games || []) {
    if (game.gameId && seen.has(game.gameId)) continue;
    if (game.gameId) seen.add(game.gameId);
    if (game.gameType === 'CUSTOM_GAME' || game.gameDuration < 300) continue;
    const identity = game.participantIdentities?.find(item => item.player?.puuid === puuid);
    const participant = identity
      ? game.participants?.find(item => item.participantId === identity.participantId)
      : game.participants?.length === 1 ? game.participants[0] : null;
    const stats = participant?.stats;
    if (!stats || !['kills', 'deaths', 'assists'].every(key => typeof stats[key] === 'number' && Number.isFinite(stats[key]) && stats[key] >= 0) || typeof stats.win !== 'boolean' || stats.gameEndedInEarlySurrender === true) continue;
    valid.push({ stats, mode: modeFromQueue({ id: game.queueId, gameMode: game.gameMode }) });
  }
  const sameMode = mode ? valid.filter(item => item.mode === mode) : [];
  const sample = sameMode.length ? sameMode : valid;
  if (!sample.length) return null;
  const totals = sample.reduce((sum, { stats }) => ({ kills: sum.kills + stats.kills, deaths: sum.deaths + stats.deaths, assists: sum.assists + stats.assists, wins: sum.wins + Number(stats.win) }), { kills: 0, deaths: 0, assists: 0, wins: 0 });
  return { kda: ((totals.kills + totals.assists) / Math.max(1, totals.deaths)).toFixed(2), rate: Math.round(100 * totals.wins / sample.length), count: sample.length, scope: sameMode.length ? '同模式' : '全模式' };
}

// Managed cards consume the exact assessment sent to chat, including SGP-enriched
// history, queue filtering, fallback scope and the chat formatter's truncation.
function managedPlayerSummary(puuid) {
  const snapshot = managedConfig?.playerStatistics;
  if (!snapshot || !Number.isFinite(snapshot.timestamp) || Date.now() - snapshot.timestamp > 600000 || snapshot.timestamp > Date.now() + 5000) return null;
  if (snapshot.queueId > 0 && detectedQueueId > 0 && snapshot.queueId !== detectedQueueId) return null;
  const allies = [...new Set((playerSession?.myTeam || []).map(member => member.puuid).filter(validPlayerId))].sort();
  if (!allies.length || !Array.isArray(snapshot.allies) || JSON.stringify([...snapshot.allies].sort()) !== JSON.stringify(allies)) return null;
  const value = Object.hasOwn(snapshot.players || {}, puuid) ? snapshot.players[puuid] : null;
  if (!value || typeof value.kda !== 'string' || typeof value.winRate !== 'string') return null;
  return { kda: value.kda, rateText: value.winRate, count: value.count, scope: value.scope, detail: value.detail };
}

function playerPartyId(member) {
  const value = String(member.partyId || '').trim();
  return validPlayerId(value) ? value : '';
}

function partyLabels(team) {
  const labels = new Map();
  const groups = [...new Set(team.map(playerPartyId).filter(Boolean))].sort();
  let index = 0;
  for (const id of groups) {
    const members = team.filter(member => playerPartyId(member) === id);
    if (members.length < 2) continue;
    index++;
    for (const member of members) labels.set(member, { text: `开黑${index} · ${members.length}人`, group: String(index), detail: '本局相同房间标识' });
  }
  // LCU history summaries often contain just their owner's participant. Merge them
  // by game ID and team ID, rather than requiring a complete ten-player match.
  const games = new Map();
  const identities = new Set(team.map(member => member.puuid).filter(validPlayerId));
  for (const puuid of identities) {
    for (const game of (playerHistory.get(puuid)?.games || []).slice(0, 20)) {
      if (!(Number(game.gameId) > 0) || String(game.gameId) === String(playerSession?.gameId) || game.gameType !== 'MATCHED_GAME' || !(game.gameDuration >= 300)) continue;
      const key = `${game.platformId || ''}:${game.gameId}`;
      let players = games.get(key);
      if (!players) games.set(key, players = new Map());
      for (const identity of game.participantIdentities || []) {
        const id = identity.player?.puuid;
        if (!identities.has(id)) continue;
        const participant = game.participants?.find(item => item.participantId === identity.participantId);
        const side = Number(participant?.teamId);
        if (![100, 200].includes(side) || participant?.stats?.gameEndedInEarlySurrender === true) continue;
        // Conflicting summaries are not evidence of being on the same team.
        players.set(id, players.has(id) && players.get(id) !== side ? 0 : side);
      }
    }
  }
  let remaining = team.filter(member => !labels.has(member) && validPlayerId(member.puuid))
    .filter((member, i, all) => all.findIndex(other => other.puuid === member.puuid) === i)
    .sort((a, b) => a.puuid.localeCompare(b.puuid));
  if (remaining.length > 10) return labels;
  while (remaining.length >= 2) {
    let best = null;
    for (let mask = 1; mask < (1 << remaining.length); mask++) {
      const members = remaining.filter((_, i) => mask & (1 << i));
      if (members.length < 2 || (best && members.length <= best.members.length)) continue;
      if (new Set(members.map(playerPartyId).filter(Boolean)).size > 1) continue;
      const count = [...games.values()].filter(players => {
        const side = players.get(members[0].puuid);
        return side > 0 && members.every(member => players.get(member.puuid) === side);
      }).length;
      // Require the entire group to share two matches; a chain of pairs is not a trio.
      if (count >= 2) best = { members, count };
    }
    if (!best) break;
    index++;
    for (const member of best.members) labels.set(member, { text: `疑似开黑${index} · ${best.members.length}人`, group: String(index), detail: `近期20场内整组共同同队${best.count}场，不能确认本局预组队` });
    remaining = remaining.filter(member => !labels.has(member));
  }
  return labels;
}

function resolvePlayer(host) {
  if (!playerSession) return null;
  const all = [playerSession.myTeam, playerSession.theirTeam || []].flat();
  // Prefer explicit identity on the portrait or its player row. Never map by DOM index.
  let row = host;
  for (let depth = 0; row && depth < 4; depth++, row = row.parentElement) {
    if (depth && row.querySelectorAll(PLAYER_TARGETS).length > 1) break;
    for (const [attributes, field] of [[['data-cell-id', 'cell-id'], 'cellId'], [['data-puuid', 'puuid'], 'puuid'], [['data-summoner-id'], 'summonerId']]) {
      for (const attribute of attributes) {
        const value = row.getAttribute(attribute);
        if (value === null || (field !== 'cellId' && (!value || value === '0'))) continue;
        const matches = all.filter(member => String(member[field]) === value);
        return matches.length === 1 ? matches[0] : null;
      }
    }
  }
  // A unique selected champion is a safe fallback when the client exposes no row ID.
  const championId = resolveChampionId(host);
  const matches = all.filter(member => championId > 0 && Number(member.championId || member.championPickIntent) === championId);
  return matches.length === 1 ? matches[0] : null;
}

function schedulePlayerInjection() {
  if (!active || playerTimer) return;
  playerTimer = window.setTimeout(() => { playerTimer = 0; injectPlayerStats(); refreshDraftUi(); }, 180);
}

function injectPlayerStats() {
  if (!active || !readConfig().showPlayerStats) return;
  observer?.disconnect();
  try {
    const allyParties = partyLabels(playerSession?.myTeam || []);
    const enemyParties = partyLabels(playerSession?.theirTeam || []);
    document.querySelectorAll(PLAYER_TARGETS).forEach(host => {
      const member = resolvePlayer(host);
      let panel = host.querySelector(`:scope > [${PLAYER_ATTR}]`);
      if (!member) { panel?.remove(); restorePosition(host); return; }
      const ally = playerSession.myTeam.includes(member);
      const party = (ally ? allyParties : enemyParties).get(member) || { text: '' };
      const history = playerHistory.get(member.puuid);
      const managed = Boolean(context?.visualControl);
      const summary = managed ? managedPlayerSummary(member.puuid) : history?.games ? playerSummary(history.games, member.puuid, detectedMode) : null;
      const statsLine = summary ? `KDA ${summary.kda} · 胜率 ${summary.rateText ?? `${summary.rate}%`}` : 'KDA — · 胜率 —';
      const lines = [party.text, statsLine, summary ? `${managed ? '与聊天评估一致 · 最近50场有效记录' : '近20场内'} · ${summary.scope} ${summary.count}场` : !validPlayerId(member.puuid) ? '身份未公开' : managed ? '等待助手战绩评估' : history?.error ? '战绩暂不可用' : history?.games ? '暂无有效战绩' : '战绩加载中'].filter(Boolean);
      if (!panel) {
        ensurePositionContext(host);
        panel = document.createElement('span');
        panel.setAttribute(PLAYER_ATTR, 'true');
        host.appendChild(panel);
      }
      panel.dataset.side = ally ? 'ally' : 'enemy';
      // Use the native name's bottom edge; client UI scaling must not change offsets.
      const name = host.closest('.summoner-object')?.querySelector('.player-details .summoner-name');
      const portraitBox = host.getBoundingClientRect();
      const nameBox = name?.getBoundingClientRect();
      const scale = host.offsetHeight ? portraitBox.height / host.offsetHeight : 0;
      panel.style.top = nameBox?.height && scale > 0
        ? `${(nameBox.bottom - portraitBox.top) / scale + 1}px` : '';

      const title = `${lines.join('；')}。${managed ? summary?.detail || '统计结果由 sc助手统一计算，与聊天评估共用。' : 'KDA=(击杀+助攻)/死亡；仅统计返回的最近20场中时长至少5分钟的有效非自定义对局。'}${party.detail || '未识别到开黑分组'}。`;
      if (panel.title !== title) {
        panel.title = title;
        panel.replaceChildren(...[...(party.text ? [party.text] : []), statsLine].map((line, index) => {
          const node = document.createElement('div');
          node.textContent = line;
          if (party.text && index === 0) { node.className = 'lga-party'; node.dataset.group = party.group || ''; }
          return node;
        }));
      }
    });
    updateStatus();
  } finally { if (active) observeDom(); }
}

// 桌面端只在本次选人期间签发短期配置。状态只包含入口可用性与用户操作，
// 不传身份或战绩；在心跳中保留最近的操作序号，避免快速重绘覆盖点击。
const DRAFT_PORTRAITS = '.champion-icon-container, .jade-summoner-object__champion-icon';
const DRAFT_RUNE_ANCHORS = [
  '.rune-recommender-button-component', '.rune-recommender-button', '.edit-perks-button',
  '.loadout-edit-controls-row .framed-icon-button', '.perks-dropdowns', '.perks-page-dropdown-container',
  '.jade-rune-dropdown-container',
];
const DRAFT_BUTTON = 'lga-draft-build';
const BENCH_MARK = 'data-lga-bench-priority';
const BENCH_BLOCKED = '.on-cooldown1,.on-cooldown2,.on-cooldown3,.waiting-on-finalization,.locked-out,.disabled,[disabled],[aria-disabled="true"]';
let draftOptions = null;
let draftState = null;
let draftPulse = 0, draftExpiry = 0;
let draftHost = null, draftWait = 0, draftGraceUntil = 0;

function syncDraftConfig() {
  const hint = managedConfig?.draft;
  const now = Date.now();
  if (!active || managedConfig?.enabled === false || !/^[a-f0-9]{32}$/.test(hint?.session) ||
      !Number.isSafeInteger(hint.until) || hint.until <= now || hint.until > now + 25000) {
    stopDraft();
    return;
  }
  if (draftState?.session !== hint.session) {
    stopDraft();
    draftState = { session: hint.session, runeReady: false, hoverReady: false, benchExpected: false, benchReady: false,
      hoverCellId: null, hoverSeq: 0, buildSeq: 0, buildAt: 0 };
    document.addEventListener('mouseover', onDraftOver, true);
    document.addEventListener('mouseout', onDraftOut, true);
    document.addEventListener('visibilitychange', cancelDraftHover);
    window.addEventListener('blur', cancelDraftHover);
    draftPulse = window.setInterval(() => refreshDraftUi(true), 2000);
    // 旧选人局中的异步读取不能把原来的英雄、队伍带入新会话。
    playerPending = playerSession = null;
    void refreshPlayerSession();
  }
  draftOptions = hint;
  window.clearTimeout(draftExpiry);
  draftExpiry = window.setTimeout(stopDraft, hint.until - now);
  refreshDraftUi();
}

function stopDraft() {
  if (!draftState) return;
  draftState = draftOptions = null;
  window.clearTimeout(draftExpiry);
  window.clearInterval(draftPulse);
  document.removeEventListener('mouseover', onDraftOver, true);
  document.removeEventListener('mouseout', onDraftOut, true);
  document.removeEventListener('visibilitychange', cancelDraftHover);
  window.removeEventListener('blur', cancelDraftHover);
  cancelDraftHover();
  document.getElementById(DRAFT_BUTTON)?.remove();
  document.querySelectorAll(`[${BENCH_MARK}]`).forEach(removeBenchMark);
  if (!readConfig().showPlayerStats) playerPending = playerSession = null;
  if (active) void reportRuntime();
}

function draftVisible(node) {
  if (!node?.isConnected) return false;
  const rect = node.getBoundingClientRect();
  const style = getComputedStyle(node);
  return rect.width > 0 && rect.height > 0 && rect.bottom > 0 && rect.top < window.innerHeight &&
    rect.right > 0 && rect.left < window.innerWidth && style.visibility === 'visible' && style.opacity !== '0';
}

function hasDraftChampion() {
  const me = ownershipMember(playerSession);
  return me?.championId > 0 || me?.championPickIntent > 0;
}

function syncRuneButton(enabled) {
  let button = document.getElementById(DRAFT_BUTTON);
  let anchor;
  if (enabled) {
    for (const selector of DRAFT_RUNE_ANCHORS) {
      anchor = [...document.querySelectorAll(selector)].find(draftVisible);
      if (anchor) break;
    }
  }
  if (!anchor) { button?.remove(); return false; }
  anchor = anchor.closest('.loadout-edit-controls-row > .dropdowns') || anchor;
  if (!button) {
    button = document.createElement('button');
    button.id = DRAFT_BUTTON;
    button.type = 'button';
    button.textContent = '推荐符文';
    button.addEventListener('click', event => {
      event.stopPropagation();
      if (!event.isTrusted || !draftState?.runeReady || !draftOptions.runeButton ||
          !draftVisible(button) || !hasDraftChampion()) return;
      const now = Date.now();
      if (draftOptions.until <= now || now - draftState.buildAt < 400) return;
      draftState.buildAt = now;
      draftState.buildSeq = Math.max(now, draftState.buildSeq + 1);
      void reportRuntime();
    });
  }
  if (button.nextElementSibling !== anchor) anchor.before(button);
  const disabled = !hasDraftChampion();
  if (button.disabled !== disabled) button.disabled = disabled;
  button.title = disabled ? '预选或选定英雄后可查看推荐符文' : '打开 sc助手的符文和装备方案';
  return draftVisible(button);
}

function draftAllyCell(host) {
  if (!draftOptions?.teamHover || !playerSession?.myTeam?.length || !host?.matches(DRAFT_PORTRAITS) ||
      host.closest('.enemy-party, .summoner-object.right, .jade-summoner-object.right')) return null;
  const member = resolvePlayer(host);
  if (member && playerSession.myTeam.includes(member) && Number.isInteger(member.cellId)) return member.cellId;
  // 原生队伍侧栏可确认阵营。未选英雄或多个相同英雄时只显示全队，不按行序猜身份。
  return host.closest('.your-party, .summoner-object.left, .jade-summoner-object.left') ? -1 : null;
}

function setDraftHover(cell) {
  if (!draftState || draftState.hoverCellId === cell) return;
  draftState.hoverCellId = cell;
  draftState.hoverSeq = Math.max(Date.now(), draftState.hoverSeq + 1);
  void reportRuntime();
}

function cancelDraftHover() {
  window.clearTimeout(draftWait);
  draftWait = draftGraceUntil = 0;
  draftHost = null;
  setDraftHover(null);
}

function onDraftOver(event) {
  if (!(event.target instanceof Element) || !draftOptions?.teamHover || document.hidden) return;
  const host = event.target.closest(DRAFT_PORTRAITS);
  if (!host || host === draftHost || draftAllyCell(host) === null) return;
  closeCounter();
  window.clearTimeout(draftWait);
  draftHost = host;
  const enter = () => {
    draftWait = 0;
    if (host !== draftHost || !draftVisible(host) || document.hidden || draftOptions.until <= Date.now()) return;
    setDraftHover(draftAllyCell(host));
  };
  if (draftState.hoverCellId !== null || Date.now() < draftGraceUntil) enter();
  else draftWait = window.setTimeout(enter, 1000);
}

function onDraftOut(event) {
  if (!draftHost?.contains(event.target) || (event.relatedTarget instanceof Node && draftHost.contains(event.relatedTarget))) return;
  const shown = draftState.hoverCellId !== null;
  cancelDraftHover();
  // 桌面端收到离开后自行判断鼠标是否进入战绩面板。跨头像时免去第二次等待。
  if (shown) draftGraceUntil = Date.now() + 350;
}

function removeBenchMark(mark) {
  const host = mark.parentElement;
  mark.remove();
  if (host) restorePosition(host);
}

function visibleBenchSlots() {
  const slots = [];
  for (const host of document.querySelectorAll('.bench-champion-icon')) {
    const slot = host.closest('.champion-bench-item, .bench-champion') || host;
    if (slot.matches('.empty-bench-item') || !draftVisible(host)) continue;
    slots.push({ host, slot, id: resolveChampionId(host) });
  }
  // 原生备战席按 benchChampions 的下标绘制。替代头像的路径可能没有数字 ID，
  // 仅当原生非空格数量和所有可识别头像都与当前列表吻合时才补齐。
  const bench = playerSession?.benchChampions;
  if (Array.isArray(bench) && slots.length === bench.length && slots.every(({ slot, id }, i) =>
    slot.matches('.champion-bench-item') && bench[i]?.championId > 0 && (!id || id === bench[i].championId))) {
    slots.forEach((entry, i) => { entry.id = bench[i].championId; });
  }
  return slots;
}

function syncBenchMarks(enabled) {
  const priority = Array.isArray(draftOptions.priority) ? draftOptions.priority : [];
  const stale = new Set(document.querySelectorAll(`[${BENCH_MARK}]`));
  let ready = false;
  if (enabled && (detectedMode === 'aram' || playerSession.benchEnabled || playerSession.benchChampions?.length)) {
    for (const { host, slot, id } of visibleBenchSlots()) {
      if (!id) continue;
      ready = true;
      let mark = host.querySelector(`:scope > [${BENCH_MARK}]`);
      if (!mark) {
        mark = document.createElement('span');
        mark.setAttribute('aria-hidden', 'true');
        ensurePositionContext(host);
        host.appendChild(mark);
      }
      stale.delete(mark);
      const rank = priority.indexOf(id) + 1;
      const text = rank ? `★${rank}` : '';
      if (mark.textContent !== text) mark.textContent = text;
      if (mark.getAttribute(BENCH_MARK) !== String(rank)) mark.setAttribute(BENCH_MARK, String(rank));
      // 仅观察原生状态，绝不替换原生点击或修改冷却遮罩。
      const waiting = slot.matches(BENCH_BLOCKED) || host.matches(BENCH_BLOCKED);
      const released = !waiting && slot.matches('.champion-bench-item,button:enabled,[aria-disabled="false"]');
      if (waiting || mark.dataset.hero !== String(id)) mark.removeAttribute('data-ready');
      else if (released && mark.dataset.waiting === 'true') mark.setAttribute('data-ready', '');
      if (mark.dataset.hero !== String(id)) mark.dataset.hero = String(id);
      if (mark.dataset.waiting !== String(waiting)) mark.dataset.waiting = String(waiting);
    }
  }
  stale.forEach(removeBenchMark);
  return ready;
}

function refreshDraftUi(heartbeat = false) {
  if (!draftState || !draftOptions) return;
  if (Date.now() >= draftOptions.until) { stopDraft(); return; }
  const inDraft = Boolean(playerSession?.myTeam?.length);
  const runeReady = syncRuneButton(inDraft && draftOptions.runeButton);
  const hoverReady = inDraft && draftOptions.teamHover === true &&
    [...document.querySelectorAll(DRAFT_PORTRAITS)].some(host => draftVisible(host) && draftAllyCell(host) !== null);
  // 空备战席及没有备战席的模式不应触发桌面兼容窗。
  const benchExpected = inDraft && draftOptions.bench === true && Array.isArray(playerSession.benchChampions) &&
    playerSession.benchChampions.some(slot => slot?.championId > 0);
  const benchReady = syncBenchMarks(inDraft && draftOptions.bench);
  if (hoverReady && (draftAllyCell(counterPendingHost) !== null || draftAllyCell(counterHost) !== null)) closeCounter();
  if (draftHost) {
    const cell = hoverReady && draftVisible(draftHost) ? draftAllyCell(draftHost) : null;
    if (cell === null) cancelDraftHover();
    else if (draftState.hoverCellId !== null) setDraftHover(cell);
  }
  if (heartbeat || runeReady !== draftState.runeReady || hoverReady !== draftState.hoverReady ||
      benchExpected !== draftState.benchExpected || benchReady !== draftState.benchReady) {
    Object.assign(draftState, { runeReady, hoverReady, benchExpected, benchReady });
    void reportRuntime();
  }
}

const COUNTER_ID = 'lol-game-assistant-counters';
const COUNTER_ROLES = { top: '上路', jungle: '打野', mid: '中路', adc: '下路', support: '辅助' };
let counterHost = null;
let counterChampion = 0;
let counterRoot = null;
let counterHideTimer = 0;
let counterGeneration = 0;
let counterCatalog = null;
let counterCatalogPending = null;
let counterIndex = null;
let counterIndexPending = null;
let counterIndexAt = 0;
let counterPickPending = false;
const counterCache = new Map();
let counterShowTimer = 0;
let counterPendingHost = null;

function prepareCounterData() {
  const config = readConfig();
  const mode = selectedMode(config);
  // Close the previous mode's panel and invalidate any outstanding hover response.
  if (counterRoot && counterRoot.dataset.mode !== mode) closeCounter();
  if (!active || !config.showCounters || mode !== 'ranked') return;
  // Warm shared prerequisites, not every champion's matchup endpoint.
  void Promise.all([loadCounterCatalog(), loadCounterIndex()]).catch(() => {});
}

function startCounters() {
  document.addEventListener('play', onNativePreviewPlay, true);
  document.addEventListener('mouseover', onCounterOver);
  document.addEventListener('mouseout', onCounterOut);
  document.addEventListener('keydown', onCounterKey);
  window.addEventListener('resize', closeCounter);
}

function stopCounters() {
  document.removeEventListener('play', onNativePreviewPlay, true);
  document.removeEventListener('mouseover', onCounterOver);
  document.removeEventListener('mouseout', onCounterOut);
  document.removeEventListener('keydown', onCounterKey);
  window.removeEventListener('resize', closeCounter);
  closeCounter();
}

// Only the native hover skill preview is suppressed; champion splashes and wallpapers
// retain their playback. Capture play because media events do not bubble.
function onNativePreviewPlay(event) {
  if (active && readConfig().showCounters && event.target instanceof HTMLMediaElement && event.target.closest('.champion-preview')) event.target.pause();
}

function suppressNativeChampionPreview() {
  if (!active || !readConfig().showCounters) return;
  document.querySelectorAll('.champion-preview video, .champion-preview audio').forEach(media => {
    if (!media.paused) media.pause();
  });
}

function closeCounter() {
  window.clearTimeout(counterShowTimer);
  counterShowTimer = 0;
  counterPendingHost = null;
  window.clearTimeout(counterHideTimer);
  counterHideTimer = 0;
  counterGeneration++;
  counterRoot?.remove();
  counterRoot = counterHost = null;
  counterChampion = 0;
}

function onCounterKey(event) { if (event.key === 'Escape') closeCounter(); }
function onCounterOut(event) {
  if (!counterRoot && !counterPendingHost) return;
  if (counterRoot?.contains(event.relatedTarget) || counterHost?.contains(event.relatedTarget) || counterPendingHost?.contains(event.relatedTarget)) return;
  window.clearTimeout(counterShowTimer);
  counterShowTimer = 0;
  counterPendingHost = null;
  window.clearTimeout(counterHideTimer);
  counterHideTimer = window.setTimeout(closeCounter, 350);
}

function onCounterOver(event) {
  if (!active || !readConfig().showCounters || !(event.target instanceof Element)) return;
  if (counterRoot?.contains(event.target)) { window.clearTimeout(counterHideTimer); return; }
  const host = event.target.closest(BADGE_TARGET_SELECTOR);
  if (draftAllyCell(host) !== null) return;
  if (!host || !host.closest('.champion-select, .champion-select-summoner-array-container, .champion-grid, .summoner-object')) return;
  const championId = resolveChampionId(host);
  if (!championId) return;
  window.clearTimeout(counterHideTimer);
  if ((host === counterHost && championId === counterChampion) || host === counterPendingHost) return;
  closeCounter();
  counterPendingHost = host;
  counterShowTimer = window.setTimeout(() => {
    counterShowTimer = 0;
    counterPendingHost = null;
    if (!active || !readConfig().showCounters || !host.isConnected || resolveChampionId(host) !== championId) return;
    counterHost = host;
    counterChampion = championId;
    counterRoot = document.createElement('section');
    counterRoot.id = COUNTER_ID;
    counterRoot.setAttribute('aria-label', '英雄克制');
    document.body.appendChild(counterRoot);
    void renderCounter(championId);
  }, 1000);
}

function counterText(tag, text, className = '') {
  const node = document.createElement(tag);
  node.textContent = text;
  if (className) node.className = className;
  return node;
}

function positionCounter() {
  if (!counterHost?.isConnected || !counterRoot) return;
  const host = counterHost.getBoundingClientRect(), card = counterRoot.getBoundingClientRect();
  const width = window.innerWidth, height = window.innerHeight;
  let left = host.right + 8;
  if (left + card.width > width - 8) left = host.left - card.width - 8;
  counterRoot.style.left = `${Math.max(8, Math.min(left, width - card.width - 8))}px`;
  counterRoot.style.top = `${Math.max(8, Math.min(host.top, height - card.height - 8))}px`;
}

async function loadCounterCatalog() {
  if (counterCatalog) return counterCatalog;
  if (!counterCatalogPending) {
    counterCatalogPending = fetchJson('/lol-game-data/assets/v1/champion-summary.json').then(data => {
      if (!Array.isArray(data)) throw new Error('英雄名称暂不可用');
      return counterCatalog = new Map(data.filter(item => item.id > 0).map(item => [item.id, item.name]));
    }).finally(() => { counterCatalogPending = null; });
  }
  return counterCatalogPending;
}

// Ranked badges and counters share one dataset regardless of which starts first.
async function loadCounterIndex(force = false) {
  if (!force && counterIndex && Date.now() - counterIndexAt < CACHE_TTL) return counterIndex;
  if (counterIndexPending) return counterIndexPending;
  const request = fetchJson('https://lol-api-champion.op.gg/api/global/champions/ranked?tier=gold_plus').then(payload => {
    if (!Array.isArray(payload?.data)) throw new Error('对位数据格式不兼容');
    const index = new Map(payload.data.map(item => [item.id, item]));
    if (counterIndexPending === request) {
      counterIndex = index;
      counterIndexAt = Date.now();
    }
    return index;
  }).finally(() => { if (counterIndexPending === request) counterIndexPending = null; });
  counterIndexPending = request;
  return request;
}

function normalizeCounters(entries, championId) {
  if (!Array.isArray(entries)) throw new Error('对位数据格式不兼容');
  const seen = new Set();
  return entries.filter(item => Number.isInteger(item.champion_id) && item.champion_id > 0 && item.champion_id !== championId &&
    Number.isFinite(item.play) && item.play >= 100 && Number.isFinite(item.win) && item.win >= 0 && item.win <= item.play)
    .filter(item => !seen.has(item.champion_id) && seen.add(item.champion_id))
    .map(item => ({ id: item.champion_id, games: item.play, rate: 100 * (1 - item.win / item.play) }));
}

async function loadCounters(championId, role) {
  const key = `${championId}:${role}`;
  const cached = counterCache.get(key);
  if (cached && Date.now() - cached.at < CACHE_TTL) return cached.pending;
  const entry = { at: Date.now(), pending: null };
  entry.pending = fetchJson(`https://lol-api-champion.op.gg/api/global/champions/ranked/${championId}/${role}/counters?tier=gold_plus`)
    .then(payload => normalizeCounters(payload?.data, championId)).catch(error => { if (counterCache.get(key) === entry) counterCache.delete(key); throw error; });
  if (counterCache.size >= 100) counterCache.delete(counterCache.keys().next().value);
  counterCache.set(key, entry);
  return entry.pending;
}

async function renderCounter(championId, requestedRole = '') {
  const generation = ++counterGeneration, root = counterRoot;
  if (!root) return;
  root.dataset.mode = selectedMode();
  const current = () => active && readConfig().showCounters && generation === counterGeneration && root === counterRoot;
  root.replaceChildren(counterText('strong', '英雄克制'), counterText('div', '加载对位数据…', 'lga-counter-note'));
  positionCounter();
  if (root.dataset.mode !== 'ranked') {
    root.replaceChildren(counterText('strong', '英雄克制'), counterText('div', '当前模式暂无分路克制数据', 'lga-counter-note'));
    positionCounter(); return;
  }
  try {
    const [catalog, index] = await Promise.all([loadCounterCatalog(), loadCounterIndex()]);
    if (!current()) return;
    const positions = (index.get(championId)?.positions || []).filter(item => COUNTER_ROLES[String(item.name).toLowerCase()])
      .sort((a, b) => (b.stats?.play || 0) - (a.stats?.play || 0));
    const role = requestedRole || String(positions[0]?.name || '').toLowerCase();
    if (!role) throw new Error('该英雄暂无分路克制数据');
    const name = catalog.get(championId) || `英雄 ${championId}`;
    const header = document.createElement('header');
    header.appendChild(counterText('strong', `${name} · 英雄克制`));
    const select = document.createElement('select');
    select.setAttribute('aria-label', '克制数据分路');
    for (const position of positions) {
      const value = String(position.name).toLowerCase();
      const option = counterText('option', COUNTER_ROLES[value]); option.value = value; select.appendChild(option);
    }
    select.value = role;
    select.addEventListener('change', () => { void renderCounter(championId, select.value); });
    const close = counterText('button', '×'); close.type = 'button'; close.setAttribute('aria-label', '关闭英雄克制'); close.addEventListener('click', closeCounter);
    header.append(select, close);
    root.replaceChildren(header, counterText('div', `列表英雄对 ${name} 的对位胜率`, 'lga-counter-note'));
    const loading = counterText('div', '加载对位数据…', 'lga-counter-note');
    root.appendChild(loading);
    positionCounter();
    const rows = await loadCounters(championId, role);
    if (!current()) return;
    loading.remove();
    const status = counterText('div', ''); status.setAttribute('role', 'status');
    const addGroup = (title, values) => {
      root.appendChild(counterText('h4', title));
      if (!values.length) root.appendChild(counterText('div', '暂无足够样本', 'lga-counter-note'));
      for (const row of values.slice(0, 5)) {
        const node = document.createElement('div'); node.className = 'lga-counter-row';
        const image = document.createElement('img'); image.src = `/lol-game-data/assets/v1/champion-icons/${row.id}.png`; image.alt = '';
        const button = counterText('button', '选用'); button.type = 'button'; button.dataset.championId = row.id;
        button.title = '预选该英雄，保留手动锁定'; button.disabled = counterPickPending;
        button.addEventListener('click', async () => {
          status.textContent = '正在检查选人状态…';
          try { await pickCounterChampion(row.id); status.textContent = `已预选 ${catalog.get(row.id) || row.id}`; }
          catch (error) { status.textContent = error.message || '选用失败，请重试'; }
        });
        const rate = counterText('span', `${row.rate.toFixed(1)}%`, 'lga-counter-rate'); rate.title = `${row.games.toLocaleString()} 场对位样本`;
        node.append(image, counterText('span', catalog.get(row.id) || `英雄 ${row.id}`, 'lga-counter-name'), rate, button);
        root.appendChild(node);
      }
    };
    addGroup('克制他的英雄', rows.filter(row => row.rate > 50).sort((a, b) => b.rate - a.rate || b.games - a.games));
    addGroup('他克制的英雄', rows.filter(row => row.rate < 50).sort((a, b) => a.rate - b.rate || b.games - a.games));
    root.append(counterText('div', 'OP.GG · 全球黄金以上 · 至少100场 · 点击选用后手动锁定', 'lga-counter-note'), status);
    positionCounter();
  } catch (error) {
    if (!current()) return;
    const retry = counterText('button', '重试'); retry.type = 'button'; retry.addEventListener('click', () => { void renderCounter(championId, requestedRole); });
    root.replaceChildren(counterText('strong', '英雄克制'), counterText('div', error.message || '对位数据暂不可用', 'lga-counter-note'), retry);
    positionCounter();
  }
}

function localPickAction(session) {
  if (!Number.isInteger(session?.localPlayerCellId) || !Array.isArray(session?.actions)) return null;
  return session.actions.flat().find(action => Number.isInteger(action?.id) && action.actorCellId === session.localPlayerCellId &&
    action.type === 'pick' && action.isInProgress === true && action.completed === false) || null;
}

function assertPickable(session, championId, allowed, disabled) {
  const action = localPickAction(session);
  if (!action) throw new Error('当前未轮到你选英雄，或已经锁定');
  if (!Array.isArray(allowed) || !Array.isArray(disabled)) throw new Error('无法确认英雄是否可选');
  const banned = [...(session.bans?.myTeamBans || []), ...(session.bans?.theirTeamBans || []),
    ...session.actions.flat().filter(item => item.type === 'ban' && item.completed).map(item => item.championId)];
  const picked = [...(session.myTeam || []), ...(session.theirTeam || [])].filter(member => member.cellId !== session.localPlayerCellId).map(member => member.championId);
  if (!allowed.includes(championId) || disabled.includes(championId) || banned.includes(championId) || picked.includes(championId)) throw new Error('该英雄不可选、已被禁用或已被选用');
  return action;
}

async function pickCounterChampion(championId) {
  if (counterPickPending) throw new Error('正在选用，请稍候');
  if (!active || !readConfig().showCounters || !Number.isInteger(championId) || championId <= 0) throw new Error('英雄克制功能已关闭');
  counterPickPending = true;
  document.querySelectorAll(`#${COUNTER_ID} button[data-champion-id]`).forEach(button => { button.disabled = true; });
  const epoch = lifecycle;
  try {
    const [session, allowed, disabled] = await Promise.all([
      fetchJson('/lol-champ-select/v1/session'), fetchJson('/lol-champ-select/v1/pickable-champion-ids'), fetchJson('/lol-champ-select/v1/disabled-champion-ids'),
    ]);
    const originalAction = assertPickable(session, championId, allowed, disabled);
    const fresh = await fetchJson('/lol-champ-select/v1/session');
    const action = assertPickable(fresh, championId, allowed, disabled);
    if (!active || lifecycle !== epoch || !readConfig().showCounters || originalAction.id !== action.id || session.localPlayerCellId !== fresh.localPlayerCellId || session.gameId !== fresh.gameId) throw new Error('选人状态已变化，请重试');
    // Same action endpoint as Select_Api.PerformActionAsync; an explicit click only preselects.
    await fetchJson(`/lol-champ-select/v1/session/actions/${action.id}`, { method: 'PATCH', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ championId, completed: false }) });
    void refreshPlayerSession();
  } finally {
    counterPickPending = false;
    document.querySelectorAll(`#${COUNTER_ID} button[data-champion-id]`).forEach(button => { button.disabled = false; });
  }
}

let wallpaperUrl = '';
let wallpaperLoaded = '';
let wallpaperStatus = '';
let wallpaperImage = null;
let wallpaperTimeout = 0;
let wallpaperSyncTimer = 0;
let wallpaperGeneration = 0;

function stopWallpaper() {
  wallpaperGeneration++;
  window.clearTimeout(wallpaperTimeout);
  window.clearTimeout(wallpaperSyncTimer);
  wallpaperTimeout = wallpaperSyncTimer = 0;
  if (wallpaperImage) { wallpaperImage.onload = wallpaperImage.onerror = null; wallpaperImage.src = ''; }
  wallpaperImage = null;
  wallpaperUrl = wallpaperLoaded = wallpaperStatus = '';
  document.body?.classList.remove('lga-wallpaper');
  document.getElementById(WALLPAPER_ID)?.remove();
}

function applyWallpaper(url, force = false) {
  if (!active) return;
  if (url === wallpaperUrl && !force) { syncWallpaperLayer(); return; }
  stopWallpaper();
  wallpaperUrl = url;
  if (!url) { updateStatus(); return; }
  const generation = wallpaperGeneration;
  const image = new Image();
  wallpaperImage = image;
  wallpaperStatus = '壁纸加载中…';
  image.referrerPolicy = 'no-referrer';
  const finish = success => {
    if (!active || generation !== wallpaperGeneration) return;
    window.clearTimeout(wallpaperTimeout);
    wallpaperTimeout = 0;
    image.onload = image.onerror = null;
    wallpaperImage = null;
    wallpaperLoaded = success ? source : '';
    wallpaperStatus = success ? '壁纸已加载 · 首页活动宣传页已收起' : url === 'local' ? '本地壁纸读取失败，请重新选择图片' : isWallpaperPage(url) ? '这是 Unsplash 照片介绍页，请复制图片地址（images.unsplash.com）' : '壁纸加载失败：请使用可直接打开的图片地址；可点击刷新重试';
    syncWallpaperLayer();
    updateStatus();
  };
  image.onload = () => finish(image.naturalWidth > 0);
  image.onerror = () => finish(false);
  wallpaperTimeout = window.setTimeout(() => finish(false), 12000);
  let source = url;
  if (url === 'local') {
    try { source = localStorage.getItem(LOCAL_WALLPAPER_KEY) || ''; } catch { source = ''; }
    if (!/^data:image\/jpeg;base64,/.test(source)) { finish(false); return; }
  }
  image.src = source;
  updateStatus();
}

function syncWallpaperLayer() {
  if (!active) return;
  if (!wallpaperLoaded) {
    if (document.body?.classList.contains('lga-wallpaper')) document.body.classList.remove('lga-wallpaper');
    document.getElementById(WALLPAPER_ID)?.remove();
    return;
  }
  if (!document.body?.classList.contains('lga-wallpaper')) document.body?.classList.add('lga-wallpaper');
  let layer = document.getElementById(WALLPAPER_ID);
  if (!layer) {
    layer = document.createElement('div');
    layer.id = WALLPAPER_ID;
    layer.setAttribute('aria-hidden', 'true');
    layer.style.backgroundImage = `linear-gradient(rgba(4,10,18,.35),rgba(4,10,18,.35)), url(${JSON.stringify(wallpaperLoaded)})`;
    document.body?.prepend(layer);
  }
}

function scheduleWallpaperSync() {
  if (!active || !wallpaperLoaded || wallpaperSyncTimer) return;
  wallpaperSyncTimer = window.setTimeout(() => { wallpaperSyncTimer = 0; syncWallpaperLayer(); }, 180);
}
