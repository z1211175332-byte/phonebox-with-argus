import { CONTRACT, ID, TABLE_VERSION, CFG_VERSION } from './contract.js';
import { icon } from './icons.js';
import { PAGE_COUNT, READING_PAGE, CONTROL_PAGE, clampPage, decideSwipe } from './nav.js';

const $ = (id) => document.getElementById(id);
const app = $('app');
const stage = $('stage');
const pages = $('pages');
const byId = new Map(CONTRACT.map((entry) => [entry.id, entry]));
const byKey = new Map(CONTRACT.map((entry) => [entry.key, entry]));
const contract = (key) => byKey.get(key);

const native = typeof window.Android === 'object' && window.Android !== null && typeof window.Android.pcs === 'function';
const API = native || location.hostname === 'appassets.androidplatform.net' ? '/agent/api' : '/api';
const PANEL_HEADERS = { 'X-PhoneBox-Panel': '1' };

let pageIndex = READING_PAGE;
let currentState = null;
let lastStateAt = 0;
let activePcId = null;
let pcList = [];
let switchingTo = null;
let settingsOpen = false;
let heldControl = null;
let toastTimer = 0;
let confirmTimer = 0;
let confirmUntil = 0;

const els = {
  pcName: $('pcName'), pcPosition: $('pcPosition'), connBadge: $('connBadge'), connText: $('connText'),
  tabReadings: $('tabReadings'), tabControls: $('tabControls'), tabReadingsLabel: $('tabReadingsLabel'), tabControlsLabel: $('tabControlsLabel'),
  sampleLabel: $('sampleLabel'), readingGrid: $('readingGrid'), controlsPage: $('controlsPage'), readingsPage: $('readingsPage'),
  controlsScroll: $('controlsScroll'), masterVolume: $('masterVolume'), masterVolumeValue: $('masterVolumeValue'),
  masterVolumeLabel: $('masterVolumeLabel'), masterVolumeIcon: $('masterVolumeIcon'), masterMuteBtn: $('masterMuteBtn'),
  masterMuteIcon: $('masterMuteIcon'), masterMuteText: $('masterMuteText'), masterMuteHint: $('masterMuteHint'),
  volumeDownBtn: $('volumeDownBtn'), volumeUpBtn: $('volumeUpBtn'), outputLabel: $('outputLabel'), outputIcon: $('outputIcon'),
  outputList: $('outputList'), sessionLabel: $('sessionLabel'), sessionIcon: $('sessionIcon'), sessionCount: $('sessionCount'),
  sessionList: $('sessionList'), wifiLabel: $('wifiLabel'), wifiIcon: $('wifiIcon'), wifiCurrent: $('wifiCurrent'),
  wifiToggle: $('wifiToggle'), wifiList: $('wifiList'), wifiDisconnectBtn: $('wifiDisconnectBtn'),
  bluetoothLabel: $('bluetoothLabel'), bluetoothIcon: $('bluetoothIcon'), bluetoothStatus: $('bluetoothStatus'),
  bluetoothToggle: $('bluetoothToggle'), bluetoothList: $('bluetoothList'), bluetoothHint: $('bluetoothHint'),
  shutdownBtn: $('shutdownBtn'), shutdownIcon: $('shutdownIcon'), shutdownLabel: $('shutdownLabel'), shutdownHint: $('shutdownHint'),
  pcDots: $('pcDots'), settingsDrawer: $('settingsDrawer'), settingsClose: $('settingsClose'), settingsPcList: $('settingsPcList'),
  connectionSettingsBtn: $('connectionSettingsBtn'), connectionSettingsIcon: $('connectionSettingsIcon'),
  localSettingsLink: $('localSettingsLink'), localSettingsIcon: $('localSettingsIcon'), toast: $('toast'),
};

// Contract labels/icons are compiled into the phone bundle. The page definition below only references numeric ids.
els.tabReadingsLabel.textContent = '参数';
els.tabControlsLabel.textContent = '控制';
els.tabReadings.setAttribute('aria-label', '参数：硬件读数');
els.tabControls.setAttribute('aria-label', '控制：音频、网络与关机');
els.masterVolumeLabel.textContent = contract('master.volume').label;
els.masterVolumeIcon.innerHTML = icon(contract('master.volume').icon);
els.masterMuteBtn.setAttribute('aria-label', contract('master.mute').label);
els.volumeDownBtn.innerHTML = icon(contract('master.volumeDown').icon);
els.volumeDownBtn.setAttribute('aria-label', contract('master.volumeDown').label);
els.volumeUpBtn.innerHTML = icon(contract('master.volumeUp').icon);
els.volumeUpBtn.setAttribute('aria-label', contract('master.volumeUp').label);
els.outputLabel.textContent = contract('output.select').label;
els.outputIcon.innerHTML = icon(contract('output.select').icon);
els.sessionLabel.textContent = contract('app.volume').label;
els.sessionIcon.innerHTML = icon(contract('app.volume').icon);
els.wifiLabel.textContent = contract('wifi.enabled').label.replace('状态', '');
els.wifiIcon.innerHTML = icon(contract('wifi.enabled').icon);
els.bluetoothLabel.textContent = contract('bluetooth.enabled').label.replace('状态', '');
els.bluetoothIcon.innerHTML = icon(contract('bluetooth.enabled').icon);
els.wifiDisconnectBtn.textContent = contract('wifi.disconnect').label;
els.shutdownIcon.innerHTML = icon(contract('system.shutdown').icon);
els.shutdownLabel.textContent = contract('system.shutdown').label;
els.settingsClose.innerHTML = icon('close');
els.connectionSettingsIcon.innerHTML = icon('link');
els.localSettingsIcon.innerHTML = icon('settings');
els.settingsClose.setAttribute('aria-label', '关闭设置');

