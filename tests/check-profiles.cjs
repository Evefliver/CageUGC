const assert = require("node:assert/strict");
const { connect } = require("./mcp-client.cjs");
(async () => {
  const results = [];
  for(const name of ["core","qx","full"]){
    const c = await connect(process.argv[2], "auto", { CAGE_TOOLSET: name });
    try {
      const tools = (await c.request("tools/list",{})).result.tools;
      const catalog = (await c.tool("cage_tool_catalog")).data;
      assert.equal(catalog.profile,name);
      assert.equal(catalog.count,tools.length);
      assert.deepEqual(catalog.tools.map(t=>t.name),tools.map(t=>t.name));
      assert.equal(tools[0].name,"cage_live");
      assert.equal(catalog.preferred.realtime,"cage_live");
      assert(tools.some(t=>t.name==="cage_browser"));
      assert.equal(tools.some(t=>t.name==="cage_simulator"),name!=="core");
      assert.equal(tools.some(t=>t.name==="cage_qx"),name!=="core");
      if(name!=="full"){
        const omitted=await c.request("tools/call",{name:"cage_network"});
        assert.equal(omitted.error.code,-32602);
      }
      results.push({name,count:tools.length,bytes:Buffer.byteLength(JSON.stringify(tools))});
    } finally { c.close() }
  }
  assert(results[0].bytes<results[1].bytes && results[1].bytes<results[2].bytes);
  console.log(JSON.stringify(results,null,2));
})().catch(e=>{console.error(e);process.exitCode=1});
