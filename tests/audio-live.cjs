const {spawn} = require('node:child_process')
const readline = require('node:readline')
const assert = require('node:assert/strict')
const hash=b=>require('node:crypto').createHash('sha256').update(b).digest('hex')
// Opt-in live check. Run with an idle clone, the viewer minimized and local playback disabled.
// The calibration tone is generated in the clone. Do not write captured audio or stream IDs to disk.
assert(process.argv[2] && process.argv[3]==='--silent-clone','node tests/audio-live.cjs <CageUGC.exe> --silent-clone')
const child=spawn(process.argv[2],['mcp','--auto'],{windowsHide:true,stdio:['pipe','pipe','pipe']})
let id=0
const pending=new Map()
readline.createInterface({input:child.stdout}).on('line',line=>{
  let msg=JSON.parse(line)
  if(pending.has(msg.id)) pending.get(msg.id)(msg)
})
function ask(method,params){
  return new Promise((resolve,reject)=>{
    const num=++id
    const t=setTimeout(()=>reject(Error('timeout '+method)),23000)
    pending.set(num,r=>{clearTimeout(t);pending.delete(num);if(r.error)reject(Error(JSON.stringify(r.error)));else resolve(r.result)})
    child.stdin.write(JSON.stringify({jsonrpc:'2.0',id:num,method,params})+'\n')
  })
}
async function call(name,args={},show=true) {
  const r=await ask('tools/call',{name:'cage_'+name,arguments:args})
  const report=JSON.parse(r.content[0].text), audio=r.content.find(c=>c.type==='audio')
  if(audio){
    const b=Buffer.from(audio.data,'base64')
    assert.equal(audio.mimeType,'audio/wav');assert.equal(b.toString('ascii',0,4),'RIFF')
    assert.equal(b.readUInt32LE(24),48000);assert.equal(b.readUInt32LE(40),b.length-44)
    assert.equal(b.length,44+2*report.frames)
    let peak=0;for(let j=44;j<b.length;j+=2)peak=Math.max(peak,Math.abs(b.readInt16LE(j)))
    assert.equal(peak,report.peak)
    report.wav={sha:hash(b),size:b.length}
  }
  if(show)console.log(JSON.stringify({name,report},(k,v)=>k==='stream'||k==='notice'?undefined:v))
  return {v:report,error:r.isError,audio}
}
const delay=t=>new Promise(r=>setTimeout(r,t))
async function run(){
 const hello=await ask('initialize',{protocolVersion:'2025-11-25',capabilities:{},clientInfo:{name:'CageUGC-audio-check',version:'1'}})
 child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
 const tools=(await ask('tools/list',{})).tools
 console.log(JSON.stringify({version:hello.serverInfo.version,count:tools.length,tools:tools.map(t=>t.name).filter(n=>n.startsWith("cage_audio_"))}))
 const host=(await call('connection',{action:'status'})).v
 assert(host.session>0 && host.minimized && host.audioGuard && host.audioRoute==='monitor' && !host.control)
 const team=(await call('team',{action:'status'},false)).v
 assert(team.mode==='single' && !team.lease && !team.pending?.length)
 const info=(await call('audio_status')).v
 assert(info.session===host.session && info.enabled && info.allowed && !info.externalPlaybackRequested)
 assert(!info.recording && !info.retained)
 assert(info.endpoint.available)
 for(const durationMs of [100,200,480,731,1120]) {const row=await call('audio_listen',{durationMs,includeAudio:false});assert(row.v.signal==='silent' && row.v.frames===durationMs*48)}
 const r=await call('audio_test')
 assert(r.v.testPassed && r.audio && r.v.frames===1200*48)
 const guard=await call('audio_listen',{pid:host.viewerPid,durationMs:150})
 assert(guard.error && guard.v.code==='CG363')
 const test=await call('audio_listen',{durationMs:380,includeAudio:false})
 assert(!test.error && !test.audio && test.v.signal==="silent" && test.v.frames===380*48)
 const pid=info.workerPid
 const per=await call('audio_listen',{durationMs:500,pid})
 assert(!per.error && per.v.frames===24000 && per.v.signal==='silent')
 const job=await call('audio_start',{durationMs:2800})
 assert(!job.error)
 const stream=job.v.stream
 try {

  const part=await call('audio_read',{stream,durationMs:300,waitMs:1100})
  assert(!part.error && part.v.frames===14400 && part.v.signal==="silent")

  const next=await call('audio_read',{stream,offset:part.v.next,durationMs:350,waitMs:1200,includeAudio:false})
  assert(next.v.frames===16800 && !next.error && next.v.offset===part.v.next && !next.audio)
 } finally {assert((await call('audio_stop',{stream})).v.stopped)}
 assert((await call('audio_read',{stream})).error)
 assert(!(await call('audio_status')).v.retained)
 const bad=await call('audio_listen',{durationMs:0})
 assert(bad.error && bad.v.code==='CG113')
 const denied=await call('audio_listen',{pid:"wrong"})
 assert(denied.error && denied.v.code==='CG113')
 const second=await call('audio_start',{durationMs:450,pid})
 assert(!second.error)
 const tail=await call('audio_read',{stream:second.v.stream,waitMs:1400,durationMs:1000})
 assert(!tail.error && !tail.v.running && tail.v.frames===21600)
 assert((await call('audio_read',{stream:second.v.stream,offset:tail.v.next})).v.frames===0)
 const conflict=await call('audio_start',{durationMs:100})
 assert(conflict.error && conflict.v.code==='CG364')
 assert((await call('audio_stop',{stream:second.v.stream})).v.stopped)
 const canceled=await call('audio_start',{durationMs:10000})
 assert(!canceled.error)
 const pendingRead=call('audio_read',{stream:canceled.v.stream,durationMs:3000,waitMs:4500})
 await delay(120)
 assert((await call('audio_stop',{stream:canceled.v.stream})).v.stopped)
 assert((await pendingRead).error)
 assert(!(await call('audio_status')).v.retained)
 const session=await call('audio_start',{durationMs:30000})
 assert(!session.error)
 // Close the stdio client with an in-flight recording. A second client must see no retained job.
 child.stdin.end()
 await new Promise(resolve=>child.once('exit',resolve))
 const secondClient=spawn(process.argv[2],['mcp','--auto'],{windowsHide:true,stdio:['pipe','pipe','pipe']})
 const again=new Promise((resolve,reject)=>{
  const t=setTimeout(()=>{secondClient.stdin.end();reject(Error("timeout"))},7500)
  readline.createInterface({input:secondClient.stdout}).on('line',line=>{
   const r=JSON.parse(line)
   if(r.id===2){ clearTimeout(t);secondClient.stdin.end();resolve(JSON.parse(r.result.content[0].text)) }
  })
 })
 for(const cmd of [{id:1,method:"initialize",params:{protocolVersion:"2025-11-25",capabilities:{},clientInfo:{name:"Cage audio recheck",version:"1"}}},
  {method:"notifications/initialized"},{id:2,method:"tools/call",params:{name:"cage_audio_status",arguments:{}}}])
    secondClient.stdin.write(JSON.stringify({jsonrpc:"2.0",...cmd})+'\n')
 const last=await again
 assert(last.session===host.session && !last.retained && !last.recording)
 console.log("PASS client exit released audio")
}
run().catch(e=>{console.error(e);process.exitCode=1}).finally(()=>{if(!child.stdin.writableEnded)child.stdin.end()})
