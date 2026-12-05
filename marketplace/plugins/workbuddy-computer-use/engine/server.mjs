import { readFileSync } from 'node:fs';
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';
import { definitions, validate, validateTarget } from './tools.mjs';

const profile = JSON.parse(readFileSync(new URL('./profile.json', import.meta.url), 'utf8'));
const version = '2.0.0';
const preferences = process.env.WCU_SETTINGS_JSON ? JSON.parse(process.env.WCU_SETTINGS_JSON) : {};
const childEnvironment = { ...process.env };
if (typeof preferences.indicatorText === 'string') {
  childEnvironment.DESKTOP_BRIDGE_INDICATOR = preferences.indicatorText.replace(/[\\r\\n\\x00-\\x1f]/g, ' ').slice(0, 100);
}
if (preferences.indicatorPosition === 'bottom') childEnvironment.DESKTOP_BRIDGE_INDICATOR_POSITION = 'bottom';

class LocalDesktop {
  #worker;
  #pending;

  #start() {
    const script = fileURLToPath(new URL('./native/worker.ps1', import.meta.url));
    const worker = spawn('powershell.exe', ['-NoLogo', '-NoProfile', '-ExecutionPolicy',
      'Bypass', '-STA', '-File', script, '-Product', profile.product],
    { windowsHide: true, stdio: ['pipe', 'pipe', 'inherit'], env: childEnvironment });
    this.#worker = worker;
    createInterface({ input: worker.stdout }).on('line', line => {
      if (this.#worker !== worker || !this.#pending) return;
      try {
        const result = JSON.parse(line);
        this.#pending.finish(result.ok ? null : new Error(result.error), result);
      } catch (error) {
        this.#pending?.finish(error);
        this.close();
      }
    });
    const unexpected = error => {
      if (this.#worker !== worker) return;
      this.#worker = undefined;
      this.#pending?.finish(error);
    };
    worker.on('error', unexpected);
    worker.stdin.on('error', unexpected);
    worker.on('exit', code => unexpected(new Error('Windows backend stopped with code ' + code)));
    return worker;
  }

  request(action, args, signal) {
    signal?.throwIfAborted();
    const worker = this.#worker ?? this.#start();
    return new Promise((resolve, reject) => {
      const finish = (error, value) => {
        clearTimeout(timer);
        signal?.removeEventListener('abort', stop);
        this.#pending = undefined;
        if (error) reject(error);
        else resolve(value);
      };
      const stop = () => {
        finish(signal.reason);
        this.close();
      };
      const timer = setTimeout(() => {
        finish(new Error('Windows backend timed out'));
        this.close();
      }, 42000);
      this.#pending = { finish };
      signal?.addEventListener('abort', stop, { once: true });
      worker.stdin.write(JSON.stringify({ action, args }) + '\n');
    });
  }

  close() {
    const worker = this.#worker;
    if (!worker) return;
    this.#worker = undefined;
    this.#pending?.finish(new Error('Windows backend closed'));
    worker.stdin.end();
    const timeout = setTimeout(() => worker.kill(), 500);
    timeout.unref();
    worker.once('exit', () => clearTimeout(timeout));
  }
}

const desktop = new LocalDesktop();
const all = new Map(definitions(profile).map(tool => [tool.name, tool]));
const simple = ['health', 'list_windows', 'launch_app', 'snapshot', 'accessibility_tree', 'click', 'set_value',
  'type_text', 'keypress', 'ocr'].map(name => 'wcu_' + name);
const canonical = name => name.startsWith('wcu_') ? name : 'wcu_' + name;
const mode = process.env.WCU_TOOL_MODE ?? 'full';
const configured = process.env.WCU_ENABLED_TOOLS ? JSON.parse(process.env.WCU_ENABLED_TOOLS).map(canonical) : [...all.keys()];
const permitted = new Set(configured.filter(name => all.has(name)));
permitted.add('wcu_tools');
let enabled = new Set(mode === 'lazy' ? ['wcu_tools'] :
  [...permitted].filter(name => mode !== 'lite' || simple.includes(name) || name === 'wcu_tools'));

function reply(message) {
  process.stdout.write(JSON.stringify({ jsonrpc: '2.0', ...message }) + '\n');
}

async function runBatch(args, signal) {
  const target = {
    nativeWindowHandle: args.nativeWindowHandle,
    processId: args.processId,
    ...(args.windowTitle ? { windowTitle: args.windowTitle } : {}),
  };
  const actions = args.actions.map(({ tool, args: fields = {}, delayMs }) => {
    const key = canonical(tool);
    if (!permitted.has(key)) throw new Error('Tool disabled: ' + key);
    if (Object.keys(target).some(property => Object.hasOwn(fields, property)))
      throw new Error('Batch actions must use the batch window');
    const stepArgs = tool === 'wait' ? fields : { ...target, ...fields };
    if (args.activate !== undefined && ['focus', 'type_text', 'keypress', 'click', 'double_click',
      'move', 'scroll', 'drag'].includes(tool)) stepArgs.activate ??= args.activate;
    validate(stepArgs, all.get(key).inputSchema, tool);
    validateTarget(tool, stepArgs);
    return { tool, stepArgs, delayMs };
  });

  const steps = [];
  let failure;
  let verificationElement;
  await desktop.request('begin', target, signal);
  try {
    for (const [index, { tool, stepArgs, delayMs }] of actions.entries()) {
      signal.throwIfAborted();
      try {
        steps.push({ index, tool, ...await desktop.request(tool, stepArgs, signal) });
      } catch (error) {
        const message = error.message;
        steps.push({ index, tool, ok: false, error: message });
        if (args.stopOnError !== false || signal.aborted || message.includes('STOPPED_BY_USER')) {
          failure = message;
          break;
        }
      }
      if (delayMs && index + 1 < actions.length) await delay(delayMs, undefined, { signal });
    }
    if (!failure && args.verifyElementId) {
      try {
        const result = await desktop.request('element_info', { ...target, elementId: args.verifyElementId }, signal);
        verificationElement = result.element;
      } catch (error) {
        verificationElement = { ok: false, error: error.message };
      }
    }
    return { ok: !failure, steps, aborted: Boolean(failure), error: failure, verificationElement };
  } finally {
    if (!signal.aborted) await desktop.request('end', {}).catch(() => desktop.close());
  }
}

async function callTool(params, signal) {
  try {
    const { name, arguments: args = {} } = params;
    if (!enabled.has(name)) throw new Error('Tool unavailable: ' + name);
    const action = name.slice(4);
    validate(args, all.get(name).inputSchema, name);
    validateTarget(action, args);
    let result;
    if (action === 'tools') {
      if (args.enabledTools) {
        const next = args.enabledTools.map(canonical);
        if (!next.every(tool => permitted.has(tool))) throw new Error('A requested tool is disabled');
        enabled = new Set(['wcu_tools', ...next]);
        reply({ method: 'notifications/tools/list_changed' });
      }
      result = { ok: true, available: [...permitted], enabled: [...enabled] };
    } else {
      result = action === 'batch' ? await runBatch(args, signal) : await desktop.request(action, args, signal);
    }
    const image = result.screenshot?.base64;
    if (image) delete result.screenshot.base64;
    const content = [{ type: 'text', text: JSON.stringify(result) }];
    if (image) content.push({ type: 'image', mimeType: 'image/png', data: image });
    return { content, ...(result.ok === false ? { isError: true } : {}) };
  } catch (error) {
    return { isError: true, content: [{ type: 'text', text: JSON.stringify({ ok: false, error: error.message }) }] };
  }
}

async function serve(request, controller) {
  const { method, params = {}, id } = request;
  if (method === 'initialize') {
    const supported = ['2025-11-25', '2025-06-18', '2025-03-26', '2024-11-05'];
    return {
      protocolVersion: supported.includes(params.protocolVersion) ? params.protocolVersion : supported[0],
      serverInfo: { name: profile.name, version },
      capabilities: { tools: { listChanged: true } },
      instructions: profile.instructions,
    };
  }
  if (method === 'ping') return {};
  if (method === 'tools/list') return { tools: [...enabled].map(name => all.get(name)) };
  if (method === 'tools/call') return callTool(params, controller.signal);
  reply({ id, error: { code: -32601, message: 'Method not found' } });
  return undefined;
}

if (process.argv.includes('--self-test')) {
  try {
    const health = await desktop.request('health', {});
    console.log(JSON.stringify({ name: profile.name, version, tools: all.size, health }));
  } finally { desktop.close(); }
} else {
  const pending = new Map();
  let queue = Promise.resolve();
  const lines = createInterface({ input: process.stdin, crlfDelay: Infinity });
  lines.on('line', line => {
    let request;
    try { request = JSON.parse(line); }
    catch {
      reply({ id: null, error: { code: -32700, message: 'Parse error' } });
      return;
    }
    if (request?.jsonrpc !== '2.0' || typeof request.method !== 'string') {
      reply({ id: request?.id ?? null, error: { code: -32600, message: 'Invalid request' } });
      return;
    }
    if (request.method === 'notifications/cancelled') {
      pending.get(request.params?.requestId)?.abort(new Error('COMPUTER_USE_CANCELLED'));
      return;
    }
    if (request.id === undefined) return;
    const controller = new AbortController();
    pending.set(request.id, controller);
    queue = queue.then(async () => {
      try {
        controller.signal.throwIfAborted();
        const result = await serve(request, controller);
        if (result !== undefined) reply({ id: request.id, result });
      } catch (error) {
        reply({ id: request.id, error: { code: -32603, message: error.message } });
      } finally { pending.delete(request.id); }
    });
  });
  lines.on('close', () => queue.finally(() => desktop.close()));
  process.once('exit', () => desktop.close());
}
