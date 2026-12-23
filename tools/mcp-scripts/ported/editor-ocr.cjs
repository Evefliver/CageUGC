'use strict';

const { execFile } = require('node:child_process');
const { promisify } = require('node:util');
const { join } = require('node:path');
const execute = promisify(execFile);

function normalized(text) {
  return String(text).normalize('NFKC').replace(/\s+/gu, '');
}

async function readEditorText(frame, [left, top, width, height], language = 'zh-Hans-CN', scale) {
  const { stdout } = await execute('powershell.exe', ['-NoProfile', '-NonInteractive', '-File',
    join(__dirname, 'read-editor-text.ps1'), '-ImagePath', frame, '-Left', String(left),
    '-Top', String(top), '-Width', String(width), '-Height', String(height), '-Language', language,
    ...(scale === undefined ? [] : ['-Scale', String(scale)])],
  { windowsHide: true, encoding: 'utf8', timeout: 8000, maxBuffer: 512 * 1024 });
  const result = JSON.parse(stdout);
  return { text: normalized(result.text), lines: result.lines.map(line => ({ ...line, text: normalized(line.text) })) };
}

module.exports = { normalized, readEditorText };
