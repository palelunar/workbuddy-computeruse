const str = { type: 'string' };
const integer = { type: 'integer' };
const flag = { type: 'boolean' };
const options = (...values) => ({ type: 'string', enum: values });
const length = (minimum, maximum) => ({ type: 'integer', minimum, maximum });
const array = (items, minItems, maxItems) => ({ type: 'array', items, minItems, maxItems });
const record = (properties, required = []) => ({ type: 'object', properties, required, additionalProperties: false });

const identity = {
  nativeWindowHandle: { type: ['string', 'integer'], description: 'Use the exact handle returned by the window list.' },
  processId: length(1, 2147483647),
  windowTitle: str,
};
const targetKeys = ['nativeWindowHandle', 'processId'];
const position = { x: integer, y: integer };
const element = { elementId: str };
const activate = { activate: flag };
const tree = { maxDepth: length(0, 28), maxNodes: length(1, 1800) };
const image = { maxWidth: length(240, 3600) };
const point = { ...position, ...element, ...activate };
const clickPoint = {
  ...record({ screenshotId: str, x: length(0, 3600), y: length(0, 3600) }, ['screenshotId', 'x', 'y']),
  description: 'Use the screenshotId and unconverted pixel x/y from the latest window PNG.',
};
const mouse = { ...point, imagePoint: clickPoint, button: options('left', 'right', 'middle'),
  dispatch: options('auto', 'foreground') };

function browserless(name, description, fields = {}, required = []) {
  return { name: 'wcu_' + name, description, inputSchema: record(fields, required) };
}

function windowTool(name, description, fields = {}, required = []) {
  return browserless(name, description, { ...identity, ...fields }, [...targetKeys, ...required]);
}

export function definitions({ batching }) {
  const tools = [
    browserless('health', 'Read the desktop backend status, monitors, foreground window and cursor.'),
    browserless('list_windows', 'List visible named Windows windows and their identities.',
      { query: str, maxWindows: length(1, 200) }),
    browserless('launch_app', 'Ask Windows to open an application or shortcut. Confirm by listing windows again.',
      { target: str }, ['target']),
    windowTool('snapshot', 'Inspect a selected window with a control tree and optional PNG.',
      { ...tree, ...image, includeScreenshot: flag }),
    windowTool('accessibility_tree', 'Read the controls in a selected window without taking a screenshot.', tree),
    windowTool('find', 'Search visible control names, values and automation IDs in the selected window.',
      { ...tree, query: str }, ['query']),
    windowTool('ocr', 'Recognize text in the selected window and return screen coordinates of its words.',
      { ...image, query: str, language: str, includeScreenshot: flag }),
    windowTool('screenshot', 'Return a PNG of the selected window. Use its screenshotId with PNG pixel x/y as imagePoint to click.', image),
    windowTool('wait_for', 'Wait for a matching control to appear in the selected window.',
      { ...tree, query: str, timeoutMs: length(0, 30000) }, ['query']),
    windowTool('element_info', 'Read a previously observed control in the same window.', element, ['elementId']),
    windowTool('set_value', 'Set the value of an accessible editable control and read back its value.',
      { ...element, value: str }, ['elementId', 'value']),
    windowTool('invoke', 'Invoke, select, toggle or expand an accessible control.', element, ['elementId']),
    windowTool('focus', 'Give focus to an observed control.', { ...element, ...activate }, ['elementId']),
    windowTool('type_text', 'Enter Unicode text into the focused control in the selected window.',
      { ...activate, text: str, method: options('auto', 'sendinput'), focusMode: options('main', 'preserve') }, ['text']),
    windowTool('keypress', 'Send a keyboard shortcut to the selected foreground window.',
      { ...activate, keys: array(str, 1, 5) }, ['keys']),
    windowTool('click', 'Click an observed control, imagePoint from the latest screenshot, or a physical screen point.', mouse),
    windowTool('double_click', 'Double-click an observed control, imagePoint from the latest screenshot, or a physical screen point.', mouse),
    windowTool('move', 'Move the pointer to a checked point inside the selected window.', point),
    windowTool('scroll', 'Scroll at an observed control, a checked point, or the center of the selected window.',
      { ...point, direction: options('up', 'down', 'left', 'right'), amount: length(1, 25), deltaY: length(-3000, 3000), deltaX: length(-3000, 3000) }),
    windowTool('drag', 'Drag between two points inside the selected window.',
      { ...activate, path: array(record(position, ['x', 'y']), 2, 80), button: options('left', 'right', 'middle') }, ['path']),
    browserless('wait', 'Pause before the next desktop action.', { milliseconds: length(0, 30000) }),
    windowTool('activate_window', 'Bring the selected window to the foreground.'),
    windowTool('close_window', 'Send a close request to the selected window.'),
    windowTool('move_window', 'Move or resize the selected window without changing focus.',
      { ...position, width: length(1, 18000), height: length(1, 18000) }),
    browserless('tools', 'Read the available desktop tools or enable a subset.',
      { enabledTools: array(str, 0, 26) }),
  ];
  if (batching) {
    const action = record({
      tool: options('set_value', 'invoke', 'focus', 'type_text', 'keypress', 'click', 'double_click',
        'move', 'scroll', 'drag', 'wait'),
      args: { type: 'object' },
      delayMs: length(0, 3000),
    }, ['tool']);
    tools.push(windowTool('batch',
      'Run consecutive actions in a stable selected window and optionally read a result control once.',
      { ...activate, actions: array(action, 1, 30), verifyElementId: str, stopOnError: flag }, ['actions']));
  }
  return tools;
}

