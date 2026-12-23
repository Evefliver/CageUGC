'use strict';

const { copyFile, lstat, mkdir, mkdtemp, readdir, rmdir, unlink, writeFile } = require('node:fs/promises');
const { join } = require('node:path');
const { tmpdir } = require('node:os');

const FRAME_FILES = ['capture.png', 'previous-1.png', 'previous-2.png', 'previous-3.png', 'previous-4.png'];
const RECOGNITION_FILE = 'recognition.png';
const LAYOUT_FILE = 'layout.png';
const isOwnedImage = file => FRAME_FILES.includes(file) || file === 'previous.png' || file === RECOGNITION_FILE || file === LAYOUT_FILE ||
  /^qx-ocr-[a-f0-9]{32}\.png$/u.test(file);
const STALE_MS = 20 * 60 * 1000;
const cacheRoot = temp => join(temp, 'QxEditorDesk-capture-cache');

async function removeFrameFiles(directory, files) {
  for (const file of files) {
    const path = join(directory, file);
    try {
      const info = await lstat(path);
      if (info.isFile() && !info.isSymbolicLink()) await unlink(path);
    } catch (error) {
      if (!['ENOENT', 'EPERM', 'EACCES', 'EBUSY'].includes(error.code)) throw error;
    }
  }
  await rmdir(directory).catch(error => {
    if (!['ENOENT', 'ENOTEMPTY', 'EPERM', 'EACCES', 'EBUSY'].includes(error.code)) throw error;
  });
}

async function clearExpired(root, now) {
  for (const entry of await readdir(root, { withFileTypes: true })) {
    if (!entry.isDirectory() || !/^run-[0-9A-Za-z]{6}$/u.test(entry.name)) continue;
    const directory = join(root, entry.name);
    const state = await lstat(directory).catch(error => {
      if (error.code !== 'ENOENT') throw error;
    });
    if (!state?.isDirectory() || now - state.mtimeMs <= STALE_MS) continue;
    const files = await readdir(directory).catch(error => {
      if (error.code !== 'ENOENT') throw error;
      return [];
    });
    await removeFrameFiles(directory, files.filter(isOwnedImage));
  }
}

async function createScreenshotCache(temp = tmpdir(), now = Date.now(),
  capacity = Number(process.env.QX_CAPTURE_CACHE_FRAMES || 2)) {
  if (!Number.isSafeInteger(capacity) || capacity < 1 || capacity > FRAME_FILES.length)
    throw Error('截图缓存容量须为 1 到 5 帧。');
  const root = cacheRoot(temp);
  await mkdir(root, { recursive: true });
  if (!(await lstat(root)).isDirectory()) throw Error('截图缓存目录无效。');
  await clearExpired(root, now);
  const directory = await mkdtemp(join(root, 'run-'));
  const current = join(directory, FRAME_FILES[0]);
  const recognition = join(directory, RECOGNITION_FILE);
  let previous = [];
  return {
    current,
    recognition,
    layout: join(directory, LAYOUT_FILE),
    async save(bytes, recognitionBytes) {
      if (capacity > 1) {
        const next = previous.length < capacity - 1 ? previous.length + 1 : previous[previous.length - 1];
        try {
          await copyFile(current, join(directory, FRAME_FILES[next]));
          previous = [next, ...previous.filter(index => index !== next)];
        } catch (error) {
          if (error.code !== 'ENOENT') throw error;
        }
      }
      await writeFile(current, bytes);
      if (recognitionBytes) await writeFile(recognition, recognitionBytes);
    },
    recent() { return [current, ...previous.map(index => join(directory, FRAME_FILES[index]))]; },
    async dispose() {
      const files = await readdir(directory).catch(error => {
        if (error.code !== 'ENOENT') throw error;
        return [];
      });
      await removeFrameFiles(directory, files.filter(isOwnedImage));
    },
  };
}

module.exports = { createScreenshotCache };
