const { spawn } = require("node:child_process");
const readline = require("node:readline");
const assert = require("node:assert/strict");
const { join } = require("node:path");

const offline = process.argv[3] === "--offline";
const executable = process.argv[2] || join(__dirname, "../release/CageUGC.exe");
const controllerSession = offline ? "9999" : process.argv[3];
const child = spawn(executable, controllerSession ? ["mcp", "--session", controllerSession] : ["mcp", "--auto"], {
  windowsHide: true,
  stdio: ["pipe", "pipe", "pipe"],
});
const killGuard = setTimeout(() => {
  try { child.kill(); } catch { /* already exited */ }
}, 25000);
killGuard.unref();

const pending = new Map();
const checks = [];
let requestId = 0;
let errorText = "";

child.stderr.on("data", chunk => { errorText += chunk.toString(); });
readline.createInterface({ input: child.stdout }).on("line", line => {
  const message = JSON.parse(line);
  pending.get(message.id)?.(message);
  pending.delete(message.id);
});
child.on("error", error => { console.error(error); process.exitCode = 1; });

function request(method, params) {
  const id = ++requestId;
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(`Timeout in ${method} ${errorText}`)), 7000);
    pending.set(id, message => { clearTimeout(timer); resolve(message); });
    child.stdin.write(JSON.stringify({ jsonrpc: "2.0", id, method, params }) + "\n");
  });
}

(async () => {
  const handshake = await request("initialize", { protocolVersion: "2025-11-25", capabilities: {},
    clientInfo: { name: "CageUGC regression test", version: "1" } });
  assert.equal(handshake.result.protocolVersion, "2025-11-25");
  checks.push("stdio handshake");
  child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
  const listing = (await request("tools/list", {})).result.tools;
  assert.match(handshake.result.serverInfo.version, /^1\.1\.0\+/);
  assert.equal(new Set(listing.map(tool => tool.name)).size, listing.length);
  for (const name of ["cage_connection", "cage_input", "cage_ui", "cage_transfer", "cage_network", "cage_capture_start", "cage_capture_analyze",
    "cage_screenshot", "cage_ocr", "cage_ugc_inspect", "cage_runtimes", "cage_repair_settings"])
    assert(listing.some(tool => tool.name === name), name);
  checks.push(`${listing.length} unique tool schemas`);
  for (const name of ["cage_window_view", "cage_window_capture", "cage_history", "cage_record", "cage_script",
    "cage_tool_catalog", "cage_anchor_save", "cage_page_state", "cage_page_wait", "cage_flow_run", "cage_workflow_run",
    "cage_genshin_open", "cage_miliastra_open", "cage_desktop_watch", "cage_desktop_action"])
    assert(listing.some(tool => tool.name === name), name);
  assert.deepEqual(listing.find(tool => tool.name === "cage_window_capture").inputSchema.required, ["window"]);
  checks.push("window capture + automation script schemas present");
  const uiSchema = listing.find(tool => tool.name === "cage_ui").inputSchema;
  assert.deepEqual(uiSchema.required, ["action"]);
  for (const action of ["observe", "invoke", "set_value", "wait"]) assert(uiSchema.properties.action.enum.includes(action), action);
  assert.ok(uiSchema.properties.returnState && uiSchema.properties.until && uiSchema.properties.rev, "cage_ui exposes structured UI arguments");
  checks.push("cage_ui schema: observe/actions/wait, rev guard and returnState");
  for (const [name, required] of Object.entries({
    cage_key_hold: ["window","value"], cage_input_combo: ["window","value"], cage_mouse_hold: ["window","x","y"],
    cage_drag: ["window","x","y","toX","toY"], cage_long_drag: ["window","x","y","toX","toY"]
  })) {
    const tool = listing.find(t => t.name === name);
    assert.equal(tool.annotations.readOnlyHint, false);
    assert.deepEqual(tool.inputSchema.required, required);
    assert.equal(tool.inputSchema.properties.durationMs.maximum, 10000);
    if (name.includes("drag")) assert.equal(tool.inputSchema.properties.holdMs.minimum, name === "cage_long_drag" ? 1 : 0);
  }
  for (const name of ["cage_input","cage_desktop_action"]) {
    const fields = listing.find(t => t.name === name).inputSchema.properties;
    for (const action of ["keyhold","combo","longpress","drag","longdrag","doubleclick","middleclick"])
      assert(fields.action.enum.includes(action), action);
    assert(name === "cage_input" ? fields.toX && fields.toY : fields.toPoint.maxItems === 2);
  }
  checks.push("timed keyboard, mouse and drag tools + pixel and frame gestures");
  const get = async (name, args = {}) => JSON.parse((await request("tools/call", { name, arguments: args })).result.content[0].text);
  const keyboard = await get("cage_key_list");
  assert.equal(keyboard.count,keyboard.keys.length);
  assert.equal(keyboard.maxChord,12);
  for (const key of ["NumPadEnter","RAlt","RShift","LWin","PrintScreen","Pause","ScrollLock","Slash","F24","NumPad9"])
    assert(keyboard.keys.some(k=>k.name===key), key);
  checks.push("offline keyboard inventory, aliases and 1.1.0 handshake");
  assert.equal((await get("cage_tool_catalog")).count, listing.length);
  assert.ok((await get("cage_workflow_list")).workflows.some(flow => flow.name === "genshin.editor" && flow.stateDriven));
  checks.push("offline MCP discovery includes state-driven navigation");
  assert.equal((await request("tools/call", { name: "not_defined" })).error.code, -32602);
  checks.push("unknown tool validation");
  if (offline) {
    // Strictly local-only checks above never open a named pipe (--session 9999 is not a work session).
    assert.equal(child.exitCode, null, "MCP stdio process stays alive after local-only requests");
  } else if (controllerSession) {
    const response = await request("tools/call", { name: "cage_input", arguments: { window: "1", action: "key", value: "A" } });
    assert.equal(response.result.isError, true);
    assert.equal(JSON.parse(response.result.content[0].text).code, "CG101");
    checks.push("explicit console session refuses input");
  } else {
    const status = await request("tools/call", { name: "cage_connection", arguments: { action: "status" } });
    assert.equal(status.result.isError, false, status.result.content[0].text);
    assert.equal(JSON.parse(status.result.content[0].text).session, null);
    checks.push("controller named-pipe status");
    for (const name of ["cage_settings", "cage_runtimes", "cage_transfer_list", "cage_diagnostics", "cage_repair_settings"]) {
      const response = await request("tools/call", { name, arguments: {} });
      assert.equal(response.result.isError, false, response.result.content[0].text);
    }
    checks.push("local settings, runtimes, exchange, diagnostics and repair through MCP");
    const scriptCatalog = await get("cage_script", { action: "list" });
    assert.ok(scriptCatalog.builtins.some(script => script.name === "yx.open-external-system"));
    assert.ok(scriptCatalog.builtins.some(script => script.name === "ugc.check-round-setup" && script.expectedKeys.includes("timers")));
    checks.push("viewer MCP exposes built-in Genshin and GIL scripts");
  }
  console.log(JSON.stringify({ checks, count: checks.length }, null, 2));
})().catch(error => {
  console.error(error);
  process.exitCode = 1;
}).finally(() => {
  clearTimeout(killGuard);
  child.stdin.end();
});
