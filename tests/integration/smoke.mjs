#!/usr/bin/env node
// End-to-end smoke against a running agent. It never invokes a successful hardware-changing action.
// Required env: PHONEBOX_CONFIG = the config.json that the running agent uses.
// Optional env: PHONEBOX_LOCAL = http://127.0.0.1:18965, PHONEBOX_LAN_PORT = 18966.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import https from 'node:https';

const configPath = process.env.PHONEBOX_CONFIG;
assert.ok(configPath, 'PHONEBOX_CONFIG is required');
const local = process.env.PHONEBOX_LOCAL || 'http://127.0.0.1:18965';
const lanPort = Number(process.env.PHONEBOX_LAN_PORT || 18966);
const readConfig = () => JSON.parse(readFileSync(configPath, 'utf8'));

const lanRequest = (method, path, headers = {}, body = null) => new Promise((resolve, reject) => {
  const req = https.request({ host: '127.0.0.1', port: lanPort, method, path, headers, rejectUnauthorized: false }, (res) => {
    const chunks = [];
    res.on('data', (chunk) => chunks.push(chunk));
    res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, text: Buffer.concat(chunks).toString('utf8') }));
  });
  req.on('error', reject);
  if (body !== null) req.write(body);
  req.end();
});

async function localRequest(method, path) {
  const response = await fetch(local + path, { method, cache: 'no-store' });
  return { status: response.status, headers: response.headers, text: await response.text() };
}