function setIcon(element, name) { element.innerHTML = icon(name); }

function bridgeCall(name, ...args) {
  try {
    const fn = window.Android && window.Android[name];
    return typeof fn === 'function' ? fn.call(window.Android, window.__phoneboxKey || '', ...args) : null;
  } catch { return null; }
}

function refreshPcs() {
  const raw = bridgeCall('pcs');
  if (typeof raw !== 'string' || !raw) return false;
  try {
    const parsed = JSON.parse(raw);
    if (!Array.isArray(parsed)) return false;
    pcList = parsed.filter((p) => p && typeof p.id === 'string' && p.id).map((p) => ({
      id: p.id, name: typeof p.name === 'string' && p.name ? p.name : '电脑', active: p.active === true,
    }));
    if (!switchingTo) {
      const active = pcList.find((p) => p.active);
      if (active) activePcId = active.id;
    }
    return true;
  } catch { return false; }
}

function activePcIndex() {
  const index = pcList.findIndex((p) => p.id === activePcId);
  return index >= 0 ? index : pcList.findIndex((p) => p.active);
}

function setConnection(state, text) {
  els.connBadge.dataset.state = state;
  els.connText.textContent = text;
}

function showToast(text, isError = false) {
  clearTimeout(toastTimer);
  els.toast.textContent = text;
  els.toast.classList.toggle('error', isError);
  els.toast.classList.add('show');
  toastTimer = setTimeout(() => els.toast.classList.remove('show'), isError ? 3600 : 2200);
}

function errorText(error, status) {
  const messages = {
    'unsupported': '这台电脑暂不支持此操作，尚未执行。',
    'invalid-value': '输入的数值无效。',
    'invalid-target': '目标已经变化，请刷新后再试。',
    'invalid-target-or-operation-failed': '操作未成功，设备可能已经变化。',
    'invalid-value-or-operation-failed': '操作未成功，设备可能已经变化。',
    'operation-failed': '操作未成功，请稍后再试。',
    'shutdown-failed': '发送关机指令失败。',
    'unknown-id': '这台电脑不认识这个操作编号。',
  };
  if (messages[error]) return messages[error];
  if (status === 403) return '没有权限执行此操作，请重新配对。';
  if (status === 409) return '操作未成功，电脑当前状态不支持。';
  return '操作失败，请检查与电脑的连接。';
}

function syncKeyed(container, items, keyOf, create, update) {
  const old = new Map();
  for (const child of [...container.children]) if (child.dataset.key) old.set(child.dataset.key, child);
  const kept = new Set();
  items.forEach((item, index) => {
    const key = keyOf(item);
    if (kept.has(key)) return;
    kept.add(key);
    let element = old.get(key);
    if (!element) {
      element = create(item);
      element.dataset.key = key;
    } else old.delete(key);
    update(element, item);
    const wanted = container.children[index] || null;
    if (wanted !== element) container.insertBefore(element, wanted);
  });
  for (const element of old.values()) element.remove();
}

// ---------------------------------------------------------------- readings page
function placeholderCells() {
  return CONTRACT.filter((entry) => entry.kind === 'STATE' && entry.id <= 10)
    .map((entry) => ({ id: entry.id, instance: '', name: '', value: null }));
}

function formatNumber(value, digits) {
  if (typeof value !== 'number' || !Number.isFinite(value)) return '--';
  const text = value.toFixed(digits ?? 1);
  return Number(text) === 0 ? (0).toFixed(digits ?? 1) : text;
}

function sampleTime(sampledAt) {
  const match = typeof sampledAt === 'string' ? /T(\d\d:\d\d:\d\d)/.exec(sampledAt) : null;
  return match ? match[1] : '';
}

function readingFamily(entry) {
  if (entry.id <= 3) return 'cpu';
  if (entry.id === 4) return 'memory';
  if (entry.id <= 8) return 'gpu';
  return 'network';
}

