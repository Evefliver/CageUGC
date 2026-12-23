'use strict';

// CageUGC basic MCP scripts.
// Usage: node basic-ops.cjs <CageUGC.exe> <command> [--option value]
// The exe may be omitted when CAGEUGC_EXE is set. Use --session <n> to pick a session.
const fs = require('node:fs/promises');
const path = require('node:path');
const { connect } = require('./mcp-client.cjs');

const usage = [
  'commands:',
  '  prepare | genshin-state | genshin-open --page <page> [--archive <name>]',
  '  status | windows [--minimized] | inspect --window <hex>',
  '  capture --window <hex> [--out <file.jpg>] [--save]',
  '  standardize-window [--window <hex>]',
  '  wait-window --title <text> [--mode appear|disappear] [--timeout <ms>]',
  '  focus-window --title <text>',
  '  wait-text --text <text> [--window <hex>] [--timeout <ms>]',
  '  click-text --text <text> [--window <hex>] [--timeout <ms>]',
  '  type --window <hex> --text <text> | key --window <hex> --value <key>',
  '  shot [--window <hex>] [--out <file.jpg>]',
  '  history [--limit <n>] | undo | redo',
  '  record-start --name <name> | record-stop [--name <name>] | record-list',
  '  script-list | script-run --name <name> [--gil <relative-path>] [--expected <relative-path>] [--archive <name>]',
  '  call --name <mcp-tool> [--json <json-object>]'
].join('\n');

function parseOptions(argv) {
  const out = {};
  for (let i = 0; i < argv.length; i++) {
    const value = argv[i];
    if (!value.startsWith('--')) throw new Error('unexpected argument: ' + value);
    const key = value.slice(2);
    if (i + 1 < argv.length && !argv[i + 1].startsWith('--')) out[key] = argv[++i];
    else out[key] = 'true';
  }
  return out;
}
function numberOrUndefined(value) { return value === undefined ? undefined : Number(value); }
function strip(object) { return Object.fromEntries(Object.entries(object).filter(([, value]) => value !== undefined)); }
async function main() {
  let argv = process.argv.slice(2);
  let exe = process.env.CAGEUGC_EXE;
  if (!exe) exe = argv.shift();
  const command = argv.shift();
  if (!command || command === '--help' || command === 'help') { console.log(usage); return; }
  if (!exe) throw new Error('CageUGC.exe path is required (pass it first or set CAGEUGC_EXE).');
  const o = parseOptions(argv);
  const client = await connect(exe, o.session || process.env.CAGEUGC_SESSION || 'auto');
  try {
    let result;
    if (command === 'prepare') result = await client.tool('cage_connection', { action: 'prepare' });
    else if (command === 'genshin-state') result = await client.tool('cage_genshin_state', strip({ window: o.window }));
    else if (command === 'genshin-open') {
      if (!o.page) throw new Error('--page is required');
      result = await client.tool('cage_genshin_open', strip({ page: o.page, window: o.window, archiveName: o.archive }));
    }
    else if (command === 'status') result = await client.tool('cage_status');
    else if (command === 'windows') result = await client.tool('cage_windows', { includeMinimized: o.minimized === 'true' });
    else if (command === 'inspect') { if (!o.window) throw new Error('--window is required'); result = await client.tool('cage_window_view', { window: o.window }); }
    else if (command === 'capture') {
      if (!o.window) throw new Error('--window is required');
      result = await client.tool('cage_window_capture', { window: o.window, save: o.save === 'true' });
      if (o.out) {
        if (!result.image) throw new Error('capture returned no image');
        await fs.mkdir(path.dirname(path.resolve(o.out)), { recursive: true });
        await fs.writeFile(o.out, Buffer.from(result.image, 'base64'));
        result.data = { ...result.data, out: path.resolve(o.out), imageBytes: Buffer.from(result.image, 'base64').length };
      }
      delete result.image;
    }
    else if (command === 'standardize-window') result = await client.tool('cage_window_layout', strip({ action: 'fit', window: o.window }));
    else if (command === 'wait-window' || command === 'focus-window') {
      if (!o.title) throw new Error('--title is required');
      result = await client.tool('cage_script', strip({ action: 'run', name: command, title: o.title,
        mode: o.mode, timeoutMs: numberOrUndefined(o.timeout) }));
    }
    else if (command === 'wait-text' || command === 'click-text') {
      if (!o.text) throw new Error('--text is required');
      result = await client.tool('cage_script', strip({ action: 'run', name: command, text: o.text, window: o.window, timeoutMs: numberOrUndefined(o.timeout) }));
    }
    else if (command === 'type') { if (!o.window || !o.text) throw new Error('--window and --text are required'); result = await client.tool('cage_input', { window: o.window, action: 'text', value: o.text }); }
    else if (command === 'key') { if (!o.window || !o.value) throw new Error('--window and --value are required'); result = await client.tool('cage_input', { window: o.window, action: 'key', value: o.value }); }
    else if (command === 'shot') {
      result = await client.tool('cage_screenshot', strip({ window: o.window, save: true }));
      if (o.out && result.image) { await fs.writeFile(o.out, Buffer.from(result.image, 'base64')); result.data = { ...result.data, out: path.resolve(o.out) }; }
      delete result.image;
    }
    else if (command === 'history') result = await client.tool('cage_history', { action: 'list', limit: numberOrUndefined(o.limit) });
    else if (command === 'undo' || command === 'redo') result = await client.tool('cage_history', { action: command });
    else if (command === 'record-start') result = await client.tool('cage_record', strip({ action: 'start', name: o.name, description: o.description }));
    else if (command === 'record-stop') result = await client.tool('cage_record', strip({ action: 'stop', name: o.name, overwrite: o.overwrite === 'true' ? true : undefined }));
    else if (command === 'record-list') result = await client.tool('cage_record', { action: 'list' });
    else if (command === 'script-list') result = await client.tool('cage_script', { action: 'list' });
    else if (command === 'script-run') result = await client.tool('cage_script', strip({ action: 'run', name: o.name,
      title: o.title, text: o.text, window: o.window, timeoutMs: numberOrUndefined(o.timeout),
      archiveName: o.archive, gil: o.gil, expected: o.expected }));
    else if (command === 'call') { if (!o.name) throw new Error('--name is required'); result = await client.tool(o.name, o.json ? JSON.parse(o.json) : {}); }
    else throw new Error('unknown command: ' + command + '\n' + usage);
    if (result.image) console.error('image returned (' + Buffer.from(result.image, 'base64').length + ' bytes); use capture/shot --out to save');
    if (result.data?.ok === false || result.data?.reached === false) process.exitCode = 2;
    console.log(JSON.stringify(result.data, null, 2));
  } finally { client.close(); }
}
main().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
