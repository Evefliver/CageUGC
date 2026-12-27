import {connect} from './cage-lib.mjs';
import {fileURLToPath} from 'node:url';
import {join} from 'node:path';
import {readdirSync} from 'node:fs';
const repoRoot=fileURLToPath(new URL('../../../',import.meta.url));
function defaultExe(){
  for (const rel of ['release','artifacts/release']){
    const releaseDir=join(repoRoot,...rel.split('/'));
    try{
      const names=readdirSync(releaseDir,{withFileTypes:true}).filter(d=>d.isDirectory()&&/^CageUGC-.+-win-x64$/.test(d.name)).map(d=>d.name);
      names.sort((a,b)=>b.localeCompare(a,undefined,{numeric:true}));
      if(names.length) return join(releaseDir,names[0],'CageUGC.exe');
    }catch{ /* release folder not extracted yet */ }
  }
  return join(repoRoot,'artifacts/release','CageUGC-1.0.0-win-x64','CageUGC.exe');
}
const EXE=process.env.CAGEUGC_EXE ?? defaultExe();
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
const cmd=process.argv[2]||'classify';
const arg=process.argv[3];
const c=await connect(EXE, 180000);
const log=(...a)=>console.log(...a);
async function yuan(){ const ws=(await c.tool('cage_windows')).data; const w=ws.find(x=>x.process==='YuanShen'); if(!w) throw new Error('找不到原神窗口'); return w.window; }
let WIN=null; async function win(){ return WIN ??= await yuan(); }
async function state(){ const w=await win(); const r=await c.tool('cage_page_state',{window:w}); return r.data; }
async function focus(){ const w=await win(); await c.tool('cage_window_switch',{window:w}); }
async function esc(){ const w=await win(); await c.tool('cage_window_switch',{window:w}); await c.tool('cage_input',{window:w,action:'key',value:'Escape'}); await sleep(700); }
async function flow(name){ const r=await c.tool('cage_workflow_run',{name}); const d=r.data; if(!d.ok){ throw new Error('flow '+name+' failedAt '+d.failedAt+': '+JSON.stringify(d.steps[d.steps.length-1])); } return d; }
async function waitPage(target, ms=40000){ const t=Date.now(); let s; do{ s=await state(); if(s.page===target) return s; await sleep(900); }while(Date.now()-t<ms); throw new Error('waitPage '+target+' timeout, last='+(s&&s.page)+' score='+(s&&s.score)); }
async function toEditor(){ for(let i=0;i<14;i++){ const s=await state(); if(s.page==='yx.editor') return s; if(s.page==='yx.local_archives'){ log('  [toEditor] list → 编辑第一张'); await flow('yx.list_edit_first'); return await waitPage('yx.editor', 50000); } if(s.page==='yx.world'){ log('  [toEditor] world → qianxing'); await flow('genshin.qianxing'); await waitPage('yx.local_archives', 30000); continue; } if(s.page===null){ await sleep(1000); continue; } log('  [toEditor] page='+s.page+' → ESC'); await esc(); } throw new Error('toEditor failed'); }
async function toList(){ for(let i=0;i<14;i++){ const s=await state(); if(s.page==='yx.local_archives') return s; if(s.page==='yx.world'){ log('  [toList] world → qianxing'); await flow('genshin.qianxing'); return await waitPage('yx.local_archives', 30000); } if(s.page==='yx.editor'){ log('  [toList] editor → 保存并退出'); await flow('yx.editor_exit_save'); await waitPage('yx.world', 40000); continue; } log('  [toList] page='+s.page+' → ESC'); await esc(); } throw new Error('toList failed'); }
async function openExt(){ let s=await state(); if(s.page==='yx.ext_system') return s; if(s.page!=='yx.editor') s=await toEditor(); for(let i=0;i<3;i++){ if(s.page==='yx.ext_system') return s; log('  [openExt] editor → yx.ext_open (try '+(i+1)+')'); try{ await flow('yx.ext_open'); s=await waitPage('yx.ext_system', 12000); }catch(e){ log('  [openExt] retry: '+String(e.message).slice(0,90)); await esc(); s=await state(); if(s.page==='yx.drawer'){ await esc(); s=await state(); } if(s.page!=='yx.editor') s=await toEditor(); } } if(s.page!=='yx.ext_system') throw new Error('openExt failed'); return s; }
async function editAch(){ let s=await state(); if(s.page==='yx.ach_dialog') return s; if(s.page!=='yx.ext_system') s=await openExt(); log('  [editAch] → yx.ach_edit_open'); await flow('yx.ach_edit_open'); return await waitPage('yx.ach_dialog', 8000); }
try{
  if(cmd==='classify'){ const s=await state(); log(JSON.stringify({page:s.page,score:s.score,matched:s.matched,pages:(s.pages||[]).map(p=>p.name+':'+p.score).join(' ')})); }
  else if(cmd==='to-editor'){ const s=await toEditor(); log('OK page='+s.page+' score='+s.score); }
  else if(cmd==='to-list'){ const s=await toList(); log('OK page='+s.page+' score='+s.score); }
  else if(cmd==='open-ext'){ const s=await openExt(); log('OK page='+s.page+' score='+s.score); }
  else if(cmd==='edit-ach'){ const s=await editAch(); log('OK page='+s.page+' score='+s.score); }
  else if(cmd==='run'){ const d=await flow(arg); log('OK '+arg+' tookMs='+d.tookMs+' steps='+d.steps.length); }
  else if(cmd==='shot'){ const w=await win(); const r=await c.tool('cage_window_capture',{window:w}); const fs=await import('node:fs'); fs.writeFileSync(arg, Buffer.from(r.image,'base64')); log('saved '+arg); }
  else if(cmd==='flow-list'){ const r=await c.tool('cage_workflow_list'); log(r.data.workflows.map(w=>w.name+'('+w.steps+')').join(' ')); }
  else { log('usage: yx.mjs classify|to-editor|to-list|open-ext|edit-ach|run <flow>|shot <file>|flow-list'); }
} finally { c.close(); }
