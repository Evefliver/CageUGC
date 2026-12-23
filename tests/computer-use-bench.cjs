const assert = require("node:assert/strict");
const fs = require("node:fs");
const {connect} = require("./mcp-client.cjs");

const exe = process.argv[2];
const out = process.argv[3];
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const stats = values => {
  const sorted = [...values].sort((a, b) => a - b);
  const at = p => sorted[Math.min(sorted.length - 1, Math.floor((sorted.length - 1) * p))];
  return { n: sorted.length, median: +at(.5).toFixed(1), p95: +at(.95).toFixed(1), min: +sorted[0].toFixed(1), max: +sorted.at(-1).toFixed(1) };
};
async function timed(fn) { const start = performance.now(); const value = await fn(); return { ms: performance.now() - start, value }; }

(async () => {
  const c = await connect(exe);
  const report = { at: new Date().toISOString(), baseline: {}, structured: {}, checks: [] };
  try {
    const status = (await c.tool("cage_status", {})).data;
    assert.equal(status.active, true, "worker session must be active");
    report.session = status.session;
    report.screen = status.screen;
    report.inputAllowed = status.inputAllowed;
    assert(report.inputAllowed, "enable MCP input before this benchmark");
    const tools = (await c.request("tools/list", {})).result.tools;
    assert(tools.some(t => t.name === "cage_ui"));
    report.checks.push("cage_ui exposed by MCP tools/list");

    // ---- baseline: screenshot + OCR ----
    const shotTimes = [], ocrTimes = [];
    for (let i = 0; i < 3; i++) {
      const r = await timed(() => c.tool("cage_screenshot", {}));
      shotTimes.push(r.ms);
      report.baseline.screenshotImageBase64 = r.value.image?.length ?? 0;
      report.baseline.screenshotPixels = [r.value.data.width, r.value.data.height];
      await wait(1050);
    }
    for (let i = 0; i < 2; i++) {
      const r = await timed(() => c.tool("cage_ocr", {}));
      ocrTimes.push(r.ms);
      report.baseline.ocrWords = r.value.data.recognition?.words?.length ?? 0;
      report.baseline.ocrJsonBytes = JSON.stringify(r.value.data).length;
      await wait(1050);
    }
    report.baseline.screenshotMs = stats(shotTimes);
    report.baseline.ocrMs = stats(ocrTimes);

    // ---- fast path: Notepad UIA snapshot / type / wait ----
    let windows = (await c.tool("cage_windows", { includeMinimized: true })).data;
    let note = windows.find(w => w.process.toLowerCase().includes("notepad"));
    if (!note) { await c.tool("cage_launch", { app: "notepad" }); await wait(1600); windows = (await c.tool("cage_windows", { includeMinimized: true })).data; note = windows.find(w => w.process.toLowerCase().includes("notepad")); }
    assert(note, "notepad window exists");
    const snapTimes = [], snapBytes = [], snapCounts = [];
    let snap;
    for (let i = 0; i < 7; i++) {
      const r = await timed(() => c.tool("cage_ui", { action: "observe", window: note.window }));
      snap = r.value.data; snapTimes.push(r.ms); snapBytes.push(JSON.stringify(snap).length); snapCounts.push(snap.count);
    }
    assert(snap.count > 10 && snap.elements.some(e => e.role === "Document"));
    report.structured.observeMs = stats(snapTimes);
    report.structured.observeBytes = Math.round(snapBytes.reduce((a, b) => a + b, 0) / snapBytes.length);
    report.structured.observeNodes = snap.count;
    report.structured.snapshotTitle = snap.title;
    report.structured.tokenReductionVsScreenshotBase64 = +(report.baseline.screenshotImageBase64 / report.structured.observeBytes).toFixed(1);
    const doc = snap.elements.find(e => e.role === "Document");
    const text = "CageUGC-Skylark-" + Date.now();
    const set = await timed(() => c.tool("cage_ui", { action: "set_value", rev: snap.rev, ref: doc.ref, value: text }));
    assert.equal(set.value.data.detail, "ValuePattern");
    assert.equal(set.value.data.changed, true, "typing must change the Notepad snapshot signature");
    report.structured.setValueMs = +set.ms.toFixed(1);
    const wt = await timed(() => c.tool("cage_ui", { action: "wait", until: "value_contains", name: doc.name, role: "Document", value: text, timeoutMs: 800 }));
    assert.equal(wt.value.data.reached, true);
    assert.equal(wt.value.data.state.title.includes(text), true, "new title must show the inserted text after the local wait");
    report.structured.waitValueMs = +wt.ms.toFixed(1);
    report.structured.waitWaitedMs = wt.value.data.waitedMs;

    // stale-ref guard: use a snapshot that has been superseded for a non-existent ref
    const before = snap.rev;
    let staleCode = null;
    try { await c.tool("cage_ui", { action: "invoke", rev: before, ref: "e999" }); }
    catch (e) { staleCode = e.code; }
    assert.equal(staleCode, "CG321");
    report.checks.push("stale/invalid ref returned CG321");

    // ---- Task Manager through the same structured API ----
    const launch = await c.tool("cage_launch", { app: "resources" });
    assert.equal(launch.data.opened, true);
    await wait(600);
    windows = (await c.tool("cage_windows", { includeMinimized: true })).data;
    const tm = windows.find(w => w.title.includes("任务管理器"));
    assert(tm, "task manager window exists");
    const tmTimes = [], tmBytes = [];
    let tms;
    for (let i = 0; i < 3; i++) {
      const r = await timed(() => c.tool("cage_ui", { action: "observe", window: tm.window }));
      tmTimes.push(r.ms); tms = r.value.data; tmBytes.push(JSON.stringify(tms).length);
    }
    report.structured.taskManagerObserveMs = stats(tmTimes);
    report.structured.taskManagerNodes = tms.count;
    report.structured.taskManagerBytes = Math.round(tmBytes.reduce((a, b) => a + b, 0) / tmBytes.length);
    const refresh = tms.elements.find(e => e.role === "Button" && e.name === "刷新");
    assert(refresh, "refresh button visible in structured snapshot");
    const inv = await timed(() => c.tool("cage_ui", { action: "invoke", rev: tms.rev, ref: refresh.ref }));
    assert.equal(inv.value.data.changed, true, "refresh must change Task Manager snapshot signature");
    report.structured.invokeRefreshMs = +inv.ms.toFixed(1);
    report.structured.invokeReturnsStateTitle = inv.value.data.state.title;
    const close = inv.value.data.state.elements.find(e => e.role === "Button" && e.name === "关闭");
    assert(close, "close button in the post-action state without another observe call");
    const closed = await timed(() => c.tool("cage_ui", { action: "invoke", rev: inv.value.data.state.rev, ref: close.ref }));
    report.structured.closeMs = +closed.ms.toFixed(1);
    await wait(200);
    windows = (await c.tool("cage_windows", { includeMinimized: true })).data;
    assert.equal(windows.some(w => w.title.includes("任务管理器")), false, "task manager closed through UIA");
    report.structured.afterCloseSnapshotTitle = closed.value.data.state.title;
    // After close, the old Task Manager snapshot revision must no longer be usable.
    let staleAfterClose = null;
    try { await c.tool("cage_ui", { action: "invoke", rev: tms.rev, ref: refresh.ref }); }
    catch (e) { staleAfterClose = e.code; }
    assert.equal(staleAfterClose, "CG321", "closed window's snapshot must become stale");
    report.checks.push("structured invoke/close applied and returned the next state");
    report.checks.push("closed window revision rejected with CG321");

    // Direct by-name fast path: no prior observe, no returnState. A UIA Name-condition lookup
    // avoids the whole-tree scan and only pays for the action itself.
    const l2 = await c.tool("cage_launch", { app: "resources" });
    assert.equal(l2.data.opened, true);
    await wait(500);
    windows = (await c.tool("cage_windows", { includeMinimized: true })).data;
    const tm2 = windows.find(w => w.title.includes("任务管理器"));
    assert(tm2, "task manager reopened for by-name path");
    const direct = await timed(() => c.tool("cage_ui", { action: "invoke", window: tm2.window, name: "刷新", role: "Button", returnState: false }));
    assert.equal(direct.value.data.ok, true);
    assert.equal("state" in direct.value.data, false, "returnState:false omits the snapshot");
    report.structured.byNameInvokeNoStateMs = +direct.ms.toFixed(1);
    const tm3 = (await c.tool("cage_ui", { action: "observe", window: tm2.window })).data;
    assert(tm3.title.includes("任务管理器"));
    const close3 = tm3.elements.filter(e => e.role === "Button" && e.name === "关闭").at(-1);
    assert(close3, "content close button found after by-name invoke");
    await c.tool("cage_ui", { action: "invoke", rev: tm3.rev, ref: close3.ref, returnState: false });
    await wait(200);
    windows = (await c.tool("cage_windows", { includeMinimized: true })).data;
    assert.equal(windows.some(w => w.title.includes("任务管理器")), false, "task manager closed after by-name invoke");
    report.checks.push("by-name fast path invoked without an observe call and returned no state");

    report.passed = true;
    if (out) fs.writeFileSync(out, JSON.stringify(report, null, 2));
    console.log(JSON.stringify(report, null, 2));
  } catch (error) {
    console.error(error);
    process.exitCode = 1;
  } finally { c.close(); }
})();
