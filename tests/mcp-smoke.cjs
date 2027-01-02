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
  assert.match(handshake.result.serverInfo.version, /^\d+\.\d+\.\d+(?:-beta\.[1-9]\d*)?\+\d{8}\.\d+/);
  assert.equal(new Set(listing.map(tool => tool.name)).size, listing.length);
  const launch = listing.find(t => t.name === "cage_launch");
  assert.deepEqual(launch.inputSchema.properties.gamePathChoice.enum, ["detected", "launcher"]);
  assert.match(launch.description, /CG210/);
  for (const name of ["cage_connection", "cage_input", "cage_ui", "cage_transfer", "cage_network", "cage_capture_start", "cage_capture_analyze",
    "cage_screenshot", "cage_ocr", "cage_ugc_inspect", "cage_runtimes", "cage_repair_settings"])
    assert(listing.some(tool => tool.name === name), name);
  checks.push(`${listing.length} unique tool schemas`);
  for (const name of ["cage_window_view", "cage_window_capture", "cage_history", "cage_record", "cage_script",
    "cage_tool_catalog", "cage_anchor_save", "cage_page_state", "cage_page_wait", "cage_flow_run", "cage_workflow_run",
    "cage_genshin_open", "cage_miliastra_open", "cage_desktop_watch", "cage_desktop_action"])
    assert(listing.some(tool => tool.name === name), name);
  assert.deepEqual(listing.find(tool => tool.name === "cage_window_capture").inputSchema.required, ["window"]);
  checks.push("game path confirmation, window capture and automation schemas");
  const fitSchema = listing.find(tool => tool.name === "cage_simulator").inputSchema.properties;
  assert.deepEqual(fitSchema.engine.enum, ["opt1-flash", "opt1-plus", "opt1-pro"]);
  assert.equal(fitSchema.engine.default, "opt1-flash");
  assert.equal(fitSchema.count.maximum, 10000);
  assert.ok(fitSchema.focus && fitSchema.focusMap && fitSchema.createProject && fitSchema.originalSize);
  checks.push("opt1-flash default and optional experimental opt1-pro fit schema");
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
  checks.push("offline keyboard inventory, aliases and versioned handshake");
  assert.equal((await get("cage_tool_catalog")).count, listing.length);
  assert.ok((await get("cage_workflow_list")).workflows.some(flow => flow.name === "genshin.editor" && flow.stateDriven));
  const operate = listing.find(t => t.name === "cage_operate");
  assert.equal(operate.inputSchema.properties.steps.maxItems, 16);
  assert.ok(operate.inputSchema.properties.steps.items.properties.whenPage);
  assert.equal(listing.find(t => t.name === "cage_window_capture").annotations.readOnlyHint, false);
  assert.ok(listing.find(t => t.name === "cage_desktop_action").inputSchema.properties.returnFrame);
  const plan = await get("cage_operate", {dryRun: true, steps: [
    {action: "click", target: "确认", untilPage: "menu"},
    {action: "keyhold", value: "W+D", releaseOnPage: "done"}
  ]});
  assert.deepEqual(plan.actions, ["click", "keyhold"]);
  assert.equal(plan.dryRun, true);
  const live = listing.find(t => t.name === "cage_live");
  assert.deepEqual(live.inputSchema.properties.action.enum, ["start","next","status","stop","update","addKeys","releaseKeys","steer","extend","replace"]);
  assert.equal((await get("cage_live", {action:"status"})).running, false);
  const play = await get("cage_operate", {profile: "playtest", dryRun: true, steps: [
    {action:"key",value:"Q"}, {action:"look",dx:25}, {action:"combo",dx:10,value:"W",tap:"Space"}
  ]});
  assert.deepEqual(play.actions, ["keyhold","look","combo"]);
  checks.push("live control idle status, camera movement and game key holds");
  const qx = listing.find(t=>t.name==="cage_qx").inputSchema.properties;
  assert(qx.action.enum.includes("scenario") && qx.action.enum.includes("graph") && qx.allowTrialUpload);
  const signal = await get("cage_operate",{dryRun:true,steps:[
    {action:"combo",value:"W",durationMs:1200,stopWhen:[{kind:"stuck"},{kind:"anchor",name:"test",id:"arrival"}]},
    {action:"key",whenSignal:"arrival",value:"F"}
  ]});
  assert.deepEqual(signal.actions,["combo","key"]);
  checks.push("Miliastra graph and test scenarios, local signal gates");
  const report = await get("cage_timings", {tool: "cage_key_list"});
  assert.equal(report.count, 1);
  assert.ok(report.recent[0].totalMs >= 0 && report.p95Ms >= report.p50Ms);
  checks.push("guarded batches, incremental frames and local timing report");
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
