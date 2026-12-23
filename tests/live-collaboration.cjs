const assert = require("node:assert/strict");
const { randomBytes } = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const { connect } = require("./mcp-client.cjs");

const [exe, out] = process.argv.slice(2);
const data = path.join(path.dirname(exe), "Data");
const team = path.join(data, "team.json");
const receipts = [];
const clients = [];
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
const key = () => randomBytes(24).toString("hex");
const revision = () => randomBytes(16).toString("hex");
const checks = (name, result = {}) => receipts.push({ name, ...result });
let installedRevision;
const originalTeam = fs.existsSync(team) ? fs.readFileSync(team) : null;

async function until(check, seconds = 20) {
  const ends = Date.now() + seconds * 1000;
  let failed;
  do {
    try { const value = await check(); if (value) return value; }
    catch (error) { failed = error; }
    await pause(425);
  } while (Date.now() < ends);
  throw failed || new Error("Timed out waiting for test state");
}
function setTeam(options) {
  fs.mkdirSync(data, { recursive: true });
  const file = team + ".test";
  installedRevision = revision();
  fs.writeFileSync(file, JSON.stringify({ ...options, revision: installedRevision }));
  fs.renameSync(file, team);
}
const next = async (role, id, token) => {
  const caller = await connect(exe, "auto", { CAGE_AI_ROLE: role, CAGE_AI_ID: id, CAGE_AI_TOKEN: token });
  clients.push(caller);
  return caller;
};
const request = async (client, name, args) => (await client.tool(name, args)).data;

