"use strict";
// End-to-end tests for *only* the isolated WPF test harness in SetupTests.cs.
const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
const net=require("node:net");
const {connect}=require("./mcp-client.cjs");
const sleep=ms=>new Promise(ok=>setTimeout(ok,ms));
const exe=process.argv[2];
const root=path.dirname(path.resolve(exe)),teamFile=path.join(root,"Data","team.json");
if(!root.includes("qa-120-studio")||!fs.existsSync(path.join(root,"CageUGC.Tests.exe"))||fs.existsSync(teamFile))throw Error("fresh test install only");
const passed=[];
const ok=(v,name)=>{if(!v)throw Error(name);passed.push(name);};
const T="cage_team_setup",A="cage_ai_sessions",E="cage_extension_setup",D="cage_doctor",S="cage_shared";
async function main(){
  const client=await connect(exe,"auto",{CAGE_TOOLSET:"core",CAGE_AI_ID:"local",CAGE_AI_ROLE:"single",CAGE_AI_TOKEN:""});
  let worker,stale;
  try{
    const call=async(name,args,who=client)=>{
      const result=(await who.tool(name,args)).data;
      if(/cg1_[a-f0-9]{64}|[a-f0-9]{48,}|CAGE_AI_TOKEN|"(key|token|digest)":"[a-f0-9]{48,}"/i.test(JSON.stringify(result)))throw Error("credential leaked");
      return result;
    };
    const blocked=async(fn,code,label)=>{await assert.rejects(fn,{code});passed.push(label);};
    const wait=async(r,state,label)=>{
      ok(!!r.ticket&&!r.applied&&r.state==="pending",label+" requested");
      let cur;
      for(let i=0;i<75;i++){
        cur=await call(D,{action:"approval",ticket:r.ticket});
        if(!["pending","running"].includes(cur.state))break;
        await sleep(80);
      }
      ok(cur.state===state&&cur.applied===(state==="applied"),label+" "+cur.state);
    };
    ok(client.hello.capabilities.prompts,"prompts registered");
    const prompts=(await client.request("prompts/list",{})).result.prompts;
    ok(prompts.length===4,"four teaching prompts");
    const doctor=await call(D,{action:"check"});
    ok(doctor.viewer&&doctor.facts.ai.modelTested===false&&doctor.facts.team.mode==="single","diagnose without child or model");
    ok((await call(D,{action:"guide",scope:"extensions"})).guidance.includes("验证码"),"sensitive prompt");
    ok((await call(T,{action:"open"})).opened,"navigate to settings");
    const current=await call(T,{action:"status"});
    ok(current.revision==="new"&&current.canConfigure,"first revision");
    const plan={mode:"external",members:["edit","tester"]};
    ok((await call(T,{action:"plan",...plan})).preview&&!fs.existsSync(teamFile),"preview creates no policy");
    for(const extra of [{members:["operator"]},{members:["é"]},{members:[3]},{mode:"builtin"},{members:["x","X"]},{mode:"external",self:"edit"}])
      await blocked(()=>call(T,{action:"apply",revision:current.revision,...extra}),"CG815","invalid change rejected");
    stale=await connect(exe);
    const saved=await call(T,{action:"apply",revision:current.revision,...plan});
    ok(saved.self==="coordinator"&&saved.changed,"external coordinator activated");
    const after=await call(T,{action:"status"});
    ok(after.caller.role==="coordinator"&&after.members.length===2,"same live connection kept");
    await blocked(()=>call(T,{action:"apply",revision:"new",mode:"single"}),"CG815","old revision rejected");
    await blocked(()=>call(T,{action:"status"},stale),"CG802","other connection did not gain permissions");
    ok(!(await call(D,{action:"check"},stale)).ready,"stale identity has redacted guidance");
    const local=JSON.parse(fs.readFileSync(teamFile,"utf8"));
    worker=await connect(exe,"auto",{CAGE_AI_ID:"tester",CAGE_AI_ROLE:"worker",CAGE_AI_TOKEN:local.workers.tester});
    ok(!(await call(T,{action:"status"},worker)).canConfigure,"read-only worker");
    for(const [name,args] of [[T,{action:"apply",revision:after.revision,mode:"single"}],[E,{action:"status"}],[A,{action:"status"}]])
      await blocked(()=>call(name,args,worker),"CG803","worker may not administer "+name);
    ok(!(await call(T,{action:"apply",revision:after.revision,...plan})).changed,"no-op preserves leases");
    await wait(await call(T,{action:"copy_profile",member:"tester",revision:after.revision}),"declined","decline copy");
    let rule=await call(T,{action:"rule",revision:after.revision,rule:"quick",priority:3,defaultSeconds:8,maxSeconds:10,maxTotalSeconds:16});
    ok(rule.rules.length===2,"custom lease");
    const {revision}=await call(T,{action:"remove_rule",rule:"quick",revision:rule.revision});
    const route={revision,area:"playtest",worker:"tester"};
    ok((await call(T,{action:"route",...route})).routes.length===1,"route configured");
    await blocked(()=>call(T,{action:"remove_worker",revision,worker:"tester"}),"CG815","preserve active route");
    const card=await call(S,{action:"task_create",area:"playtest",title:"分身试玩",text:"只准备任务，不发送。"});
    ok((await call(S,{action:"task_suggest",key:card.key})).suggestions[0].choice.worker==="tester","suggest assigned worker");
    ok(!(await call(A,{action:"status"})).running,"no service started implicitly");
    let draft=await call(A,{action:"draft",key:card.key,revision:card.revision});
    ok(draft.draftId&&!draft.sent,"board to draft only");
    await blocked(()=>call(A,{action:"draft",text:"replace"}),"CG815","unverified overwrite refused");
    ok(!(await call(A,{action:"draft",draftId:draft.draftId,text:"本地草稿"})).sent,"replace own draft");
    await blocked(()=>call(A,{action:"submit",thread:"missing",draftId:draft.draftId}),"CG815","no send without service");
    const slot=net.createServer();
    await new Promise(r=>slot.listen(0,"127.0.0.1",r));const port=slot.address().port;
    await new Promise(r=>slot.close(r));
    ok((await call(E,{action:"api_config",port})).api.port===port,"configure port");
    await blocked(()=>call(E,{action:"grant",client:"probe"}),"CG815","member binding required");
    const data={action:"grant",client:"probe",worker:"tester",scopes:["status"]};
    await wait(await call(E,data),"declined","decline grant");
    ok((await call(E,{action:"status"})).api.clients.length===0,"decline creates no client");
    await wait(await call(E,data),"applied","grant on device");
    const started=await call(E,{action:"api_start"});
    ok(started.api.running&&started.api.clients[0].worker==="tester","local API started");
    const res=await fetch("http://127.0.0.1:"+port+"/v1/tools");
    ok([401,403].includes(res.status),"unauthenticated API blocked");
    await wait(await call(E,{action:"revoke",client:"probe"}),"applied","revoke");
    ok(!(await call(E,{action:"status"})).api.running,"last client stops server");
    await blocked(()=>call(E,{action:"import",config:{env:{TEST:"sample"}}}),"CG815","no inline credentials");
    const provider="canvas-stdio",tool="fit_canvas";
    await wait(await call(E,{action:"demo"}),"applied","sample imported");
    await wait(await call(E,{action:"connect",provider}),"applied","sample connected");
    ok(!(await call(E,{action:"tools",provider})).tools[0].shared,"off by default");
    await wait(await call(E,{action:"share",provider,tool}),"applied","share one tool");
    const fit=await call("cage_extension",{action:"call",provider,tool,input:{width:500,height:500}});
    ok(fit.result.structuredContent.x===350,"local calculation end to end");
    ok(!(await call(E,{action:"unshare",provider,tool})).shared,"unshare");
    ok((await call("cage_extension",{action:"list"})).tools.length===0,"allow list empty");
    ok(!(await call(E,{action:"disconnect",provider})).connected,"external disconnected");
    ok((await call(T,{action:"remove_route",...route})).routes.length===0,"remove route");
    const removed=await call(T,{action:"remove_worker",worker:"tester",revision});
    ok(!removed.members.includes("tester"),"remove worker");
    await blocked(()=>call(T,{action:"status"},worker),"CG802","old worker no longer valid");
    await call(T,{action:"apply",mode:"single",revision:removed.revision});
    ok((await call(T,{action:"status"})).caller.role==="single","leader returns to single role");
    const state=await call(T,{action:"status"});
    await call(T,{action:"apply",mode:"builtin",revision:state.revision,self:"edit"});
    ok((await call(T,{action:"status"})).caller.role==="worker","built-in handoff downgrades caller");
    await blocked(()=>call(T,{action:"apply",mode:"external",revision:state.revision}),"CG803","no self promotion");
    console.log(JSON.stringify({version:client.hello.serverInfo.version,checks:passed.length,passed,modelCalls:0},null,2));
  }finally{worker?.close();stale?.close();client.close();}
}
main().catch(e=>{console.error(e.message,e.code,passed.slice(-3));process.exitCode=1;});
