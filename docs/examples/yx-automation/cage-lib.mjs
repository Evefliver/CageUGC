import { spawn } from 'node:child_process';
import readline from 'node:readline';
export async function connect(exe, timeoutMs = 120000, session = 'auto') {
  const args = session === 'auto' ? ['mcp', '--auto'] : ['mcp', '--session', String(session)];
  const child = spawn(exe, args, { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'], env: process.env });
  const pending = new Map(); let id = 0; let stderr = '';
  const fail = e => { for (const p of pending.values()) p.reject(e); pending.clear(); };
  child.on('error', fail); child.on('exit', code => fail(new Error('MCP exited ' + code + ' ' + stderr)));
  child.stderr.on('data', b => { stderr += b.toString(); });
  readline.createInterface({ input: child.stdout }).on('line', line => { try { const p = JSON.parse(line); if (pending.has(p.id)) { const q = pending.get(p.id); pending.delete(p.id); clearTimeout(q.t); q.resolve(p); } } catch {} });
  async function request(method, params, ms = timeoutMs) {
    const key = ++id;
    return new Promise((resolve, reject) => {
      const t = setTimeout(() => { pending.delete(key); reject(new Error(method + ' timeout ' + ms + 'ms')); }, ms);
      pending.set(key, { resolve, reject, t });
      child.stdin.write(JSON.stringify({ id: key, jsonrpc: '2.0', method, params }) + '\n');
    });
  }
  const hello = await request('initialize', { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'yx-flow', version: '1' } });
  if (hello?.result?.protocolVersion !== '2025-11-25') throw new Error('MCP init failed');
  child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
  return {
    async tool(name, a = {}) { const r = await request('tools/call', { name, arguments: a }); if (r.error) throw new Error(JSON.stringify(r.error)); const res = r.result; const data = JSON.parse(res.content[0].text); if (res.isError) throw Object.assign(new Error(data.message), { code: data.code }); return { data, image: res.content.find(i => i.type === 'image')?.data }; },
    close() { child.stdin.end(); }
  };
}