function createReading(cell) {
  const entry = byId.get(cell.id);
  const card = document.createElement('article');
  card.className = 'reading-card';
  card.dataset.id = String(cell.id);
  const top = document.createElement('div');
  top.className = 'cell-top';
  const glyph = document.createElement('span');
  glyph.innerHTML = icon(entry?.icon || 'dot');
  const label = document.createElement('span');
  label.className = 'cell-label';
  label.textContent = entry?.label || '读数';
  top.append(glyph, label);
  const name = document.createElement('div');
  name.className = 'cell-name';
  const valueRow = document.createElement('div');
  valueRow.className = 'cell-value';
  const number = document.createElement('span');
  number.className = 'value-number';
  const unit = document.createElement('span');
  unit.className = 'value-unit';
  valueRow.append(number, unit);
  card.append(top, name, valueRow);
  return card;
}

function updateReading(card, cell) {
  const entry = byId.get(cell.id);
  const missing = typeof cell.value !== 'number' || !Number.isFinite(cell.value);
  card.classList.toggle('missing', missing);
  card.dataset.family = entry ? readingFamily(entry) : 'unknown';
  card.querySelector('.cell-name').textContent = cell.name || '';
  card.querySelector('.value-number').textContent = formatNumber(cell.value, entry?.digits);
  card.querySelector('.value-unit').textContent = missing ? '' : (entry?.unit || '');
  card.setAttribute('aria-label', `${entry?.label || '读数'}${cell.name ? ' ' + cell.name : ''}：${missing ? '不可用' : formatNumber(cell.value, entry?.digits) + (entry?.unit || '')}`);
}

function renderReadings(pc) {
  const live = currentState !== null;
  const available = live && pc?.available === true;
  const cells = available && Array.isArray(pc.cells) && pc.cells.length ? pc.cells : placeholderCells();
  els.sampleLabel.textContent = !live ? '等待重新连接…' : available ? `Argus · ${sampleTime(pc.sampledAt)} 采样` : 'Argus 不可用 · 显示 --';
  els.sampleLabel.dataset.state = live && available ? 'online' : 'offline';
  els.readingGrid.dataset.count = String(cells.length);
  syncKeyed(els.readingGrid, cells, (cell) => `${cell.id}|${cell.instance || ''}`, createReading, updateReading);
}

// ---------------------------------------------------------------- controls page
function emptyItem(text) { return { empty: true, key: text, text }; }

function showEmpty(container, text) {
  syncKeyed(container, [emptyItem(text)], (_) => 'empty', (item) => {
    const div = document.createElement('div');
    div.className = 'list-empty';
    return div;
  }, (element, item) => { element.textContent = item.text; });
}

function renderMaster(audio) {
  const master = audio?.available ? audio.master : null;
  const slider = els.masterVolume;
  const disabled = !master;
  slider.disabled = disabled;
  if (!disabled && heldControl !== slider) slider.value = String(master.volume);
  const shown = disabled ? null : (heldControl === slider ? Number(slider.value) : master.volume);
  els.masterVolumeValue.textContent = shown === null ? '--' : String(shown);
  slider.style.setProperty('--fill', `${shown ?? 0}%`);
  els.masterMuteBtn.disabled = disabled;
  els.masterMuteBtn.setAttribute('aria-pressed', String(master?.muted === true));
  setIcon(els.masterMuteIcon, master?.muted ? 'mute' : 'volume');
  els.masterMuteText.textContent = disabled ? '静音' : master.muted ? '已静音' : '静音';
  els.masterMuteHint.textContent = master?.muted ? '当前已静音' : (audio?.available && !master ? '未找到默认输出' : '');
  els.volumeDownBtn.disabled = disabled || master.volume <= 0;
  els.volumeUpBtn.disabled = disabled || master.volume >= 100;
}

function createOutput() {
  const button = document.createElement('button');
  button.type = 'button';
  button.className = 'choice';
  button.setAttribute('role', 'radio');
  button.innerHTML = `<span class="choice-icon">${icon('speaker')}</span><span class="choice-text"><strong></strong><small></small></span><span class="choice-mark">${icon('check')}</span>`;
  button.addEventListener('click', () => {
    const target = button.dataset.target;
    if (target && !button.disabled) sendAction(ID.OutputSelect, { target });
  });
  return button;
}

function updateOutput(button, output) {
  button.dataset.target = output.id;
  button.disabled = !currentState?.audio?.available;
  button.classList.toggle('selected', output.default === true);
  button.setAttribute('aria-checked', String(output.default === true));
  button.querySelector('strong').textContent = output.name || '未命名输出设备';
  button.querySelector('small').textContent = `${output.default ? '当前默认' : '点击切换'} · ${output.volume}%${output.muted ? ' · 已静音' : ''}`;
}

function renderOutputs(audio) {
  const available = !!audio?.available;
  const outputs = Array.isArray(audio?.outputs) ? audio.outputs : [];
  if (!available) {
    showEmpty(els.outputList, currentState ? '此电脑的音频输出不可用' : '等待连接…');
    return;
  }
  if (!outputs.length) { showEmpty(els.outputList, '没有发现可用的输出设备'); return; }
  syncKeyed(els.outputList, outputs, (output) => `output:${output.id}`, createOutput, updateOutput);
}

