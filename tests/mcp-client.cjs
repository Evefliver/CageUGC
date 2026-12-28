const { spawn } = require("node:child_process");
const readline = require("node:readline");

async function connect(exe, session = "auto", environment = {}) {
  const args = session === "auto" ? ["mcp", "--auto"] : ["mcp", "--session", String(session)];
  const child = spawn(exe, args, { windowsHide: true, stdio: ["pipe", "pipe", "pipe"], env: { ...process.env, ...environment } });
  const pending = new Map();
  let id = 0;
  let stderr = "";
  function fail(error) {
    for (const request of pending.values()) request.reject(error);
    pending.clear();
  }
  child.on("error", fail);
  child.on("exit", code => fail(new Error("MCP exited " + code + " " + stderr)));
  child.stderr.on("data", bytes => { stderr += bytes.toString(); });
  readline.createInterface({ input: child.stdout }).on("line", line => {
    const packet = JSON.parse(line);
    if (pending.has(packet.id)) pending.get(packet.id).resolve(packet);
  });

  async function request(method, params) {
    const key = ++id;
    return new Promise((resolve, reject) => {
      const done = packet => { clearTimeout(timeout); pending.delete(key); resolve(packet); };
      const failure = error => { clearTimeout(timeout); pending.delete(key); reject(error); };
      const timeout = setTimeout(() => {
        failure(new Error(method + " MCP timeout"));
        child.kill();
      }, 135000);
      pending.set(key, { resolve: done, reject: failure });
      child.stdin.write(JSON.stringify({ id: key, jsonrpc: "2.0", method, params }) + "\n");
    });
  }

  const hello = await request("initialize", { protocolVersion: "2025-11-25", capabilities: {},
    clientInfo: { name: "CageUGC live check", version: "1" } });
  if (hello?.result?.protocolVersion !== "2025-11-25") throw new Error("MCP initialization failed.");
  child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
  return {
    request, hello: hello.result,
    async tool(name, args = {}) {
      const response = await request("tools/call", { name, arguments: args });
      if (response.error) throw new Error(JSON.stringify(response.error));
      const result = response.result;
      const data = JSON.parse(result.content[0].text);
      if (result.isError) throw Object.assign(new Error(data.message), { code: data.code });
      return { data, image: result.content.find(item => item.type === "image")?.data,
        audio: result.content.find(item => item.type === "audio")?.data };
    },
    close() { child.stdin.end(); }
  };
}

module.exports = { connect };