(async () => {
  const local = await connect(exe);
  clients.push(local);
  let view = await request(local, "cage_connection", { action: "status" });
  if (!view.session) await request(local, "cage_connection", { action: "connect" });
  view = await until(async () => {
    const current = await request(local, "cage_connection", { action: "status" });
    return current.session ? current : null;
  }, 55);
  await request(local, "cage_connection", { action: "workspace" });
  const live = await until(async () => {
    const value = await request(local, "cage_status", {});
    return value.active ? value : null;
  });
  assert.equal(live.session, view.session);
  checks("real RDP view and session-scoped workbench", { session: live.session, screen: live.screen });

  const open = await request(local, "cage_launch", { app: "notepad" });
  const window = await until(async () =>
    (await request(local, "cage_windows", {})).find(visible =>
      visible.foreground && visible.process.toLowerCase().includes("notepad")));
  const fit = await request(local, "cage_window_layout", { action: "fit", window: window.window });
  assert.equal(fit.clipped, false);
  const frame = await local.tool("cage_screenshot", { window: window.window });
  assert.ok(frame.image);
  fs.writeFileSync(path.join(out, "rdp-notepad.jpg"), Buffer.from(frame.image, "base64"));
  checks("program launch, window bounds and live frame", { target: window.process, pid: open.pid, width: frame.data.width,
    height: frame.data.height, fit: fit.bounds });
  await request(local, "cage_connection", { action: "control" });
  const manual = await request(local, "cage_connection", { action: "status" });
  assert.equal(manual.control, true);
  await assert.rejects(() => local.tool("cage_windows"), { code: "CG311" });
  await request(local, "cage_connection", { action: "watch" });
  checks("manual control blocks concurrent AI desktop access");

  const options = { enabled: true, builtIn: false, key: key(), workers: { alpha: key(), beta: key() },
    rules: [{ name: "scene", priority: 8, defaultSeconds: 420, maxSeconds: 600, maxTotalSeconds: 1800 }] };
  setTeam(options);
  await assert.rejects(() => local.tool("cage_status"), { code: "CG802" });
  const alpha = await next("worker", "alpha", options.workers.alpha);
  await assert.rejects(() => alpha.tool("cage_windows"), { code: "CG803" });
  const leader = await next("coordinator", "coordinator", options.key);
  const beta = await next("worker", "beta", options.workers.beta);
  await request(leader, "cage_team", { action: "status" });
  const savedRule = await request(leader, "cage_team", { action: "save_rule", rule: "scout", priority: 6,
    defaultSeconds: 60, maxSeconds: 180, maxTotalSeconds: 720 });
  assert.ok(savedRule.rules.some(rule => rule.name === "scout" && rule.priority === 6 && rule.maxSeconds === 180 && rule.maxTotalSeconds === 720));
  const customRequest = await request(alpha, "cage_team", { action: "request", reason: "自定义规则验证", rule: "scout", seconds: 999 });
  assert.equal(customRequest.request.rule.name, "scout");
  assert.equal(customRequest.request.seconds, 180);
  checks("custom lease rule saved via cage_team save_rule", { rule: "scout", priority: 6, seconds: 180, max: 720,
    rules: savedRule.rules.length });
  await request(leader, "cage_team", { action: "deny", request: customRequest.request.id });
  const short = await request(alpha, "cage_team", { action: "request", reason: "短任务" });
  const special = await request(beta, "cage_team", { action: "request", reason: "用户指定的长任务", rule: "scene", seconds: 800 });
  assert.equal(special.state.pending[0].worker, "beta");
  assert.equal(special.request.priority, 8);
  assert.equal(special.request.seconds, 600);
  const granted = await request(leader, "cage_team", { action: "grant", request: special.request.id });
  assert.equal(granted.lease.worker, "beta");
  assert.ok(Date.parse(granted.lease.until) - Date.now() >= 595000);
  await assert.rejects(() => alpha.tool("cage_windows"), { code: "CG804" });
  await assert.rejects(() => leader.tool("cage_windows"), { code: "CG804" });
  assert.ok(await request(beta, "cage_windows", {}));
  checks("multi-AI roles, high-priority queue and 10-minute lease", { rule: granted.lease.rule, priority: special.request.priority,
    initialSeconds: special.request.seconds, maximum: granted.lease.maximum });
  await request(leader, "cage_team", { action: "revoke" });
  await request(leader, "cage_team", { action: "grant", request: short.request.id });
  await request(alpha, "cage_windows", {});
  leader.close();
  await until(async () => (await request(beta, "cage_team", { action: "status" })).coordinatorOnline === false, 20);
  await assert.rejects(() => alpha.tool("cage_windows"), { code: "CG803" });
  checks("coordinator disconnect expires outstanding access");

  const doc = "handoff-" + revision().slice(0, 10);
  const saved = await request(alpha, "cage_shared", { action: "write", key: doc, revision: 0, text: "draft" });
  assert.equal(saved.revision, 1);
  await assert.rejects(() => beta.tool("cage_shared", { action: "write", key: doc, revision: 0, text: "stale" }), { code: "CG821" });
  const message = await request(alpha, "cage_shared", { action: "post", kind: "handoff", to: "beta", text: "revision 1" });
  const feed = await request(beta, "cage_shared", { action: "poll", after: message.sequence - 1 });
  assert.equal(feed.messages[0].to, "beta");
  const sample = doc + ".txt";
  const project = path.join(data, "Projects");
  fs.mkdirSync(project, { recursive: true });
  fs.writeFileSync(path.join(project, sample), "shared media fixture");
  const published = await request(alpha, "cage_shared_file", { action: "publish", file: sample });
  const material = await request(beta, "cage_shared_file", { action: "inspect", file: published.file });
  assert.equal(material.text, "shared media fixture");
  checks("shared notes, revision conflicts, directed handoff and material transfer");

  setTeam({ ...options, builtIn: true });
  const assistant = await next("builtin", "builtin", options.key);
  const task = await request(assistant, "cage_assistant", { task: "检查会话然后查找 UGC" });
  assert.equal(task.completed, true);
  assert.equal(task.steps.length, 2);
  await assert.rejects(() => assistant.tool("cage_assistant", { task: "不要启动原神" }), { code: "CG825" });
  checks("built-in tasks execute program tools without Skills or model credentials", { steps: task.steps.map(step => step.tool) });
})().catch(error => {
  console.error(error);
  process.exitCode = 1;
}).finally(() => {
  for (const client of clients) client.close();
  if (installedRevision && fs.existsSync(team)) {
    if (originalTeam) fs.writeFileSync(team, originalTeam);
    else fs.unlinkSync(team);
  }
  console.log(JSON.stringify({ checks: receipts, count: receipts.length }, null, 2));
});