function createSession() {
  const row = document.createElement('div');
  row.className = 'session-row';
  row.innerHTML = '<div class="session-head"><span class="session-name"></span><span class="session-percent"></span></div>'
    + '<div class="session-controls"><button type="button" class="session-mute"></button><input class="session-range" type="range" min="0" max="100" step="1" value="0"></div>';
  const range = row.querySelector('.session-range');
  const button = row.querySelector('.session-mute');
  const percent = row.querySelector('.session-percent');
  range.addEventListener('input', () => {
    const value = Number(range.value);
    percent.textContent = `${value}%`;
    range.style.setProperty('--fill', `${value}%`);
  });
  range.addEventListener('change', () => {
    const target = row.dataset.target;
    if (target) sendAction(ID.AppVolume, { target, value: Number(range.value) });
  });
  button.addEventListener('click', () => {
    const target = row.dataset.target;
    if (target) sendAction(ID.AppMute, { target });
  });
  return row;
}

function updateSession(row, session) {
  row.dataset.target = session.id;
  row.querySelector('.session-name').textContent = session.name || '应用';
  const range = row.querySelector('.session-range');
  const button = row.querySelector('.session-mute');
  const held = heldControl === range;
  if (!held) range.value = String(session.volume);
  const value = held ? Number(range.value) : session.volume;
  range.style.setProperty('--fill', `${value}%`);
  range.disabled = !currentState?.audio?.available;
  range.setAttribute('aria-label', `${contract('app.volume').label} · ${session.name || '应用'}`);
  row.querySelector('.session-percent').textContent = `${value}%`;
  button.disabled = !currentState?.audio?.available;
  button.setAttribute('aria-pressed', String(session.muted === true));
  button.setAttribute('aria-label', `${contract('app.mute').label} · ${session.name || '应用'}`);
  setIcon(button, session.muted ? 'mute' : 'volume');
}

function renderSessions(audio) {
  const available = !!audio?.available;
  const sessions = Array.isArray(audio?.sessions) ? audio.sessions : [];
  els.sessionCount.textContent = available ? String(sessions.length) : '';
  if (!available) {
    showEmpty(els.sessionList, currentState ? '无法读取正在出声的程序' : '等待连接…');
    return;
  }
  if (!sessions.length) { showEmpty(els.sessionList, '没有正在出声的程序'); return; }
  syncKeyed(els.sessionList, sessions, (session) => `session:${session.id}`, createSession, updateSession);
}

function renderSwitch(button, state, available, enableId, disableId) {
  const enabled = state?.enabled;
  const canToggle = available && typeof enabled === 'boolean';
  button.disabled = !canToggle;
  if (!canToggle) {
    button.textContent = '--';
    button.dataset.on = '';
    delete button.dataset.actionId;
    return;
  }
  button.dataset.on = String(enabled);
  button.dataset.actionId = String(enabled ? disableId : enableId);
  button.textContent = enabled ? '关闭' : '打开';
  button.setAttribute('aria-label', byId.get(enabled ? disableId : enableId).label);
}

function createNetwork() {
  const button = document.createElement('button');
  button.type = 'button';
  button.className = 'choice';
  button.innerHTML = `<span class="choice-icon">${icon('wifi')}</span><span class="choice-text"><strong></strong><small></small></span><span class="choice-mark">${icon('check')}</span>`;
  button.addEventListener('click', () => {
    if (button.disabled || button.dataset.connected === 'true') return;
    const target = button.dataset.target;
    if (target) sendAction(ID.WifiConnect, { target });
  });
  return button;
}

function renderWifi(wifi) {
  const available = wifi?.available === true;
  const enabled = wifi?.enabled;
  renderSwitch(els.wifiToggle, wifi, available, ID.WifiEnable, ID.WifiDisable);
  if (!currentState) els.wifiCurrent.textContent = '等待连接…';
  else if (!available) els.wifiCurrent.textContent = '此电脑暂时无法读取或控制 WiFi';
  else if (enabled === false) els.wifiCurrent.textContent = 'WiFi 已关闭';
  else if (enabled === null || enabled === undefined) els.wifiCurrent.textContent = 'WiFi 状态未知';
  else els.wifiCurrent.textContent = wifi.current ? `已连接 · ${wifi.current}` : '未连接网络';
  els.wifiDisconnectBtn.hidden = !(available && wifi.current);
  els.wifiDisconnectBtn.disabled = !available || enabled === false;
  const list = Array.isArray(wifi?.networks) ? wifi.networks : [];
  if (!currentState) { showEmpty(els.wifiList, '等待连接…'); return; }
  if (!available) { showEmpty(els.wifiList, '等待电脑端 WiFi 控制可用'); return; }
  if (enabled === false) { showEmpty(els.wifiList, '打开 WiFi 后可连接已知网络'); return; }
  if (!list.length) { showEmpty(els.wifiList, '没有已保存的网络'); return; }
  syncKeyed(els.wifiList, list, (network) => `wifi:${network.name}`, createNetwork, (button, network) => {
    button.dataset.target = network.name;
    button.dataset.connected = String(network.connected === true);
    button.classList.toggle('selected', network.connected === true);
    button.disabled = !available || enabled === false || network.connected === true;
    button.querySelector('strong').textContent = network.name;
    button.querySelector('small').textContent = network.connected ? '已连接' : '点击连接';
  });
}

