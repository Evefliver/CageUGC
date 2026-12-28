// Only public stdio calls. No viewer, child desktop or input for these tests.
"use strict";
const assert=require("node:assert/strict");
const fs=require("node:fs");
const {connect}=require("./mcp-client.cjs");
function matches(spec,val,at) {
  if (!spec || typeof spec!=="object") return;
  const kind=Array.isArray(val)?"array":val===null?"null":typeof val;
  if (spec.type) assert([spec.type].flat().some(t=> t===kind || (t==="integer"&&Number.isInteger(val))),at+" type");
  if (spec.enum) assert(spec.enum.includes(val), at+" not in enum");
  if (kind==="object") {
    for(const k of spec.required||[]) assert(Object.hasOwn(val,k),at+" missing "+k);
    for(const [k,v] of Object.entries(val)) {
      if(spec.additionalProperties===false) assert(spec.properties?.[k],at+" extra "+k);
      matches(spec.properties?.[k]||spec.additionalProperties,v,at+"."+k);
    }
  }
  if(kind==="number") {
    assert(val>=(spec.minimum??-Infinity)&&val<=(spec.maximum??Infinity),at+" range");
    if(spec.multipleOf) assert(val%spec.multipleOf===0,at+" multipleOf");
  }
  if(kind==="array") {
    assert(val.length>=(spec.minItems??0)&&val.length<=(spec.maxItems??Infinity),at+" size");
    if(spec.uniqueItems)assert.equal(new Set(val).size,val.length,at+" duplicates");
    val.forEach((v,i)=>matches(spec.items,v,at+"["+i+"]"));
  }
}
function schema(s,key) {
  if (!s||typeof s!=="object")return;
  for(const field of s.required||[]) assert(s.properties?.[field],key+" required "+field);
  if(Object.hasOwn(s,"default"))matches(s,s.default,key+" default");
  if(s.enum) {
    assert.equal(s.enum.length,new Set(s.enum).size,key+" enum");
    for(const option of s.enum)matches(s,option,key+" enum");
  }
  for(const [k,v] of Object.entries(s.properties||{}))schema(v,key+"."+k);
  if(s.items)schema(s.items,key+"[]");
}
async function audit(exe,profile,expected) {
  const client=await connect(exe,"auto",{CAGE_TOOLSET:profile});
  const query=async args=>(await client.tool("cage_tool_catalog",args)).data;
  try{
    const report={profile,version:client.hello.serverInfo.version,tools:0,readOnly:0,topics:[],examples:0,local:0};
    assert(client.hello.capabilities.resources && client.hello.capabilities.tools);
    assert.match(client.hello.instructions,/优先 cage_live/);
    assert(client.hello.capabilities.prompts);
    const prompts=(await client.request("prompts/list",{})).result.prompts;
    assert.equal(prompts.length,4);
    for(const {name} of prompts) {
      const prompt=(await client.request("prompts/get",{name,arguments:{goal:"接入检查"}})).result.messages[0];
      assert.equal(prompt.role,"user");
      assert.match(prompt.content.text,/接入检查/);
      assert.match(prompt.content.text,/用户本人/);
    }
    assert.equal((await client.request("prompts/get",{name:"invalid"})).error.code,-32602);
    const all=(await client.request("tools/list",{})).result.tools;
    assert.equal(all.length,expected);
    assert.equal(all[0].name,"cage_live");
    const table=await query({});
    const index=await query({topic:"index"});
    assert.equal(table.preferred.realtime,all[0].name);
    assert.equal(index.topics[0].id,"live");
    const map=new Map(all.map(t=>[t.name,t]));
    const resources=(await client.request("resources/list",{})).result.resources;
    assert.deepEqual(resources.map(v=>v.name),["index",...index.topics.map(t=>t.id)]);
    assert.deepEqual((await client.request("resources/templates/list",{})).result.resourceTemplates,[]);
    assert.equal((await client.request("resources/read",{uri:"cage://guide/../index"})).error.code,-32002);
    for(const row of table.tools) {
      const spec=map.get(row.name);
      assert(spec,row.name);
      const detail=await query({tool:row.name});
      assert.equal(detail.name,row.name);
      assert.equal(detail.title,spec.annotations.title);
      assert.equal(detail.category,spec.annotations.cageCategory);
      assert.deepEqual(detail.inputSchema,spec.inputSchema);
      assert.deepEqual(detail.annotations,spec.annotations);
      assert.equal(row.description,spec.description);
      assert.equal(detail.description,row.description);
      assert.match(spec.description,/[\u4e00-\u9fff]/);
      assert.equal(spec.annotations.readOnlyHint,row.readOnly);
      assert.equal(spec.inputSchema.additionalProperties,false);
      if(row.readOnly){
        assert.equal(spec.annotations.destructiveHint,false,row.name);
        report.readOnly++;
      }
      schema(spec.inputSchema,spec.name);
      for(const id of detail.topics)assert(index.topics.some(t=>t.id===id));
      for(const alias of detail.aliases)assert.deepEqual(await query({tool:alias}),detail);
      report.tools++;
    }
    assert.equal(report.tools,expected);
    const definitions=[];
    for(const ref of resources){
      const body=(await client.request("resources/read",{uri:ref.uri})).result.contents[0];
      assert.equal(body.uri,ref.uri);
      const topic=await query({topic:ref.name});
      assert.deepEqual(JSON.parse(body.text),topic);
      if(ref.name==="index") continue;
      report.topics.push(topic.id);
      assert(topic.title && topic.summary && topic.requires && topic.steps.length>0);
      definitions.push(topic);
      for(const step of topic.steps){
        const {name,arguments:args,expect,effect}=step;
        assert(map.has(name),"hidden "+name);
        assert(expect && effect);
        matches(map.get(name).inputSchema,args,topic.id+":"+name);
        // These public operations are handled locally and require no connection.
        if((name==="cage_checkpoint"&&args.action==="validate")||
           (name==="cage_operate"&&args.dryRun===true)||
           (name==="cage_live"&&args.action==="status")||name==="cage_key_list"){
          const got=await client.tool(name,args);
          assert(got.data.ok!==false);
          if(name==="cage_checkpoint")assert(got.data.approval && got.data.applied===false);
          if(name==="cage_operate")assert(got.data.dryRun);
          report.local++;
        }
        report.examples++;
      }
    }
    for(const code of ["CG110","CG309","CG332","CG333","CG335","CG360","CG585","CG593","CG815","CG821"])
      assert((await query({code})).recovery.length>10);
    for(const args of [{topic:"other"},{tool:"made-up"},{code:"INVALID"},{topic:"live",tool:"cage_live"}])
      await assert.rejects(query(args),{code:"CG113"});
    if(profile!=="full"){
      await assert.rejects(query({tool:"cage_network"}),{code:"CG113"});
      if(profile==="core"){
        assert(!report.topics.includes("simulator"));
        assert.equal((await client.request("resources/read",{uri:"cage://guide/simulator"})).error.code,-32002);
        await assert.rejects(query({tool:"ugc_assets"}),{code:"CG113"});
      }
    }
    if(profile==="full"){
      for(const name of ["cage_input","cage_extension","cage_anchor_delete","cage_settings_set"])
        assert.equal(map.get(name).annotations.destructiveHint,true);
      assert.equal(map.get("cage_extension").annotations.openWorldHint,true);
      assert.equal(map.get("cage_ui").annotations.readOnlyHint,false);
      if(process.argv[3])fs.writeFileSync(process.argv[3],JSON.stringify({hello:client.hello,tools:all,index,definitions},null,2),{flag:"wx"});
    }
    return report;
  }finally{client.close();}
}
(async()=>{
  const result=[];
  for(const [profile,count] of [["core",26],["qx",45],["full",78]])
    result.push(await audit(process.argv[2],profile,count));
  console.log(JSON.stringify(result,null,2));
})().catch(e=>{console.error(e);process.exitCode=1});
