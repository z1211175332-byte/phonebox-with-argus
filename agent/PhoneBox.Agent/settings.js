'use strict';
const $ = (id) => document.getElementById(id);
let active = null;
let timer = 0;
let poll = 0;
let busy = false;

async function request(path, method = 'GET') {
  const response = await fetch(path, { method, cache: 'no-store', headers: { 'Accept': 'application/json' } });
  const body = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(body.error || ('HTTP ' + response.status));
  return body;
}

function stopPairing(cancel) {
  clearInterval(timer);
  clearInterval(poll);
  timer = 0; poll = 0;
  if (cancel && active?.attempt) fetch('/api/pair/cancel?attempt=' + encodeURIComponent(active.attempt), { method: 'POST' }).catch(() => {});
}

function tick() {
  if (!active) return;
  const left = Math.max(0, active.expiresAt - Date.now());
  const m = Math.floor(left / 60000);
  const s = Math.floor(left / 1000) % 60;
  $('pairCountdown').textContent = left > 0 ? `有效时间 ${m}:${String(s).padStart(2, '0')} · 等待手机扫码` : '配对码已过期，请重新生成';
  $('qrShell').classList.toggle('expired', left <= 0);
  if (left <= 0 && poll) { clearInterval(poll); poll = 0; }
}

async function checkClaims() {
  if (!active || busy) return;
  try {
    const status = await request('/api/pair/status');
    if (!active) return;
    if (status.claims > active.claims) {
      $('pairStatus').textContent = '✓ 手机已完成配对，可以使用局域网控制台了。';
      $('pairCountdown').textContent = '这台手机已取得配对令牌';
      $('qrShell').classList.add('expired');
      stopPairing(false);
    }
  } catch { /* keep the countdown going; the next poll can succeed */ }
}

async function startPairing() {
  if (busy) return;
  busy = true;
  $('pairBtn').disabled = true;
  stopPairing(true);
  try {
    const r = await request('/api/pair/start', 'POST');
    if (!r.enabled) {
      active = null;
      $('pairBox').hidden = true;
      $('pairEmpty').hidden = false;
      $('pairEmpty').textContent = '局域网监听未启用：请确认配置中的 lan.enabled 为 true、端口未冲突，然后重启 Agent。';
      return;
    }
    active = r;
    $('pairEmpty').hidden = true;
    $('pairBox').hidden = false;
    $('pairPc').textContent = r.pc;
    $('pairAddress').textContent = `${r.hosts.join(' / ') || '未检测到私有 LAN 地址'} · :${r.port}`;
    $('pairCheck').textContent = r.check;
    $('pairLink').value = r.link;
    $('pairQr').src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(r.qr);
    $('pairStatus').textContent = '';
    $('qrShell').classList.remove('expired');
    tick();
    timer = setInterval(tick, 250);
    poll = setInterval(checkClaims, 1000);
  } catch (e) {
    $('pairStatus').textContent = '生成失败：' + e.message;
  } finally {
    busy = false;
    $('pairBtn').disabled = false;
  }
}

async function copyLink() {
  const field = $('pairLink');
  try {
    await navigator.clipboard.writeText(field.value);
    $('pairStatus').textContent = '已复制配对链接';
  } catch {
    field.focus(); field.select();
    $('pairStatus').textContent = '请按 Ctrl+C 复制已选中的链接';
  }
}

async function rotateToken() {
  if (!window.confirm('确定解绑全部手机吗？已配对的手机会立即失去访问权限，需要重新扫码。')) return;
  try {
    await request('/api/lan/rotate', 'POST');
    stopPairing(false);
    active = null;
    $('pairBox').hidden = true;
    $('pairEmpty').hidden = false;
    $('pairEmpty').textContent = '配对令牌已更换；旧手机的连接已经断开。';
  } catch (e) { window.alert('解绑失败：' + e.message); }
}

async function loadInfo() {
  try {
    const info = await request('/api/lan');
    $('lanBadge').textContent = info.enabled ? '● 局域网已开启' : '○ 局域网未开启';
    $('lanBadge').className = 'badge ' + (info.enabled ? 'ok' : 'bad');
    $('lanHosts').textContent = info.hosts?.length ? info.hosts.join('  ·  ') : '未检测到私有 LAN 地址（可在配置 extraHosts 中补一个）';
    $('lanPort').textContent = String(info.port);
    $('lanFingerprint').textContent = info.fingerprint || '—';
    $('lanNote').textContent = info.enabled
      ? '手机与电脑须在同一局域网。此页面只在 127.0.0.1 本机开放。'
      : (info.configured ? '局域网配置已开启，但当前进程没有可用的 HTTPS 监听端口。' : '局域网监听已关闭。把配置里的 lan.enabled 改为 true 并重启 Agent 即可开启。');
    $('pairBtn').disabled = !info.enabled;
  } catch (e) {
    $('lanBadge').textContent = '无法连接 Agent';
    $('lanBadge').className = 'badge bad';
    $('lanNote').textContent = e.message;
  }
}

$('pairBtn').addEventListener('click', startPairing);
$('copyBtn').addEventListener('click', copyLink);
$('cancelBtn').addEventListener('click', () => {
  stopPairing(true);
  active = null;
  $('pairBox').hidden = true;
  $('pairEmpty').hidden = false;
  $('pairEmpty').textContent = '已取消。需要时再生成新的配对链接。';
});
$('rotateBtn').addEventListener('click', rotateToken);
window.addEventListener('pagehide', () => { stopPairing(false); });
loadInfo();