function createBluetoothDevice() {
  const row = document.createElement('div');
  row.className = 'device-row';
  row.innerHTML = '<span class="device-name"><strong></strong><small></small></span><button type="button" class="device-action"></button>';
  row.querySelector('.device-action').addEventListener('click', () => {
    const button = row.querySelector('.device-action');
    if (button.disabled) return;
    const target = row.dataset.target;
    if (!target) return;
    const connected = row.dataset.connected === 'true';
    sendAction(connected ? ID.BluetoothDisconnect : ID.BluetoothConnect, { target });
  });
  return row;
}

function renderBluetooth(bt) {
  const available = bt?.available === true;
  const enabled = bt?.enabled;
  renderSwitch(els.bluetoothToggle, bt, available, ID.BluetoothEnable, ID.BluetoothDisable);
  const devices = Array.isArray(bt?.devices) ? bt.devices : [];
  if (!currentState) els.bluetoothStatus.textContent = '等待连接…';
  else if (!available) els.bluetoothStatus.textContent = '此电脑暂时无法读取或控制蓝牙';
  else if (enabled === false) els.bluetoothStatus.textContent = '蓝牙已关闭';
  else if (enabled === null || enabled === undefined) els.bluetoothStatus.textContent = '蓝牙状态未知';
  else {
    const connected = devices.filter((d) => d.connected).length;
    els.bluetoothStatus.textContent = connected ? `已连接 ${connected} 台设备` : `已配对 ${devices.length} 台设备`;
  }
  els.bluetoothHint.hidden = !(available && enabled === true && devices.length === 0);
  els.bluetoothHint.textContent = '还没有已配对设备，请先在 Windows 设置中完成配对。';
  if (!currentState) { showEmpty(els.bluetoothList, '等待连接…'); return; }
  if (!available) { showEmpty(els.bluetoothList, '等待电脑端蓝牙控制可用'); return; }
  if (enabled === false) { showEmpty(els.bluetoothList, '打开蓝牙后可连接已配对设备'); return; }
  if (!devices.length) { showEmpty(els.bluetoothList, '没有已配对设备'); return; }
  syncKeyed(els.bluetoothList, devices, (device) => `bt:${device.id}`, createBluetoothDevice, (row, device) => {
    row.dataset.target = device.id;
    row.dataset.connected = String(device.connected === true);
    row.querySelector('strong').textContent = device.name || '未命名蓝牙设备';
    row.querySelector('small').textContent = device.connected ? '已连接' : '已配对';
    const button = row.querySelector('.device-action');
    button.disabled = !available || enabled === false;
    button.dataset.connected = String(device.connected === true);
    button.textContent = device.connected ? '断开' : '连接';
    button.setAttribute('aria-label', `${device.connected ? '断开' : '连接'} ${device.name || '蓝牙设备'}`);
  });
}

function resetShutdownConfirm() {
  clearTimeout(confirmTimer);
  confirmUntil = 0;
  els.shutdownBtn.classList.remove('arming');
  els.shutdownHint.textContent = '连点两次确认 · 5 秒后关机';
}

function armOrConfirmShutdown() {
  if (els.shutdownBtn.disabled) return;
  if (Date.now() <= confirmUntil) {
    resetShutdownConfirm();
    sendAction(ID.SystemShutdown, {}, '已发送关机指令');
    return;
  }
  confirmUntil = Date.now() + 4000;
  els.shutdownBtn.classList.add('arming');
  els.shutdownHint.textContent = '再点一次确认关机';
  clearTimeout(confirmTimer);
  confirmTimer = setTimeout(resetShutdownConfirm, 4000);
}

function renderShutdown(connected) {
  els.shutdownBtn.disabled = !connected;
  if (!connected) resetShutdownConfirm();
}

function renderControls(state) {
  const audio = state?.audio ?? null;
  renderMaster(audio);
  renderOutputs(audio);
  renderSessions(audio);
  renderWifi(state?.wifi ?? null);
  renderBluetooth(state?.bluetooth ?? null);
  renderShutdown(state !== null);
}

// ---------------------------------------------------------------- PCs, dots and settings
function updateHeader() {
  const active = pcList.find((p) => p.id === activePcId);
  els.pcName.textContent = currentState?.host || switchingTo?.name || active?.name || (native ? '等待电脑' : '本机预览');
  const index = activePcIndex();
  els.pcPosition.textContent = index >= 0 && pcList.length ? `${index + 1} / ${pcList.length}` : '';
}

