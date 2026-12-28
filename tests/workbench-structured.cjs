// Opt-in real child-session checks. Run only against the dedicated fixture.
const assert=require("node:assert/strict");
const http=require("node:http");
const {connect}=require("./mcp-client.cjs");
const [exe,sid,pid,suite="all"]=process.argv.slice(2);
const settings={CAGE_AI_ID:"local",CAGE_AI_ROLE:"single",CAGE_AI_TOKEN:"",CAGE_TOOLSET:"core"};
async function run(){
  const client=await connect(exe,+sid,settings);
  const call=async(name,args={})=>(await client.tool("cage_"+name,args)).data;
  const evidence={checks:[]},check=name=>evidence.checks.push(name);
  const server=http.createServer((req,res)=>{
    res.setHeader("Content-Type","text/html; charset=utf-8");
    res.end('<!doctype html><title>独立网页测试</title><body style="margin:64px;font:18px Segoe UI;min-height:1500px"><label>关卡名<input name="level"></label><label>模式<select><option>经典</option><option>超限</option></select></label><button id="confirm">预览</button><button>同名</button><button>同名</button><input type="password" placeholder="保密" value="never-return-this"><output></output><script>document.querySelector("#confirm").onclick=()=>{document.querySelector("output").textContent="已就绪 "+document.querySelector("input").value+" "+document.querySelector("select").value}</script>');
  });
  let page;
  try{
    const status=await call("status"),team=await call("team",{action:"status"});
    assert.equal(status.session,+sid);assert(status.desktopReady&&status.inputAllowed);
    assert(team.mode==="single"&&!team.lease);
    assert(!(await call("guard")).paused);
    const w=(await call("windows")).find(w=>w.pid===+pid&&w.foreground);
    assert.equal(w?.title,"CageUGC Control Fixture");
    const window=w.window;
    evidence.version=status.version;
    if(suite!=="browser"){
      const first=await call("ui",{window,action:"observe"});
      const ref=first.elements.find(e=>e.name==="Advance"&&e.role==="Button");
      assert(ref);
      const quiet=await call("ui",{action:"diff",rev:first.rev,window});
      assert.equal(quiet.changed,false);
      const act=await call("ui",{window,action:"invoke",rev:first.rev,ref:ref.ref,delta:true});
      assert(act.ok&&act.state.changed);
      const diff=await call("ui",{window,action:"diff",rev:first.rev});
      assert(diff.changed&&diff.rev>first.rev&&diff.window===window);
      assert((diff.updated.length+diff.added.length)>0);
      const focused=await call("ui",{action:"observe",window,scope:"controls"});
      assert(focused.count<first.count);
      const result=await call("operate",{window,view:"diff",steps:[{action:"click",target:"Advance"}]});
      assert(result.observation?.state?.changed);
      evidence.diff={fullBytes:Buffer.byteLength(JSON.stringify(first)),quietBytes:Buffer.byteLength(JSON.stringify(quiet)),changedBytes:Buffer.byteLength(JSON.stringify(diff)),added:diff.added.length,removed:diff.removed.length,updated:diff.updated.length};
      check("unchanged / changed / controls / batch diff");
    }
    if(suite==="diff")return;
    await new Promise(resolve=>server.listen(0,"127.0.0.1",resolve));
    const b=async(action,args={})=>call("browser",{action,page,...args});
    await assert.rejects(b("open",{url:"javascript:alert(1)"}),e=>e.code==="CG357");
    const initial=await b("open",{url:"http://127.0.0.1:"+server.address().port});
    page=initial.page;
    const views=await call("windows");
    const shown=views.find(v=>v.title.includes("独立网页")&&v.foreground);
    if(!shown)await call("window_switch",{window:initial.window});
    assert(!JSON.stringify(initial).includes("never-return-this"));
    const secret=initial.elements.find(v=>v.type==="password");
    assert(secret.blocked);
    const stranger=await connect(exe,+sid,settings);
    try {await assert.rejects(stranger.tool("cage_browser",{action:"observe",page}),e=>e.code==="CG357");}finally{stranger.close();}
    await assert.rejects(b("click",{name:"同名",rev:initial.rev}),e=>e.code==="CG357");
    await assert.rejects(b("fill",{rev:initial.rev,ref:secret.ref,value:"sample"}),e=>e.code==="CG357");
    check("scheme / duplicate / protected element / page owner");
    const now=await b("observe");
    const filled=await b("fill",{name:"关卡名",value:"测试副本",rev:now.rev});
    await assert.rejects(b("click",{name:"预览",rev:now.rev}),e=>e.code==="CG357");
    const option=filled.state.elements.find(e=>e.role==="combobox");
    const selected=await b("select",{ref:option.ref,value:"超限",rev:filled.state.rev});
    const changed=await b("click",{name:"预览",rev:selected.state.rev});
    assert(changed.state.text.includes("已就绪 测试副本 超限"));
    assert((await b("wait",{text:"已就绪"})).ok);
    assert((await b("wait",{text:"不会显示",timeoutMs:140})).timedOut);
    const observed=await b("observe");
    assert((await b("scroll",{rev:observed.rev,delta:440})).ok);
    check("open / fill / select / click / stale / wait / timeout / scroll");
    assert((await b("close")).closed);page=undefined;
    check("close");
  }finally{
    if(page)await call("browser",{page,action:"close"}).catch(()=>{});
    server.close();client.close();console.log(JSON.stringify(evidence,null,2));
  }
}
run().catch(e=>{console.error(e.code,e.message,e.stack);process.exitCode=1});