const post = (path, token, rawBody = null) => lanRequest('POST', path, {
  ...(token ? { Authorization: 'Bearer ' + token } : {}),
  ...(rawBody ? { 'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(rawBody) } : {}),
}, rawBody);
const get = (path, token) => lanRequest('GET', path, token ? { Authorization: 'Bearer ' + token } : {});

// 1. Local settings page + embedded phone preview are served, and the old public/update routes are absent.
const settings = await localRequest('GET', '/');
assert.equal(settings.status, 200);
assert.match(settings.headers.get('content-type'), /text\/html/);
assert.doesNotMatch(settings.text, /appQr|app\/apk|github\.com|GitHub every 6 hours/i);
assert.equal((await localRequest('GET', '/panel/')).status, 200);
assert.match((await localRequest('GET', '/panel/app.js')).text, /onAgentStream/);
for (const removed of ['/api/config', '/api/update', '/api/app/apk']) {
  assert.equal((await localRequest(removed.startsWith('/api/app') ? 'POST' : 'GET', removed)).status, 404, removed + ' must be gone');
}

// 2. Start a real five-minute code; QR is local SVG, link is custom-scheme query only, no installer QR.
const started = await localRequest('POST', '/api/pair/start');
assert.equal(started.status, 200);
const pair = JSON.parse(started.text);
assert.equal(pair.enabled, true);
assert.match(pair.link, /^phonebox:\/\/pair\?v=1&pc=/);
assert.doesNotMatch(pair.link, /https?:|github|#/i);
assert.ok(pair.qr.startsWith('<svg'));
assert.equal('appQr' in pair, false);
assert.equal('app' in pair, false);
const pairFingerprint = /[?&]fp=([0-9a-f]{64})/.exec(pair.link)?.[1];
assert.ok(pairFingerprint);
assert.equal(pair.check, (pairFingerprint.slice(0, 4) + ' ' + pairFingerprint.slice(4, 8)).toUpperCase());
assert.ok(pair.expiresAt - Date.now() <= 5 * 60_000 && pair.expiresAt - Date.now() > 4 * 60_000);

// 3. LAN port demands TLS + the paired token. The claim itself is the one unauthenticated exception.
assert.equal((await get('/api/state')).status, 403);
assert.equal((await post('/api/pair/claim', null, '{"code":"not-the-code"}')).status, 403);
const pairingCode = pair.link.split('&c=')[1];
const freshClaim = await post('/api/pair/claim', null, '{"code":"' + pairingCode + '"}');
assert.equal(freshClaim.status, 200);
const pairing = JSON.parse(freshClaim.text);
assert.match(pairing.fingerprint, /^[0-9a-f]{64}$/);
assert.equal(pairing.port, lanPort);
assert.equal(pairing.enabled, true);
// The same one-time code cannot be replayed after it was consumed.
assert.equal((await post('/api/pair/claim', null, '{"code":"' + pairingCode + '"}')).status, 403);
const token = pairing.token;
assert.equal(token, readConfig().lan.token);
assert.equal(pairing.fingerprint, JSON.parse((await localRequest('GET', '/api/lan')).text).fingerprint);

// 4. One authenticated frame carries readings and all control state together, without update/widget fields.
const stateResponse = await get('/api/state', token);
assert.equal(stateResponse.status, 200);
const state = JSON.parse(stateResponse.text);
assert.equal(state.contractVersion, 1);
assert.equal(state.cfgVersion, '1');
assert.equal(state.pcId, pairing.fingerprint);
assert.ok(state.pc.cells.length > 0 && state.pc.cells.every((c) => Number.isInteger(c.id) && 'value' in c));
assert.ok('audio' in state && 'wifi' in state && 'bluetooth' in state);
assert.equal('update' in state, false);
assert.equal('widgets' in state, false);
for (const path of ['/api/config', '/api/update', '/api/app/apk', '/api/pair/start', '/api/lan']) {
  assert.equal((await get(path, token)).status, 403, path + ' is not a phone path');
}

// 5. Only numeric ids reach the executor; invalid input does not touch audio. No successful hardware action is sent here.
assert.equal((await post('/api/run/987654', token)).status, 404);
assert.equal((await post('/api/run/101?value=101', token)).status, 400);
assert.equal((await post('/api/run/101?value=not-a-number', token)).status, 400);

// 6. SSE sends the same shape. Rotating the local token ends the live stream and rejects the old credential.
const streamResult = await new Promise((resolve, reject) => {
  let gotState = false;
  const req = https.get({ host: '127.0.0.1', port: lanPort, path: '/api/stream', headers: { Authorization: 'Bearer ' + token }, rejectUnauthorized: false }, (res) => {
    assert.equal(res.statusCode, 200);
    assert.match(res.headers['content-type'], /text\/event-stream/);
    let buffer = '';
    let frame = null;
    res.setEncoding('utf8');
    res.on('data', (chunk) => {
      buffer += chunk;
      const match = /event: state\ndata: ([^\n]+)\n\n/.exec(buffer);
      if (match && !frame) {
        gotState = true;
        frame = JSON.parse(match[1]);
        resolve({ frame, done: rotateWhileOpen(req, res) });
      }
    });
    res.on('error', () => {});
  });
  req.on('error', (error) => { if (error.code !== 'ECONNRESET') reject(error); });
  setTimeout(() => { if (!gotState) reject(new Error('SSE did not send a state frame')); }, 5000);
});
assert.equal(streamResult.frame.contractVersion, 1);
assert.equal(streamResult.frame.pc.cells.length, state.pc.cells.length);
const closed = await streamResult.done;
assert.equal(closed, true, 'token rotation must close the existing SSE connection');
assert.equal((await get('/api/state', token)).status, 403);
const newToken = readConfig().lan.token;
assert.notEqual(newToken, token);
assert.equal((await get('/api/state', newToken)).status, 200);

function rotateWhileOpen(req, res) {
  return new Promise((resolve) => {
    let ended = false;
    const timer = setTimeout(() => { if (!ended) { ended = true; req.destroy(); resolve(false); } }, 3500);
    res.on('end', () => { if (!ended) { ended = true; clearTimeout(timer); resolve(true); } });
    res.on('close', () => {
      if (!ended) { ended = true; clearTimeout(timer); resolve(true); }
    });
    localRequest('POST', '/api/lan/rotate').then((r) => assert.equal(r.status, 200));
  });
}

console.log(JSON.stringify({
  ok: true, steps: ['local shell', 'pair QR/link', 'token claim once', 'LAN allowlist', 'same-trip state', 'numeric run validation', 'SSE close and token rotation'],
  pcCells: state.pc.cells.length, sampledAt: state.pc.sampledAt, contractVersion: state.contractVersion,
}, null, 2));