function renderDots() {
  const fragment = document.createDocumentFragment();
  pcList.forEach((pc) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'pc-dot';
    const active = pc.id === activePcId;
    button.classList.toggle('active', active);
    button.setAttribute('aria-current', String(active));
    button.setAttribute('aria-label', `${active ? '当前电脑：' : '切换到：'}${pc.name}`);
    button.title = pc.name;
    button.addEventListener('click', () => { if (!active) switchPc(pc); });
    fragment.append(button);
  });
  const settings = document.createElement('button');
  settings.type = 'button';
  settings.className = 'pc-dot settings-dot';
  settings.title = '设置';
  settings.setAttribute('aria-label', '打开设置');
  settings.innerHTML = icon('settings');
  settings.addEventListener('click', openSettings);
  fragment.append(settings);
  els.pcDots.replaceChildren(fragment);
}

function renderSettings() {
  const fragment = document.createDocumentFragment();
  if (!pcList.length) {
    const empty = document.createElement('div');
    empty.className = 'list-empty';
    empty.textContent = native ? '还没有配对电脑。点下面按钮扫描，或粘贴配对链接。' : '本机预览模式：手机配对在电脑端设置页完成。';
    fragment.append(empty);
  }
  pcList.forEach((pc) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'settings-pc' + (pc.id === activePcId ? ' selected' : '');
    button.innerHTML = `<span class="pc-icon">${icon('monitor')}</span><span class="settings-pc-name"></span><small></small>`;
    button.querySelector('.settings-pc-name').textContent = pc.name;
    button.querySelector('small').textContent = pc.id === activePcId ? '当前' : '切换';
    button.addEventListener('click', () => { closeSettings(); if (pc.id !== activePcId) switchPc(pc); });
    fragment.append(button);
  });
  els.settingsPcList.replaceChildren(fragment);
  els.connectionSettingsBtn.hidden = typeof window.Android?.connectionSettings !== 'function';
  els.localSettingsLink.hidden = native;
}

function openSettings() {
  refreshPcs();
  renderSettings();
  settingsOpen = true;
  gesture = null;
  els.settingsDrawer.hidden = false;
  els.settingsClose.focus({ preventScroll: true });
}

function closeSettings() {
  settingsOpen = false;
  els.settingsDrawer.hidden = true;
}

function switchPc(pc) {
  if (!pc || pc.id === activePcId || switchingTo) return;
  switchingTo = pc;
  // Clear before asking the native shell to switch/reload: the next frame must never show the old computer's values.
  currentState = null;
  lastStateAt = 0;
  activePcId = pc.id;
  for (const item of pcList) item.active = item.id === pc.id;
  pageIndex = READING_PAGE;
  resetShutdownConfirm();
  setConnection('connecting', '正在切换电脑…');
  renderAll();
  showToast(`切换到 ${pc.name}`);
  setTimeout(() => {
    bridgeCall('selectPc', pc.id);
    switchingTo = null;
    updateHeader();
    renderDots();
  }, 300);
}

// ---------------------------------------------------------------- state and transport
function renderAll() {
  updateHeader();
  renderReadings(currentState?.pc ?? null);
  renderControls(currentState);
  renderDots();
  applyPage();
}

function clearLiveState() {
  currentState = null;
  lastStateAt = 0;
  resetShutdownConfirm();
}

function markOffline(text) {
  clearLiveState();
  setConnection('offline', text);
  renderAll();
}

function receiveState(raw) {
  let state;
  try { state = typeof raw === 'string' ? JSON.parse(raw) : raw; }
  catch { return; }
  if (!state || typeof state !== 'object') return;
  if (activePcId && state.pcId !== activePcId) return;
  if (!activePcId && native) {
    const active = pcList.find((p) => p.active);
    if (active) activePcId = active.id;
    if (active && state.pcId !== active.id) return;
  }
  if (state.contractVersion !== TABLE_VERSION || state.cfgVersion !== CFG_VERSION) {
    markOffline('版本不匹配，请同步更新两端');
    return;
  }
  currentState = state;
  lastStateAt = Date.now();
  setConnection('online', '已连接');
  renderAll();
}

async function refreshState() {
  if (document.hidden) return false;
  try {
    const response = await fetch(API + '/state', { cache: 'no-store', headers: { ...PANEL_HEADERS, 'X-PhoneBox-Timeout': '3500' } });
    if (!response.ok) return false;
    const state = await response.json();
    if (!currentState && response.ok) receiveState(state);
    else if (currentState) {
      // A poke frame may already have arrived with the same snapshot; applying it again is harmless and idempotent.
      if (state.ts >= currentState.ts) receiveState(state);
    }
    return true;
  } catch { return false; }
}

