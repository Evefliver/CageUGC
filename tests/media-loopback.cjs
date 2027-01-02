const {chromium}=require('playwright'), cp=require('node:child_process'), assert=require('node:assert/strict');
const [exe,ff,dir]=process.argv.slice(2);
const proc=cp.spawn(exe,['--media-check',ff,dir],{windowsHide:true,stdio:['pipe','pipe','inherit']});
const password=require('node:crypto').randomUUID();
proc.stdin.write(password+'\n');
let ready=false;
proc.on('exit',code=>{if(!ready||code)process.exitCode=1});
proc.stdout.on('data',b=>{
 console.log(b.toString().trim());
 if(!ready&&b.toString().includes('Ready')){ready=true;verify().catch(e=>{console.error(e);process.exitCode=1}).finally(()=>proc.stdin.end('\n'))}
});
async function verify(){
 const browser=await chromium.launch({channel:"msedge",headless:true});
 try{
   const page=await browser.newPage();
   page.on('pageerror',e=>console.log('page error',e.message));
   page.on('console',m=>console.log(m.type(),m.text().slice(0,120)));
   await page.goto('http://127.0.0.1:49887/');
   await page.selectOption('#mode','password'); await page.selectOption('#desk','main');
   await page.fill('#code','invalid');await page.click('#connect');
   await page.waitForSelector('#msg.bad',{timeout:4000});
   console.log("PASS unauthorized denied");
   await page.fill('#code',password);await page.click('#connect');
   try{await page.waitForFunction(()=>document.querySelector('video').videoWidth===640&&document.querySelector('video').currentTime>0.3,null,{timeout:18000})}
   finally{console.log("viewer",await page.locator('#msg').textContent())}
   assert(await page.isDisabled('#take')); console.log("PASS real WebRTC 640x360 / view only");
   await page.waitForFunction(()=>channel.readyState==='open',null,{timeout:8000});
   await page.selectOption('#quality','smooth');
   await page.waitForTimeout(2000);
   assert(await page.evaluate(()=>peer.connectionState==='connected'&&channel.readyState==='open'&&document.querySelector('video').currentTime>1));
   console.log("PASS control channel & quality switch",await page.locator('#msg').textContent());
   await page.click('#exit');
 }finally{await browser.close()}
}
