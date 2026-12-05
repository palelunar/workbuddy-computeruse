import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { createInterface } from 'node:readline';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

const suite = 'workbuddy';
const real = process.argv.includes('--desktop');
const entry = fileURLToPath(new URL('../marketplace/plugins/workbuddy-computer-use/engine/server.mjs', import.meta.url));
const runtime = spawn(process.execPath, [entry], { stdio: ['pipe', 'pipe', 'inherit'], windowsHide: true });
const queue = new Map();
let id = 0;
let window;
let target;
const messages = createInterface({ input: runtime.stdout });
messages.on('line', line => {
  const response = JSON.parse(line);
  queue.get(response.id)?.(response);
});

function request(method, params = {}) {
  const requestId = ++id;
  return new Promise((resolveRequest, reject) => {
    const timer = setTimeout(() => { queue.delete(requestId); reject(new Error('Timed out: ' + method)); }, 46000);
    queue.set(requestId, response => {
      clearTimeout(timer);
      queue.delete(requestId);
      if (response.error) reject(new Error(response.error.message));
      else resolveRequest(response.result);
    });
    runtime.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: requestId, method, params }) + '\n');
  });
}
async function call(name, args = {}, ok = true) {
  const result = await request('tools/call', { name: 'wcu_' + name, arguments: args });
  const data = JSON.parse(result.content.find(item => item.type === 'text').text);
  assert.equal(!result.isError, ok, JSON.stringify(data));
  return { data, image: result.content.find(item => item.type === 'image') };
}

function control(tree, name) {
  if (!tree) return undefined;
  if (tree.name === name) return tree;
  for (const child of tree.children ?? []) {
    const match = control(child, name);
    if (match) return match;
  }
}

try {
  const hello = await request('initialize', {
    clientInfo: { name: 'desktop-bridge-smoke', version: '1' }, capabilities: {}, protocolVersion: '2025-03-26',
  });
  assert.equal(hello.serverInfo.name, suite + '-computer-use');
  const { tools } = await request('tools/list');
  assert.equal(tools.length, suite === 'antigravity' ? 26 : 25);
  const { data: health } = await call('health');
  assert.equal(health.uiAutomation, true);
  assert.ok(Array.isArray(health.displays));
  await call('click', { x: 15, y: 15 }, false);
  console.log(suite + ': MCP handshake, tool inventory, backend health, target validation passed.');

  if (real) {
    assert.ok(health.interactiveDesktop, 'An interactive Windows desktop is required.');
    const title = 'Computer Use test fixture ' + process.pid;
    window = spawn('powershell.exe', ['-NoProfile', '-WindowStyle', 'Hidden', '-ExecutionPolicy', 'Bypass', '-STA', '-File',
      fileURLToPath(new URL('./desktop-fixture.ps1', import.meta.url)), title],
    { stdio: ['ignore', 'pipe', 'inherit'] });
    const states = createInterface({ input: window.stdout });
    const [ready] = await once(states, 'line', { signal: AbortSignal.timeout(15000) });
    assert.equal(ready, 'ready');
    for (let attempt = 0; attempt < 12 && !target; attempt++) {
      const { data } = await call('list_windows', { query: title });
      const match = data.windows.find(candidate => candidate.processId === window.pid && candidate.name === title);
      if (match) target = { nativeWindowHandle: match.nativeWindowHandle, processId: match.processId };
      else await delay(125);
    }
    assert.ok(target, 'Test fixture must be enumerable.');
    await call('screenshot', { ...target, processId: target.processId + 1 }, false);
    const before = await call('snapshot', target);
    assert.equal(before.image?.mimeType, 'image/png');
    assert.equal(Buffer.from(before.image.data, 'base64').subarray(0, 8).toString('hex'), '89504e470d0a1a0a');
    const edit = control(before.data.tree, 'Fixture input');
    const button = control(before.data.tree, 'Apply test');
    assert.ok(edit?.id && button?.id);
    if (suite === 'antigravity') {
      const { data } = await call('batch', {
        ...target,
        actions: [
          { tool: 'set_value', args: { elementId: edit.id, value: '中文 Desktop test' } },
          { tool: 'invoke', args: { elementId: button.id } },
        ],
        verifyElementId: edit.id,
      });
      assert.equal(data.steps.length, 2);
      assert.equal(data.verificationElement.value, '中文 Desktop test');
    } else {
      await call('focus', { ...target, elementId: edit.id });
      await call('type_text', { ...target, text: '中文 Desktop test', method: 'sendinput' });
      await call('invoke', { ...target, elementId: button.id });
    }
    const after = await call('snapshot', target);
    assert.ok(control(after.data.tree, 'Applied: 中文 Desktop test'), 'Result control did not match input.');
    assert.notEqual(after.image.data, before.image.data);
    const { data: ocr } = await call('ocr', { ...target, query: 'Desktop test' });
    assert.ok(ocr.matched.length > 0, 'OCR must read text in the tested window: ' + ocr.text);
    console.log(suite + ': scoped PNG, UIA controls, Chinese input, OCR and result verification passed.');
  }
} finally {
  if (window && window.exitCode === null) window.kill();
  messages.close();
  runtime.stdin.end();
  if (runtime.exitCode === null) {
    try { await once(runtime, 'exit', { signal: AbortSignal.timeout(5000) }); }
    catch { runtime.kill(); }
  }
}
