// CageUGC integration example. Requires Node.js 22+, no packages.
// Default: stdio MCP. With --http 46282: MCP Streamable HTTP + plain JSON.
"use strict";
const { createServer } = require("node:http");
const { randomUUID } = require("node:crypto");
const { createInterface } = require("node:readline");
const tool = {
  name: "fit_canvas",
  description: "将图片等比放进画布，计算居中的尺寸和边距。所有数值都是像素。",
  inputSchema: {
    type: "object",
    properties: Object.fromEntries(["width", "height", "canvasWidth", "canvasHeight"]
      .map((key, i) => [key, { type: "integer", minimum: 1, maximum: 100000,
        ...(i === 2 ? { default: 1600 } : i === 3 ? { default: 900 } : {}) }])),
    required: ["width","height"],
    additionalProperties: false
  },
  annotations: {readOnlyHint:true}
};
function fit({width, height, canvasWidth=1600, canvasHeight=900}) {
  if (![width,height,canvasWidth,canvasHeight].every(n => Number.isSafeInteger(n) && n>0 && n<=100000))
    throw new Error("尺寸应为 1–100000 的整数。");
  const scale=Math.min(canvasWidth/width,canvasHeight/height);
  const w=Math.round(width*scale),h=Math.round(height*scale);
  return {width:w,height:h,x:Math.floor((canvasWidth-w)/2),y:Math.floor((canvasHeight-h)/2)};
}
function reply({id, method, params={}}) {
  if (id===undefined) return null;
  const envelope={jsonrpc:"2.0",id};
  switch(method) {
    case "initialize":
      return {...envelope,result:{protocolVersion:"2025-11-25",serverInfo:{name:"canvas-helper",version:"1.0.0"},capabilities:{tools:{}}}};
    case "tools/list":
      return {...envelope,result:{tools:[tool]}};
    case "tools/call":
      if (params.name===tool.name) {
        try {
          const data=fit(params.arguments);
          return {...envelope, result:{content:[{type:"text",text:JSON.stringify(data)}],structuredContent:data}};
        } catch(e) {
          return {...envelope, result:{isError:true,content:[{type:"text",text:e.message}]}};
        }
      }
      break;
    case "ping": return {...envelope,result:{}};
  }
  return {...envelope,error:{code:-32601,message:"Unsupported method"}};
}
if (process.argv[2]!=="--http") {
  createInterface({input:process.stdin,crlfDelay:Infinity}).on("line",line=>{
    try {const packet=reply(JSON.parse(line)); if(packet) console.log(JSON.stringify(packet));}
    catch {console.log(JSON.stringify({jsonrpc:"2.0",id:null,error:{code:-32700,message:"Invalid JSON"}}));}
  });
} else {
  const sessions=new Set();
  const server=createServer(async(req,res)=>{
    const send=(n,data)=>{res.writeHead(n,{"content-type":"application/json"});res.end(data===undefined?undefined:JSON.stringify(data));};
    if(req.headers.origin || req.headers.host!=="127.0.0.1:"+server.address().port) return send(403);
    if(req.url==="/info"&&req.method==="GET")return send(200,{provider:"canvas-helper",version:1});
    if(req.url==="/mcp"&&req.method==="DELETE"){sessions.delete(req.headers["mcp-session-id"]);return send(204);}
    if(req.method!=="POST")return send(405);
    let body="";
    try {
      req.setEncoding("utf8");
      for await (const chunk of req) {body+=chunk; if(body.length>65536)return send(413);}
      const input=JSON.parse(body);
      if(req.url==="/fit")return send(200,fit(input));
      if(req.url!=="/mcp")return send(404);
      if(input.method==="initialize"){
        const id=randomUUID();
        sessions.add(id);res.setHeader("Mcp-Session-Id",id);
      }else if(!sessions.has(req.headers["mcp-session-id"])||req.headers["mcp-protocol-version"]!=="2025-11-25")return send(404);
      const packet=reply(input);
      if(packet===null)return send(202);
      if(input.method!=="tools/call")return send(200,packet);
      res.writeHead(200,{"content-type":"text/event-stream","cache-control":"no-cache"});
      res.write(": ready\n\n");
      res.end("event: message\ndata: "+JSON.stringify(packet)+"\n\n");
    } catch {send(400,{error:"invalid_input"});}
  });
  server.listen(Number(process.argv[3]??46282),"127.0.0.1",()=>console.log(JSON.stringify({port:server.address().port})));
}
