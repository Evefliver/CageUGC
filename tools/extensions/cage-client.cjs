// Node.js 22+, no dependencies. Set CAGE_API_TOKEN via the local environment.
"use strict";
const {randomUUID}=require("node:crypto");
class Cage {
  #secret;
  constructor(secret=process.env.CAGE_API_TOKEN,port=Number(process.env.CAGE_API_PORT||46281)) {
    if(!secret||!Number.isInteger(port)||port<1024||port>65535)throw Error("Check CAGE_API_TOKEN and CAGE_API_PORT.");
    this.#secret=secret;
    this.port=port;
  }
  async #fetch(path,data,{id=randomUUID(),signal=AbortSignal.timeout(145000)}={}) {
    const result=await fetch("http://127.0.0.1:"+this.port+"/v1/"+path,{
      method:data?"POST":"GET",redirect:"error",signal,
      headers:{Authorization:"Bearer "+this.#secret,"Content-Type":"application/json","X-Cage-Request-Id":id},
      body:data?JSON.stringify(data):undefined
    });
    const packet=await result.json();
    if(!result.ok)throw Object.assign(Error(packet.error?.message||packet.data?.message||"Cage request failed"),
      {status:result.status,packet});
    return packet;
  }
  info(){return this.#fetch("info");}
  async tools(){return (await this.#fetch("tools")).tools;}
  call(name,args={},options) {
    if(!/^cage_[a-z_0-9]+$/.test(name))throw Error("Expected cage_*");
    return this.#fetch("tools/"+name,args,options);
  }
  invoke(provider,tool,input){return this.call("cage_extension",{action:"call",provider,tool,input});}
}
module.exports={Cage};
if(require.main===module)(async()=>{
  const cage=new Cage();
  console.log(await cage.info(),(await cage.tools()).map(x=>x.name));
})().catch(e=>{console.error(e.message);process.exitCode=1;});