async function sendAction(id, inputs = {}, successText = '') {
  const params = new URLSearchParams();
  if (inputs.value !== undefined && inputs.value !== null) params.set('value', String(inputs.value));
  if (inputs.target !== undefined && inputs.target !== null) params.set('target', String(inputs.target));
  const query = params.toString();
  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 5000);
  try {
    const response = await fetch(`${API}/run/${id}${query ? '?' + query : ''}`, {
      method: 'POST', cache: 'no-store', signal: controller.signal,
      headers: { ...PANEL_HEADERS, 'X-PhoneBox-Timeout': '5000' },
    });
    const body = await response.json().catch(() => ({}));
    if (!response.ok || body.ok !== true) {
      showToast(errorText(body.error, response.status), true);
      await refreshState();
      return false;
    }
    if (successText) showToast(successText);
    await refreshState(); // also covers a stream still opening; the server's poke covers live streams
    return true;
  } catch (error) {
    showToast(error?.name === 'AbortError' ? '电脑没有及时回应，请再试一次。' : '操作没有送达电脑，请检查连接。', true);
    return false;
  } finally { clearTimeout(timeout); }
}

// Native Android shell owns the single live stream and delivers it through window.onAgentStream.
window.onAgentStream = (event, data) => {
  if (event === 'state') receiveState(data);
  else if (event === 'open') {
    if (!currentState) setConnection('connecting', '已连接，等待状态…');
    refreshState();
  } else if (event === 'close') {
    if (!document.hidden) markOffline('连接中断，正在重连…');
  }
};

let source = null;
let reopenTimer = 0;
let fallbackTimer = 0;
let browserWanted = false;

function stopFallback() { clearInterval(fallbackTimer); fallbackTimer = 0; }
function startFallback() {
  if (fallbackTimer || native) return;
  fallbackTimer = setInterval(() => { if (!document.hidden) refreshState(); }, 1000);
}
function stopBrowserStream() {
  browserWanted = false;
  clearTimeout(reopenTimer); reopenTimer = 0;
  stopFallback();
  if (source) { source.close(); source = null; }
}
function openBrowserStream() {
  if (native || !browserWanted || document.hidden || source) return;
  try {
    source = new EventSource(API + '/stream');
    source.addEventListener('state', (event) => receiveState(event.data));
    source.onopen = () => {
      stopFallback();
      if (!currentState) setConnection('connecting', '已连接，等待状态…');
    };
    source.onerror = () => {
      if (!browserWanted) return;
      if (source) { source.close(); source = null; }
      markOffline('连接中断，正在重连…');
      startFallback();
      clearTimeout(reopenTimer);
      reopenTimer = setTimeout(openBrowserStream, 1500);
    };
  } catch {
    markOffline('连接中断，正在重连…');
    startFallback();
    reopenTimer = setTimeout(openBrowserStream, 1500);
  }
}

// ---------------------------------------------------------------- page switch and gestures
function applyPage(animate = false) {
  pageIndex = clampPage(pageIndex);
  if (!animate) pages.style.transition = 'none';
  app.dataset.page = String(pageIndex);
  pages.style.transform = `translateX(-${pageIndex * 50}%)`;
  if (!animate) { void pages.offsetWidth; pages.style.transition = ''; }
  for (const [index, tab] of [[READING_PAGE, els.tabReadings], [CONTROL_PAGE, els.tabControls]]) {
    tab.setAttribute('aria-selected', String(index === pageIndex));
    tab.tabIndex = index === pageIndex ? 0 : -1;
  }
  els.readingsPage.setAttribute('aria-hidden', String(pageIndex !== READING_PAGE));
  els.controlsPage.setAttribute('aria-hidden', String(pageIndex !== CONTROL_PAGE));
}

function goPage(next, animate = true) {
  const target = clampPage(next);
  if (target === pageIndex) return;
  pageIndex = target;
  applyPage(animate);
}

let gesture = null;
function gestureOwned(target) {
  return target instanceof Element && !!target.closest('button,input,textarea,select,a,label,[role="slider"],[data-no-swipe]');
}
function finishGesture(x, y) {
  const g = gesture;
  gesture = null;
  if (!g || settingsOpen) return;
  const d = decideSwipe({
    dx: x - g.x, dy: y - g.y, dt: Date.now() - g.at, page: pageIndex,
    pcIndex: activePcIndex(), pcCount: pcList.length, allowVertical: g.allowVertical,
  });
  if (d.type === 'page') goPage(d.page);
  else if (d.type === 'pc' && d.index >= 0 && d.index < pcList.length) switchPc(pcList[d.index]);
}
app.addEventListener('touchstart', (event) => {
  if (settingsOpen || event.touches.length !== 1) { gesture = null; return; }
  const touch = event.touches[0];
  const target = event.target;
  if (gestureOwned(target)) { gesture = null; return; }
  gesture = {
    x: touch.clientX, y: touch.clientY, lastX: touch.clientX, lastY: touch.clientY, at: Date.now(),
    // Up/down inside the control page belongs to scrolling; left/right still turns the page there.
    allowVertical: !(target instanceof Element && !!target.closest('.controls-scroll')),
  };
}, { passive: true });
app.addEventListener('touchmove', (event) => {
  if (!gesture || event.touches.length !== 1) return;
  gesture.lastX = event.touches[0].clientX;
  gesture.lastY = event.touches[0].clientY;
}, { passive: true });
app.addEventListener('touchend', (event) => {
  if (!gesture || !event.changedTouches?.length) { gesture = null; return; }
  const touch = event.changedTouches[0];
  finishGesture(touch.clientX, touch.clientY);
}, { passive: true });
app.addEventListener('touchcancel', (event) => {
  if (!gesture) return;
  const g = gesture;
  // A system back gesture beginning at a screen edge belongs to Android, not to this pager.
  if (g.x < 24 || g.x > window.innerWidth - 24) { gesture = null; return; }
  const touch = event.changedTouches?.length === 1 ? event.changedTouches[0] : null;
  finishGesture(touch && Number.isFinite(touch.clientX) ? touch.clientX : g.lastX,
    touch && Number.isFinite(touch.clientY) ? touch.clientY : g.lastY);
}, { passive: true });