function kind(value) {
  if (Array.isArray(value)) return 'array';
  if (value === null) return 'null';
  if (Number.isInteger(value)) return 'integer';
  return typeof value;
}

export function validate(value, schema, label) {
  const type = kind(value);
  if (![schema.type].flat().includes(type)) throw new Error(label + ' has an invalid type');
  if (schema.enum && !schema.enum.includes(value)) throw new Error(label + ' has an invalid value');
  if (type === 'integer' && (!Number.isSafeInteger(value) || value < (schema.minimum ?? -2147483648) ||
      value > (schema.maximum ?? 2147483647))) throw new Error(label + ' is out of range');
  if (type === 'array') {
    if (value.length < schema.minItems || value.length > schema.maxItems) throw new Error(label + ' has invalid length');
    value.forEach((item, index) => validate(item, schema.items, label + '[' + index + ']'));
  }
  if (type !== 'object' || !schema.properties) return;
  for (const required of schema.required) {
    if (!Object.hasOwn(value, required)) throw new Error(label + '.' + required + ' is required');
  }
  for (const [key, item] of Object.entries(value)) {
    if (!Object.hasOwn(schema.properties, key)) throw new Error(label + '.' + key + ' is not supported');
    validate(item, schema.properties[key], label + '.' + key);
  }
}

export function validateTarget(action, args) {
  const coordinate = Object.hasOwn(args, 'x') && Object.hasOwn(args, 'y');
  if (args.imagePoint && (args.elementId !== undefined || Object.hasOwn(args, 'x') || Object.hasOwn(args, 'y')))
    throw new Error('Use imagePoint without elementId or physical x/y');
  if (['click', 'double_click', 'move'].includes(action) && !args.elementId && !args.imagePoint && !coordinate)
    throw new Error('Supply a point or an element ID');
  if (Object.hasOwn(args, 'x') !== Object.hasOwn(args, 'y') && action !== 'move_window')
    throw new Error('Supply both x and y');
  if (action === 'move_window' && !['x', 'y', 'width', 'height'].some(key => Object.hasOwn(args, key)))
    throw new Error('Supply at least one coordinate or dimension');
}
