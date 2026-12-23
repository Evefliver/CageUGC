const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {connect} = require("./mcp-client.cjs");

const exe = process.argv[2];
const out = process.argv[3];
const tests = [];
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
async function until(fn, rounds = 28) {
  let last;
  for (let i = 0; i < rounds; i++) {
    try { const value = await fn(); if (value) return value; }
    catch (error) { last = error; }
    await wait(700);
  }
  throw last || new Error("CageUGC 未在限定时间内就绪。");
}
(async () => {
  const client = await connect(exe);
  try {
    const call = async (tool, args) => (await client.tool(tool, args)).data;
    const listing = (await client.request("tools/list", {})).result.tools;
    for (const name of ["cage_team", "cage_shared", "cage_shared_file", "cage_assistant", "cage_window_switch", "cage_startup"]) {
      assert.ok(listing.some(tool => tool.name === name), name);
    }
    tests.push({ check: "MCP", tools: listing.length });
    const before = await until(() => call("cage_connection", { action: "status" }), 5);
    if (!before.session) await call("cage_connection", { action: "connect" });
    const view = await until(async () => {
      const state = await call("cage_connection", { action: "status" });
      return state.session ? state : null;
    });
    const health = await until(async () => {
      const value = await call("cage_status", {});
      return value.active ? value : null;
    });
    assert.equal(health.session, view.session);
    tests.push({ check: "RDP and protected workbench", session: health.session, screen: health.screen });
    const startup = await until(async () => {
      const value = await call("cage_startup", {});
      if (value.suppressed > 0 || !value.watching) return value;
    }, 22);
    const expected = startup.matched.some(item => item.name === "Tuanjie Cowork");
    tests.push({ check: "startup protection", matched: startup.matched.map(item => item.name),
      expectedCoworkEntry: expected, suppressed: startup.suppressed, recent: startup.recent });
    const plan = await call("cage_assistant", { task: "检查会话然后查找 UGC" });
    assert.equal(plan.completed, true);
    assert.deepEqual(plan.steps.map(step => step.tool), ["cage_status", "cage_ugc_assets"]);
    tests.push({ check: "built-in tools", steps: plan.steps.map(step => step.tool) });
    const viewPath = path.dirname(exe);
    assert.ok(fs.existsSync(path.join(viewPath, "CageUGC.Ocr.exe")));
    if (out) fs.writeFileSync(out, JSON.stringify(tests, null, 2));
  } finally { client.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; }).finally(() => console.log(JSON.stringify(tests, null, 2)));
