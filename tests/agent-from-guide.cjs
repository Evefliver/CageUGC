// Exercise only a dedicated test desktop. The examples come from the running
// server. Actual window handles, references, filenames and versions come from
// observed replies. No model endpoint or model credentials are needed.
"use strict";
const assert=require("node:assert/strict");
const path=require("node:path");
const fs=require("node:fs");
const {createHash}=require("node:crypto");
const {connect}=require("./mcp-client.cjs");
const [exe,scenario,folder,session,version,fixture,events]=process.argv.slice(2);
const sha=f=>createHash("sha256").update(fs.readFileSync(f)).digest("hex").toUpperCase();
const sleep=ms=>new Promise(resolve=>setTimeout(resolve,ms));
async function until(predicate,ms=2500){
  const deadline=Date.now()+ms;
  do{if(predicate())return;await sleep(18);}while(Date.now()<deadline);
  throw new Error("Expected fixture event did not arrive");
}
(async()=>{
  assert(path.resolve(exe).toLowerCase().startsWith(path.resolve(__dirname,"..","artifacts").toLowerCase()+path.sep));
  assert(["fixture","simulator","exchange","splat","extension","simulate","browser"].includes(scenario));
  const c=await connect(exe,"auto",{CAGE_TOOLSET:"full",CAGE_AI_ROLE:"single",CAGE_AI_ID:"local",CAGE_AI_TOKEN:""});
  const log={version:c.hello.serverInfo.version,scenario,checks:[],calls:[]};
  const dataRoot=path.join(path.dirname(exe),"Data");
  const save=(name,obj)=>{if(folder)fs.writeFileSync(path.join(folder,name+".json"),JSON.stringify(obj,null,2),{flag:"wx"});};
  const ok=(pass,text)=>{assert(pass,text);log.checks.push(text);};
  const args={};
  function fill(obj){
    if(Array.isArray(obj))return obj.map(fill);
    if(obj && typeof obj==="object")return Object.fromEntries(Object.entries(obj).map(([k,v])=>[k,fill(v)]));
    return typeof obj==="string"?obj.replace(/\$(\w+)/g,(_,id)=>{assert(Object.hasOwn(args,id),id);return args[id];}):obj;
  }
  const go=async (name,input={})=>(await c.tool("cage_"+name,input)).data;
  const topic=async id=>{
    const t=await go("tool_catalog",{topic:id});
    assert.equal(t.id,id);
    return t.steps;
  };
  async function example(step,extra={}){
    const values={...fill(step.arguments),...extra};
    const t=performance.now();
    const {data,image}=await c.tool(step.name,values);
    const label=step.name+(values.action?"."+values.action:"")+(values.operation?"."+values.operation:"");
    log.calls.push({name:label,ms:Math.round((performance.now()-t)*100)/100,ok:data?.ok!==false,image:!!image});
    if(folder){
      const dest=String(log.calls.length).padStart(2,"0")+"-"+label;
      save(dest,data);
      if(image)fs.writeFileSync(path.join(folder,dest+(image.startsWith("iVBOR")?".png":".jpg")),Buffer.from(image,"base64"),{flag:"wx"});
    }
    assert(data?.ok!==false,label+" returned "+String(data?.code));
    return {data,image};
  }
  const run=async(s,e)=>(await example(s,e)).data;
  let active;
  try{
    if(folder)fs.mkdirSync(folder,{recursive:false});
    if(scenario==="extension"){
      const steps=await topic("extension");
      const list=await run(steps[0]);
      const match=list.tools.find(t=>t.provider==="canvas-stdio" && t.tool==="fit_canvas");
      ok(match,"only the explicitly approved canvas helper");
      args.provider=match.provider;args.tool=match.tool;
      const definition=await run(steps[1]);
      ok(definition.description&&definition.inputSchema.required.includes("width"),"same schema and case as advertised");
      const invoked=await run(steps[2]);
      const data=invoked.result.structuredContent;
      ok(invoked.external&&data.x===350&&data.y===0&&data.width===900&&data.height===900,"extension returns the calculated values");
      return;
    }
    const status=await go("status"), con=await go("connection",{action:"status"}), team=await go("team",{action:"status"});
    ok(status.version===version&&status.session===+session&&con.session===+session&&status.desktopReady&&status.inputAllowed&&
      con.minimized&&!con.control&&team.mode==="single"&&!team.lease&&!(await go("guard")).paused,"verified isolated test session and version");
    if(scenario==="fixture"){
      assert.equal(path.basename(events),"fixture-"+fixture+".txt");
      const read=()=>fs.readFileSync(events,"utf8").trim().split(/\r?\n/).map(l=>l.trim().split(" ").at(-1));
      const count=k=>read().filter(x=>x===k).length;
      const seq=await topic("live");
      const target=(await run(seq[0])).find(w=>w.foreground);
      ok(target.pid===+fixture&&target.title==="CageUGC Control Fixture","fixture only");
      args.window=target.window;
      const initial=read().length;
      const began=await run(seq[1]);active=began.stream;args.stream=active;
      ok(began.running&&began.editable,"start returns editable stream");
      const frame=await example(seq[2]);
      ok(frame.image&&frame.data.sequence>0&&frame.data.running,"new frame while key is down");
      const changed=await run(seq[3],{revision:frame.data.revision});
      ok(changed.keys.includes("W")&&changed.keys.includes("D")&&changed.revision===began.revision+1,"adjust without releasing W");
      await until(()=>read().slice(initial).includes("down-D"));
      const end=await run(seq[4]);active=null;
      await until(()=>read().slice(initial).includes("up-W"));
      const keys=read().slice(initial);save("key-events",keys);
      ok(end.stopped&&!end.running&&keys.join(",")==="down-W,down-D,up-D,up-W","stop releases D then W, no duplicate input");
      const clicks=count("increment");
      const desktop=await topic("desktop");
      const original=await run(desktop[2]);
      ok(original.frame&&original.width>0&&original.height>0,"desktop frame dimensions");
      const local=await example(desktop[3],{region:[.48,.38,.4,.25]});
      ok(local.image&&local.data.engine==="local"&&/MANGO/i.test(local.data.recognition.text),"native region read from fixture");
      ok((await run(desktop[4])).dryRun&&clicks===count("increment"),"preview of a click sends nothing");
      const click=await run(desktop[5]);
      await until(()=>count("increment")===clicks+1);
      ok(click.receipt.anySubmitted&&click.observation.ok,"click followed by resulting state");
      ok((await run(desktop[6])).p95Ms>=0,"per-connection latency");
      const ui=await topic("ui"), snapshot=await run(ui[0]);
      args.ref=snapshot.elements.find(e=>e.name==="Advance"&&e.role==="Button")?.ref;
      assert(args.ref);
      const hit=await run(ui[1],{rev:snapshot.rev});
      await until(()=>count("increment")===clicks+2);
      const diff=await run(ui[2],{rev:snapshot.rev});
      ok(hit.state&&diff.rev>snapshot.rev,"UI references and delta use actual revisions");
      const checkpoint=await topic("checkpoint");
      const preview=await run(checkpoint[1]);args.approval=preview.approval;
      const check=await run(checkpoint[2]);args.run=check.receipt.run;
      ok(check.receipt.passed&&check.receipt.completed===2,"validated parameterized plan executed");
      const timeline=await run(checkpoint[3]),stats=await run(checkpoint[4]);
      ok(timeline.recent.length>0&&stats.groups[0].p95>=0,"trace and workbench percentiles");
      const receipt=await run(checkpoint[5]);
      const report=path.join(dataRoot,receipt.file);
      ok(receipt.receipt&&sha(report)===receipt.sha256,"new anonymized ZIP has the reported digest");
      const plan=[{action:"operate",steps:[{action:"click",point:[.25,.20]},
        {action:"waitSignal",timeoutMs:180,stopWhen:[{kind:"color",id:"missing",color:"#02FDEC",region:[.2,.43,.05,.1]}]}]}];
      const approval=(await go("checkpoint",{action:"validate",steps:plan})).approval;
      const failure=await go("checkpoint",{action:"run",window:args.window,steps:plan,approval});
      save("uncertain",failure);
      await until(()=>count("increment")===clicks+3);
      ok(!failure.ok&&failure.receipt.retryRequired,"sub-batch click remains marked after later timeout");
      await assert.rejects(go("checkpoint",{action:"resume",window:args.window,steps:plan,approval,run:failure.receipt.run}),{code:"CG360"});
      ok(count("increment")===clicks+3&&!read().includes("wrong-target"),"no implicit retry or ambiguous click");
      return;
    }
    if(scenario==="browser"){
      const {createServer}=require("node:http");
      const server=createServer((req,res)=>{
        res.setHeader("content-type","text/html; charset=utf-8");
        res.end('<title>Cage guide</title><label>标题<input type="text" aria-label="标题" id="entry"></label>'+
          '<select aria-label="画布"><option value="1">小</option><option value="2">大</option></select>'+
          '<input type="password" aria-label="密码"><p id="reply">Ready</p>'+
          '<script>document.querySelector("#entry").oninput=e=>document.querySelector("#reply").textContent=e.target.value==="示例"?"Accepted":"Other"</script>');
      });
      await new Promise(r=>server.listen(0,"127.0.0.1",r));
      let openPage;
      try{
        args.url="http://127.0.0.1:"+server.address().port+"/";
        const browser=await topic("browser");
        const opened=await run(browser[0]);openPage=args.page=opened.page;
        const form=await run(browser[1]);args.ref=form.elements.find(e=>e.name==="标题")?.ref;
        assert(args.ref);
        const filled=await run(browser[2],{rev:form.rev});
        ok(filled.submitted&&filled.valueVerified&&filled.state.rev>form.rev&&filled.state.text.includes("Accepted")&&
          !JSON.stringify(filled.state).includes("示例"),"value confirmed without returning the typed value");
        const selector=filled.state.elements.find(e=>e.name==="画布");
        const chosen=await go("browser",{action:"select",page:args.page,rev:filled.state.rev,ref:selector.ref,value:"大"});
        ok(chosen.submitted&&chosen.valueVerified,"selected option checked");
        await assert.rejects(go("browser",{action:"fill",page:args.page,rev:chosen.state.rev,name:"密码",value:"blocked"}),{code:"CG357"});
        ok(true,"protected element rejected");
        ok((await run(browser[3])).closed,"independent page closed");
        openPage=null;
      }finally{
        if(openPage)await go("browser",{action:"close",page:openPage}).catch(()=>{});
        server.close();
      }
      return;
    }
    const projects=path.join(dataRoot,"Simulator","Projects");
    const source=path.join(projects,"Poster.save.json");
    const immutable=sha(source);
    const sim=(action,a={})=>go("simulator",{action,...a});
    const token=Date.now().toString(36);
    if(scenario==="simulator"){
      const recipe=await topic("simulator");
      const st=await run(recipe[0]);assert(st.ready);
      args.project=(await run(recipe[1])).projects.find(p=>p==="Poster.save.json");assert(args.project);
      const prior=st.running?await sim("inspect"):null;
      assert(!prior?.dirty);
      const opened=await run(recipe[2],prior?{revision:prior.revision}:{});
      const state=await run(recipe[3]);
      const definition=await run(recipe[4]);
      ok(definition.upstream.inputSchema.properties.op&&definition.allowed.includes("add")&&
        !definition.allowed.includes("setScriptSync"),"web editor interface and Cage allowed operations");
      args.id=state.nodes.find(n=>n.kind==="container").id;
      assert(args.id&&opened.path===args.project);
      const changed=await run(recipe[5],{revision:state.revision});
      ok(changed.dirty&&changed.nodeCount===state.nodeCount+1&&changed.revision>state.revision,"single unsaved change in active editor");
      await assert.rejects(sim("close",{revision:changed.revision}),{code:"CG585"});
      await assert.rejects(sim("save",{revision:state.revision}),{code:"CG585"});
      args.copy="Guide-"+token;
      const saved=await run(recipe[6],{revision:changed.revision});
      ok(saved.path===args.copy+".save.json"&&!saved.dirty,"saved as new project, stale revision and dirty-close rejected");
      const preview=await run(recipe[7]),frame=await example(recipe[8]);
      ok(preview.visiblePlay&&frame.image?.startsWith("iVBOR")&&frame.data.width>0,"visible play and PNG");
    }
    if(scenario==="simulate"){
      const recipe=await topic("simulate");
      const status=await sim("status");
      if(!status.running)await sim("open",{path:"Poster.save.json"});
      const definition=await run(recipe[0]);
      ok(definition.allowed.includes("step")&&!definition.allowed.includes("video"),"manual clock capabilities");
      const start=await run(recipe[1]);
      ok(start.running&&!start.mountError,"manual play");
      const next=await run(recipe[2]);
      const state=await run(recipe[3]);
      ok(next.frame>0&&state.frame===next.frame&&state.time>0,"manual clock advances once");
      const shot=await example(recipe[4]);
      ok(shot.image?.startsWith("iVBOR")&&shot.data.frame===state.frame,"step verified in screenshot");
      const stopped=await run(recipe[5]);
      ok(stopped.running===false,"play stopped");
    }
    if(scenario==="exchange"){
      const recipe=await topic("exchange");
      const status=await sim("status");
      if(!status.running)await sim("open",{path:"Poster.save.json"});
      const before=await run(recipe[0]);assert(!before.dirty);
      args.new="Export-"+token;
      const schema=await run(recipe[1]);
      ok(schema.allowed.includes("save"),"editor supports export");
      const output=await run(recipe[2],{revision:before.revision});
      ok(output.bytes>100&&sha(path.join(projects,output.path))===output.sha256,"export size and SHA-256");
      const existing=fill(recipe[2].arguments);
      await assert.rejects(sim("export",{...existing,revision:before.revision}),{code:"CG585"});
      await assert.rejects(sim("export",{...existing,path:"../outside.save.json",revision:before.revision}),{code:"CG586"});
      const listed=await run(recipe[3]);
      ok(listed.imports.includes(output.path)&&listed.projects.includes(output.path),"new export listed, collision and traversal rejected");
      const after=await run(recipe[4],{revision:before.revision});
      ok(after.nodeCount===before.nodeCount&&!after.path,"import detached from original file");
      if(after.dirty)await sim("save",{path:"Import-"+token+".save.json",revision:after.revision});
    }
    if(scenario==="splat"){
      const recipe=await topic("splat");
      const st=await run(recipe[0]);assert(st.ready&&st.fit);
      args.picture=(await run(recipe[1])).pictures.find(p=>p==="hud.png");assert(args.picture);
      const fit=await example(recipe[2]);
      args.project=fit.data.project;
      ok(fit.data.count===128&&fit.data.verifiedCount===128&&fit.data.textLayers>0&&fit.image,"generated 128 verified units and editable text");
      const prior=st.running?await sim("inspect"):null;
      assert(!prior?.dirty);
      ok((await run(recipe[3],prior?{revision:prior.revision}:{})).visiblePlay,"generated project in visible play");
      const frame=await example(recipe[4]);
      ok(frame.image?.startsWith("iVBOR"),"mirrored project frame");
    }
    ok(immutable===sha(source),"original save unchanged");
  }catch(err){log.failure=String(err.message).slice(0,300);throw err;}
  finally{
    if(active)await c.tool("cage_live",{action:"stop",stream:active}).catch(()=>{});
    c.close();
    save("report",log);
    console.log(JSON.stringify({scenario,checks:log.checks.length,calls:log.calls.length,passed:!log.failure}));
  }
})().catch(e=>{console.error(e.code,e.message);process.exitCode=1;});
