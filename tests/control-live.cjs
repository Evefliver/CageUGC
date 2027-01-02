// Opt-in integration test. Requires a fresh isolated workbench and ControlFixture.
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const crypto = require("node:crypto");
const { connect } = require("./mcp-client.cjs");

const [exe, root, session, pid, suite = "all"] = process.argv.slice(2);
const data = path.join(path.dirname(exe), "Data");
const log = path.join(root, "fixture-" + Number(pid) + ".txt");
const local = { CAGE_AI_ID: "local", CAGE_AI_ROLE: "single", CAGE_AI_TOKEN: "" };
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const read = () => fs.readFileSync(log, "utf8").trim().split("\n");
const count = name => read().filter(line => line.endsWith(" " + name)).length;
const report = { session: Number(session), fixture: Number(pid), checks: [], captures: [], runs: [] };
const clients = [];
const check = name => report.checks.push(name);
const key = length => crypto.randomBytes(length).toString("hex");
const dataOf = async (client, name, args = {}) => (await client.tool("cage_" + name, args)).data;
const open = async (env = local) => {
  const client = await connect(exe, Number(session), env);
  clients.push(client);
  return client;
};
async function until(probe, timeout = 3000) {
  const start = performance.now();
  while (performance.now() - start < timeout) {
    if (await probe()) return;
    await sleep(15);
  }
  throw new Error("fixture condition timed out");
}
async function run() {
  assert.ok(Number(session) > 0 && Number(pid) > 0 && fs.existsSync(log));
  const c = await open();
  const call = (name, args) => dataOf(c, name, args);
  const status = await call("status");
  report.version = status.version;
  assert.equal(status.session, Number(session));
  assert(status.desktopReady && status.inputAllowed);
  const team = await call("team", {action:"status"});
  assert(team.mode === "single" && !team.lease);
  const target = (await call("windows")).find(w => w.foreground && w.pid === Number(pid));
  assert.equal(target?.title, "CageUGC Control Fixture");
  const window = target.window;
  const input = value => call("input", {window, action:"key", value});
  const step = {action:"click", point:[.25, .2]};
  const batch = async (steps, fields = {}) => {
    const result = await call("operate", {window, steps, view:"none", ...fields});
    assert.equal(result.ok, true, JSON.stringify(result));
    return result;
  };
  async function capture() {
    const t = performance.now();
    const {data:info, image} = await c.tool("cage_window_capture", {window});
    assert(info.pid === Number(pid) && image);
    report.captures.push({backend:info.backend, ms:info.milliseconds, totalMs:performance.now()-t,
      width:info.width, digest:crypto.createHash("sha256").update(image).digest("hex")});
    return info;
  }
  if (suite === "react" || suite === "all") {
    const live = args => call("live",args);
    const seed = await call("ocr",{window,region:[.48,.38,.4,.25],zoom:2});
    assert.match(seed.recognition.text,/MANGO/);
    const region = [.18,.44,.14,.10];
    await input("F4");
    await sleep(140);
    const first = read().length;
    const start = await live({action:"start",window,profile:"playtest",fps:30,region,includeImage:false,steps:[
      {action:"keyhold", value:"F8", durationMs:2700, stopWhen:[{id:"indicator",kind:"color",region,
        color:"#000000",coverage:.9,edge:true},{id:"nothing",kind:"color",region,color:"#ff0000"}],requireSignal:true},
      {action:"key", value:"F2", whenSignal:"indicator"}]});
    assert(start.running && !start.editable);
    let end;
    await until(async()=>!(end=await live({action:"status",stream:start.stream})).running);
    const events=read().slice(first);
    report.reacted = {events,end};
    assert(end.ok && !end.stopped && end.result?.receipt.steps[0].trigger?.id==="indicator" && end.encoded === 0);
    assert.deepEqual(events.map(e=>e.split(" ")[1]),["down-F8","signal","up-F8","down-F2","up-F2"]);
    const delay = Number(events[2].split(" ")[0])-Number(events[1].split(" ")[0]);
    assert(delay>=0 && delay<750);
    report.reacted.releaseMs=delay;
    const gate = await call("operate",{window,view:"none",steps:[
      {action:"waitSignal",timeoutMs:1200,stopWhen:[{kind:"text",text:"MANGO",region:[.48,.38,.4,.25]}]},
      {action:"key",value:"F2",whenSignal:"wrong"}
    ]});
    assert(!gate.ok && gate.code==="CG335" && !gate.submitted && gate.failedAt===2 && read().length===first+5,JSON.stringify(gate));
    const waited = await call("operate",{window,view:"none",steps:[
      {action:"waitSignal",timeoutMs:180,stopWhen:[{kind:"color",region,color:"#ff0000"}]}
    ]});
    assert(!waited.ok && !waited.submitted && waited.code==="CG335");
    check("local color, OCR and signal gates block unwanted follow-ups and unnecessary JPEG");
    if (suite === "react") return;
  }
  if (suite === "drive" || suite === "all") {
    await input("F7");
    await until(() => read().at(-1)?.endsWith("up-F7"));
    const first = read().length;
    await call("input",{window,action:"move",x:target.bounds.x+100,y:target.bounds.y+100});
    const live = args => call("live",args);
    const start = await live({action:"start",window,profile:"playtest",fps:24,
      steps:[{action:"combo",value:"W",durationMs:3900,dx:15}]});
    assert(start.editable && start.running);
    const stream = start.stream;
    const t = performance.now();
    const next = await live({action:"next",stream,waitMs:1100,after:0});
    assert(next.running && next.changed);
    const apply = async args => {
      const ms = performance.now();
      const r = await live({...args,stream});
      assert(r.ok,JSON.stringify(r));
      return {revision:r.revision,keys:r.keys,remaining:r.remainingMs,costMs:performance.now()-ms};
    };
    let end;
    const updates = [];
    try {
      updates.push(await apply({action:"addKeys",value:"D",revision:0,basedOn:next.sequence}));
      await assert.rejects(apply({action:"releaseKeys",value:"W",revision:0}), {code:"CG333"});
      await assert.rejects(apply({action:"steer",dx:20,basedOn:99999}), {code:"CG332"});
      updates.push(await apply({action:"steer",dx:60,dy:20,moveMs:100,revision:1}));
      updates.push(await apply({action:"extend",durationMs:700,revision:2}));
      await assert.rejects(apply({action:"extend",durationMs:10000}),{code:"CG304"});
      updates.push(await apply({action:"update",addKeys:"A",releaseKeys:"D",tap:"Space",tapDurationMs:80,revision:3}));
      await sleep(170);
      updates.push(await apply({action:"releaseKeys",value:"A",revision:4}));
      updates.push(await apply({action:"replace",value:"W+Q",revision:5}));
      await sleep(70);
      assert((await live({action:"status",stream})).revision === 6);
    } finally { end = await live({action:"stop",stream}); }
    const events = read().slice(first);
    report.drive = {events,updates,total:performance.now()-t,end};
    assert.deepEqual(events.map(e=>e.split(" ")[1]),["down-W","down-D","up-D","down-A","down-Space","up-Space","up-A","down-Q","up-Q","up-W"]);
    assert(end.ok && end.stopped && !end.running && end.elapsedMs < 3900 && end.encoded <= 2 && end.captures >= 3 && end.result?.submitted);
    check("single uninterrupted W, live steer, jump, add/remove/replace/extend, stale revision and frame rejected");
    if (suite === "drive") return;
  }
  if (suite === "live" || suite === "all") {
    // F4 makes the patch white. The fixture turns it black ~200 ms after F8 down.
    await input("F4");
    await sleep(150);
    const args = {action:"start",window,region:[.12,.39,.27,.22],
      steps:[{action:"keyhold",value:"F8",durationMs:5000}]};
    const released = count("up-F8");
    const start = await call("live",args);
    const stream = start.stream;
    assert(start.ok && start.running && stream);
    let stopped;
    const frames = [];
    try {
      let after = 0;
      while (frames.length < 2) {
        const {data:f,image} = await c.tool("cage_live",{action:"next",stream,after,waitMs:500});
        assert(f.ok && f.running && f.elapsedMs < 3500 && count("up-F8") === released);
        if (!f.changed) continue;
        assert(f.sequence > after && image);
        after = f.sequence;
        frames.push({sequence:after,ms:f.observedMs,digest:crypto.createHash("sha256").update(image,"base64").digest("hex")});
        if (frames.length === 1) {
          await assert.rejects(call("live",args), {code:"CG333"});
          await assert.rejects(call("live",{action:"stop",stream:stream+"x"}), {code:"CG333"});
        }
      }
    } finally {
      stopped = await call("live",{action:"stop",stream});
    }
    assert.notEqual(frames[0].digest,frames[1].digest);
    assert(stopped.ok && stopped.stopped && !stopped.running && stopped.elapsedMs < 5000);
    await until(() => count("up-F8") === released + 1);
    const events = read().slice(-3);
    assert.deepEqual(events.map(s=>s.split(" ")[1]),["down-F8","signal","up-F8"]);
    report.live = {frames,events,elapsedMs:stopped.elapsedMs};
    check("two live images before key-up, rejected duplicate and stale stop, early release");
    if (suite === "live") return;
  }
  if (suite === "all" || suite === "capture") {
    for (let i = 0; i < 8; i++) {
      await input(i % 2 ? "F3" : "F4");
      await sleep(70);
      await capture();
    }
    const shots = report.captures;
    assert(shots.slice(1).every((s,i) => s.digest !== shots[i].digest));
    assert(shots.every(s => s.backend === "windows-graphics-capture"), "unexpected capture fallback");
    check("WGC follows each color transition");
    await input("F5");
    await sleep(160);
    const wide = await capture();
    assert(wide.width > shots[0].width);
    await input("F5");
    await sleep(160);
    assert.equal((await capture()).width, shots[0].width);
    check("resize and restore");
    await input("F6");
    await sleep(180);
    await assert.rejects(capture, {code:"CG330"});
    await until(async () => (await call("windows")).some(w => w.foreground && w.pid === Number(pid)));
    await capture();
    check("minimized capture rejected, restored window recovered");
    await sleep(15500);
    assert.equal((await capture()).backend, "windows-graphics-capture");
    check("idle GPU resource rebuild");
  }
  if (suite === "capture") return;
  if (suite !== "cancel") {
    const auto = await call("operate", {window});
    assert.equal(auto.route, "ui");
    const ambiguous = await call("operate",{window,steps:[{action:"click",target:"Twin"}],view:"none"});
    assert(!ambiguous.ok && ambiguous.code === "CG322" && count("wrong-target") === 0);
    check("two real controls with matching names rejected");
    const initial = count("increment");
    const byName = await call("operate", {window, steps:[{action:"click",target:"Advance"}], view:"none"});
    report.namedClick = byName.ok ? "ok" : byName.code;
    assert(byName.ok, JSON.stringify(byName));
    await until(() => count("increment") === initial + 1);
    check("UIA dispatch, exact increment");
    const ocr = count("ocr");
    const ocrCall = await batch([{action:"click", target:"MANGO"}]);
    assert.equal(ocrCall.receipt.steps[0].route, "ocrclick");
    await until(() => count("ocr") === ocr + 1);
    check("self-drawn text and OCR click");
    await input("F3");
    await sleep(100);
    const anchor = "fixture-" + key(4);
    await call("anchor_save", {window, name:anchor, region:[.16,.45,.17,.1], threshold:.96});
    const hits = count("anchor");
    await batch([{action:"click",target:anchor,whenPage:anchor}]);
    await until(() => count("anchor") === hits + 1);
    check("anchor click");
    const previous = await c.tool("cage_desktop_watch",{window});
    const after = await c.tool("cage_desktop_action",{frame:previous.data.frame,action:"key",value:"F4",
      returnFrame:true,deltaImage:true,settleMs:50,waitMs:650});
    const observation = after.data.observation;
    assert(observation?.patch && observation.settled && observation.changed, JSON.stringify(after.data));
    assert.equal(observation.patch.after,previous.data.frame);
    report.delta = {fullBytes:Buffer.from(previous.image,"base64").length,patchBytes:Buffer.from(after.image,"base64").length,
      width:observation.patch.width,height:observation.patch.height};
    const reused = await call("desktop_action",{frame:previous.data.frame,...step});
    assert.equal(reused.code,"CG332");
    await input("F3");
    await sleep(100);
    const stale = await call("desktop_action",{frame:observation.frame, action:"click",point:[.25,.5]});
    assert.equal(stale.code,"CG332");
    check("patch, stabilization, stale token and changed target rejection");
    const missed = await call("operate",{window, steps:[{action:"key",value:"F4",untilPage:"fixture-missing",timeoutMs:220},step]});
    assert(!missed.ok && missed.submitted && missed.failedAt === 1);
    const guarded = await call("operate",{window,steps:[{...step,whenPage:anchor}]});
    assert(!guarded.ok && !guarded.submitted && count("increment") === initial+1);
    check("precondition, postcondition timeout and stop before next click");
    const reaction = await batch([{action:"keyhold", value:"F8",durationMs:1700,releaseOnPage:anchor,untilPage:anchor}]);
    const last = event => Number(read().findLast(line=>line.endsWith(" "+event)).split(" ")[0]);
    await until(()=>read().at(-1).endsWith("up-F8"));
    report.reaction = {duration:last("up-F8")-last("down-F8"),signalToRelease:last("up-F8")-last("signal"),
      receipt:reaction.receipt.tookMs};
    assert(report.reaction.duration < 1500 && report.reaction.signalToRelease >= 0);
    check("key released on visual signal");
    await batch([{action:"key",value:"F4",waitChange:true}]);
    check("wait for visible change");
    const modes = ["individual","batch","frames","batch","frames","individual","frames","individual","batch"];
    for(const mode of [...modes,...modes,...modes]) {
      const before = count("increment");
      let bytes = 0;
      const t = performance.now();
      if (mode === "batch") {
        const response = await c.tool("cage_operate",{window,steps:Array(5).fill(step),view:"frame",waitMs:100});
        assert(response.data.ok && response.image, JSON.stringify(response.data));
        bytes = response.image.length;
      } else {
        for(let i=0; i<5; i++){
          await call("input",{window,action:"click",x:target.bounds.x + Math.round(.25*target.bounds.width),
            y:target.bounds.y + Math.round(.2*target.bounds.height)});
          if(mode === "frames" || i === 4) bytes += (await c.tool("cage_desktop_watch",{window})).image.length;
        }
      }
      await until(()=>count("increment")===before+5);
      report.runs.push({mode,ms:performance.now()-t,clicks:count("increment")-before,base64Bytes:bytes});
    }
    check("135 verified clicks, three dispatch patterns");
    report.timings = await call("timings",{limit:128});
  }
  if(suite === "capture" || suite === "speed") return;
  await interrupts(window,call);
}
async function interrupts(window,call) {
  assert.match(path.basename(path.dirname(exe)), /^CageUGC-(?:1\.4\.1|1\.5\.0-beta\.1)-win-x64$/);
  const paused = path.join(data,"Guard","paused");
  const teamFile = path.join(data,"team.json");
  assert(!fs.existsSync(paused) && !fs.existsSync(teamFile));
  const hold = async (client, keyName, durationMs, interrupt) => {
    const downs = count("down-"+keyName), ups = count("up-"+keyName);
    const running = dataOf(client,"key_hold",{window,value:keyName,durationMs}).then(()=> "finished",e=>e.code || "closed");
    await until(()=>count("down-"+keyName)>downs);
    const begin = performance.now();
    await interrupt();
    await until(()=>count("up-"+keyName)>ups, durationMs + 200);
    const elapsed = performance.now()-begin;
    const code = await running;
    report[keyName] = {elapsed,code};
    assert(elapsed < durationMs - 300 && code !== "finished");
  };
  const other = await open();
  const pauseId = key(12);
  try {
    await hold(other,"F2",2200,async()=>fs.writeFileSync(paused,pauseId,{flag:"wx"}));
  } finally {
    if (fs.existsSync(paused) && fs.readFileSync(paused,"utf8") === pauseId) fs.unlinkSync(paused);
  }
  check("pause interrupts input");
  try {
    await hold(other,"F7",2200,()=>dataOf(other,"input_mode",{enabled:false}));
  } finally { await call("input_mode",{enabled:true}); }
  check("input permission revoked mid-gesture");
  assert.equal(report.F7.code, "CG309");
  await hold(other,"F9",2200,async()=>other.close());
  check("connection EOF releases input");
  const options={enabled:true,builtIn:false,key:key(24),workers:{test:key(24)},revision:key(16)};
  fs.writeFileSync(teamFile,JSON.stringify(options),{flag:"wx"});
  try {
    const leader=await open({CAGE_AI_ROLE:"coordinator",CAGE_AI_ID:"coordinator",CAGE_AI_TOKEN:options.key});
    const worker=await open({CAGE_AI_ROLE:"worker",CAGE_AI_ID:"test",CAGE_AI_TOKEN:options.workers.test});
    const team=(client,action,extra={})=>dataOf(client,"team",{action,...extra});
    await team(leader,"status");
    const req = await team(worker,"request",{seconds:5,reason:"isolation test"});
    const grant = await team(leader,"grant",{request:req.request.id});
    assert.equal(grant.lease.worker,"test");
    await hold(worker,"F11",8000,async()=>{});
    assert.equal(report.F11.code,"CG804");
    check("lease expiry interrupts input");
  } finally {
    if(JSON.parse(fs.readFileSync(teamFile)).revision===options.revision) fs.unlinkSync(teamFile);
  }
}
run().then(()=>report.passed=true).catch(e=>{report.passed=false;report.error=e.stack;process.exitCode=1;})
  .finally(()=>{for (const c of clients) c.close(); console.log(JSON.stringify(report,null,2));});