// A control keeps the finger until pointerup; state frames arriving meanwhile update only what is not being dragged.
app.addEventListener('pointerdown', (event) => {
  if (event.target instanceof Element && event.target.closest('input,button')) heldControl = event.target;
}, { passive: true });
function releaseControl() {
  if (!heldControl) return;
  heldControl = null;
}
window.addEventListener('pointerup', releaseControl, { passive: true });
window.addEventListener('pointercancel', releaseControl, { passive: true });

// ---------------------------------------------------------------- static event wiring
els.tabReadings.addEventListener('click', () => goPage(READING_PAGE));
els.tabControls.addEventListener('click', () => goPage(CONTROL_PAGE));
els.masterMuteBtn.addEventListener('click', () => { if (!els.masterMuteBtn.disabled) sendAction(ID.MasterMute); });
els.volumeDownBtn.addEventListener('click', () => { if (!els.volumeDownBtn.disabled) sendAction(ID.MasterVolumeDown); });
els.volumeUpBtn.addEventListener('click', () => { if (!els.volumeUpBtn.disabled) sendAction(ID.MasterVolumeUp); });
els.masterVolume.addEventListener('input', () => {
  const value = Number(els.masterVolume.value);
  els.masterVolumeValue.textContent = String(value);
  els.masterVolume.style.setProperty('--fill', `${value}%`);
});
els.masterVolume.addEventListener('change', () => {
  sendAction(ID.MasterVolume, { value: Number(els.masterVolume.value) });
});
els.wifiToggle.addEventListener('click', () => {
  const action = Number(els.wifiToggle.dataset.actionId);
  if (Number.isInteger(action) && action > 0) sendAction(action);
});
els.wifiDisconnectBtn.addEventListener('click', () => { if (!els.wifiDisconnectBtn.disabled) sendAction(ID.WifiDisconnect); });
els.bluetoothToggle.addEventListener('click', () => {
  const action = Number(els.bluetoothToggle.dataset.actionId);
  if (Number.isInteger(action) && action > 0) sendAction(action);
});
els.shutdownBtn.addEventListener('click', armOrConfirmShutdown);
els.settingsClose.addEventListener('click', closeSettings);
els.settingsDrawer.addEventListener('click', (event) => {
  if (event.target instanceof Element && event.target.closest('[data-close-settings]')) closeSettings();
});
els.connectionSettingsBtn.addEventListener('click', () => {
  closeSettings();
  bridgeCall('connectionSettings');
});
document.addEventListener('keydown', (event) => {
  if (event.key === 'Escape' && !els.settingsDrawer.hidden) closeSettings();
  if (!settingsOpen && (event.key === 'ArrowLeft' || event.key === 'ArrowRight')) {
    if (event.target instanceof Element && event.target.closest('input'))
      return;
    goPage(pageIndex + (event.key === 'ArrowRight' ? 1 : -1));
  }
});

document.addEventListener('visibilitychange', () => {
  if (document.hidden) {
    if (!native) stopBrowserStream();
    clearLiveState();
    setConnection('paused', '已暂停 · 熄屏停流');
    renderAll();
  } else if (!native) {
    clearLiveState();
    setConnection('connecting', '正在连接…');
    renderAll();
    browserWanted = true;
    reopenTimer = setTimeout(openBrowserStream, 300);
  } else {
    refreshPcs();
    clearLiveState();
    setConnection('connecting', '正在重连…');
    renderAll();
  }
});
window.addEventListener('pagehide', () => { if (!native) stopBrowserStream(); });

setInterval(() => {
  if (document.hidden) return;
  if (currentState && Date.now() - lastStateAt > 3500) {
    markOffline('状态超时，正在重连…');
    if (!native) {
      if (source) { source.close(); source = null; }
      browserWanted = true;
      startFallback();
      clearTimeout(reopenTimer);
      reopenTimer = setTimeout(openBrowserStream, 300);
    }
  }
}, 1000);

// ---------------------------------------------------------------- boot
refreshPcs();
activePcId = pcList.find((p) => p.active)?.id || activePcId;
if (native) {
  setConnection('connecting', '正在连接…');
  renderAll();
  refreshState();
} else {
  setConnection('connecting', '正在连接…');
  renderAll();
  browserWanted = true;
  reopenTimer = setTimeout(openBrowserStream, 0);
}
