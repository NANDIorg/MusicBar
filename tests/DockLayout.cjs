'use strict'
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm')
const assert=require('node:assert/strict')
const source=fs.readFileSync(path.resolve(__dirname,'../src/Dock.html'),'utf8')
const script=source.match(/<script>([\s\S]*?)<\/script>/)[1]
const id={},switches=[],presets=[],stack=[],m=new Map(),eventListeners={}
let grid,body
const noop=()=>{}
function canvas2d(el){
 return {scale(){el.draws++},beginPath:noop,lineTo:noop,stroke:noop,closePath:noop,fill:noop,arc:noop,
  createLinearGradient(){return {addColorStop:noop}}}
}
for(const match of source.slice(source.indexOf('<body>'),source.indexOf('<script>')).matchAll(/<(\/?)(\w+)([^>]*)>/g)){
 const [,end,tag,attributes]=match
 if(end){assert.equal(stack.pop().tag,tag);continue}
 const attrs=Object.fromEntries([...attributes.matchAll(/([\w-]+)(?:="([^"]*)")?/g)].map(([,k,v])=>[k,v??true]))
 const cls=new Set((attrs.class||'').split(' '))
 const el={tag,parent:stack.at(-1),id:attrs.id,value:attrs.value,hidden:!!attrs.hidden,disabled:!!attrs.disabled,checked:!!attrs.checked,
  open:false,attrs,showModal(){this.open=true},close(){this.open=false},
  classList:{add:k=>cls.add(k),remove:k=>cls.delete(k),contains:k=>cls.has(k),toggle:(k,on)=>on?cls.add(k):cls.delete(k)},
  style:{setProperty(k,v){this[k]=v}},setAttribute(k,v){attrs[k]=v},clientWidth:348,clientHeight:92,draws:0,getContext(){return canvas2d(this)}
 }
 if(el.id){assert(!id[el.id]);id[el.id]=el}
 if(tag==='body')body=el
 if(tag==='input'&&attrs.type==='checkbox'&&stack.some(p=>p.id==='layoutForm'))switches.push(el)
 if(tag==='button'&&el.parent.classList.contains('presets'))presets.push(el)
 if(cls.has('settingsGrid'))grid=el
 if(!['input','img'].includes(tag)&&!attributes.endsWith('/'))stack.push(el)
}
assert.equal(switches.length,11)
assert.deepEqual(switches.map(s=>+s.value).sort((a,b)=>a-b),Array.from({length:11},(_,i)=>1<<i))
assert.deepEqual(presets.map(s=>+s.value),[2047,2016,1055])
const events=(k,cb)=>eventListeners[k]=cb
const document={body,hidden:false,getElementById:name=>{assert(id[name],name);return id[name]},addEventListener:events,
 querySelector:key=>{assert.equal(key,'.settingsGrid');return grid},
 querySelectorAll:key=>({'#layoutForm input':switches,'.presets button':presets})[key]}
const requests=[],urls=new Set(),problems=[]
let nextURL=0,mode='ok',deferState,deferSave,deferCover,deferCommand
let snapshot={layout:2047,points:[{cpu:22,gpu:43,temp:42,ram:8,ramMax:32,vram:4096,vramMax:8192}],artist:'Test',title:'One',available:true,playing:true,prev:true,next:true,toggle:true,liked:true,volume:35,art:0,track:1}
const response=(n=200,data)=>({ok:n>=200&&n<300,status:n,json:async()=>data,blob:async()=>({mock:true})})
const wait=()=>new Promise(resolve=>setImmediate(resolve))
async function fetch(url,request={}){
 requests.push([url,request])
 assert.equal(request.headers['X-Dock-Key'],'test-key')
 if(url==='/state'){
  if(deferState)return new Promise(r=>deferState=r)
  if(mode==='offline')throw Error('offline')
  return response(200,snapshot)
 }
 if(url==='/cover'){
  if(deferCover)return new Promise(r=>deferCover=r)
  return response(mode==='cover-fail'?500:200)
 }
 assert.equal(request.method,'POST')
 assert.equal(request.body,undefined)
 if(url.startsWith('/layout/')){
  assert.equal(request.headers['X-Dock-Track'],undefined)
  if(deferSave)return new Promise(r=>deferSave=r)
  if(mode==='offline')throw Error('offline')
  if(mode==='error')return response(500)
  const mask=Number(url.slice(8))
  assert(mask>=0&&mask<=2047&&(mask&63)!==0)
  snapshot={...snapshot,layout:mask}
  return response(204)
 }
 if(url.startsWith('/cmd/')){
  assert.equal(request.headers['X-Dock-Track'],String(snapshot.track))
  if(deferCommand)return new Promise(r=>deferCommand=r)
  return response(mode==='error'?409:204)
 }
 throw Error(url)
}
const ctx=vm.createContext({document,window:{addEventListener:events,devicePixelRatio:2},fetch,location:{hash:'#test-key'},sessionStorage:{getItem:k=>m.get(k),setItem:(k,v)=>m.set(k,v)},history:{replaceState:noop},AbortSignal:{timeout:noop},navigator:{},URL:{createObjectURL(){const u='blob:'+(++nextURL);urls.add(u);return u},revokeObjectURL:u=>urls.delete(u)},setInterval:noop,clearTimeout:noop,setTimeout:noop})
vm.runInContext(script,ctx,{filename:'Dock.html'})
const submit=()=>id.layoutForm.onsubmit({preventDefault:noop})
const visible=name=>{for(let node=id[name];node;node=node.parent)if(node.hidden)return false;return true}
const count=url=>requests.filter(r=>r[0]===url).length
function verifyMask(mask){
 const expected={metrics:mask&31,cpuPanel:mask&1,gpuPanel:mask&2,tempPanel:(mask&4)&&!(mask&2),heat:(mask&4)&&(mask&2),
  memory:mask&24,ramPanel:mask&8,vramPanel:mask&16,player:mask&32,artwork:(mask&32)&&(mask&64),
  previous:(mask&32)&&(mask&128),next:(mask&32)&&(mask&128),toggle:(mask&32)&&(mask&128),heart:(mask&32)&&(mask&256),
  buttons:(mask&32)&&(mask&384),volume:(mask&32)&&(mask&512),clock:mask&1024,song:mask&32,artist:mask&32,customize:true,expand:true}
 for(const [name,on] of Object.entries(expected))assert.equal(visible(name),!!on,mask+' '+name)
 assert.equal(id.dashboard.classList.contains('single'),!(mask&31)||!(mask&32))
 assert(['cpuPanel','gpuPanel','tempPanel','ramPanel','vramPanel','player'].some(visible),'empty dashboard '+mask)
}
function checkEdits(mask){
 for(const el of switches) {
  const bit=+el.value
  assert.equal(el.checked,!!(mask&bit))
  assert.equal(el.disabled,!(mask&32)&&bit>=64&&bit<=512)
 }
 for(const b of presets)assert.equal(b.attrs['aria-pressed'],String(+b.value===mask))
 assert.equal(id.save.disabled,!(mask&63))
 assert.equal(id.layoutHint.classList.contains('error'),!(mask&63))
}
async function checkReconnect(){
 const commands=()=>requests.filter(([url])=>url.startsWith('/cmd/')).map(([url])=>url)
 const original=snapshot
 snapshot={...snapshot,layout:2047,available:true,liked:null,art:0,track:42}
 for(const change of [{},{canReconnectLike:false},{canReconnectLike:'true'},{canReconnectLike:true,available:false}]){
  ctx.paint({...snapshot,...change})
  assert(visible('heart')&&id.heart.disabled&&!visible('reconnectLike'))
  await id.heart.onclick();await id.reconnectLike.onclick()
 }
 snapshot={...snapshot,canReconnectLike:true}
 await ctx.poll();await ctx.poll()
 assert(!visible('heart')&&visible('reconnectLike')&&!id.reconnectLike.disabled)
 assert.match(id.reconnectLike.attrs['aria-label'],/Восстановить.*лайка/)
 ctx.applyLayout(2047-256)
 assert(!visible('reconnectLike')&&!visible('heart'))
 await id.reconnectLike.onclick()
 ctx.applyLayout(2047)
 await id.heart.onclick()
 assert.deepEqual(commands(),[],'no reconnection without an explicit press')
 deferCommand=true
 const pending=id.reconnectLike.onclick()
 assert(id.reconnectLike.disabled)
 assert.equal(id.toast.textContent,'Восстанавливаю связь в фоновом режиме…')
 assert.equal(requests.at(-1)[1].headers['X-Dock-Track'],'42')
 await id.reconnectLike.onclick();await id.heart.onclick()
 assert.deepEqual(commands(),['/cmd/reconnect-like'])
 snapshot={...snapshot,liked:false}
 deferCommand(response(204));deferCommand=null;await pending
 assert.match(id.toast.textContent,/Связь восстановлена.*Лайк не менялся/)
 assert(visible('heart')&&!id.heart.disabled&&!visible('reconnectLike'))
 assert.equal(id.heart.attrs['aria-pressed'],'false')
 await id.reconnectLike.onclick()
 assert.deepEqual(commands(),['/cmd/reconnect-like'],'reconnect must not like the track')
 await id.heart.onclick()
 snapshot={...snapshot,liked:true}
 await ctx.poll()
 assert.equal(id.heart.attrs['aria-pressed'],'true')
 await id.heart.onclick()
 assert.deepEqual(commands(),['/cmd/reconnect-like','/cmd/like','/cmd/unlike'])
 snapshot={...snapshot,liked:null}
 await ctx.poll();mode='offline';await ctx.poll()
 assert(id.reconnectLike.disabled)
 await id.reconnectLike.onclick()
 mode='error';await ctx.poll();await id.reconnectLike.onclick()
 assert.match(id.toast.textContent,/Откройте Яндекс Музыку на ПК один раз/)
 assert(visible('reconnectLike')&&!id.reconnectLike.disabled)
 assert.deepEqual(commands(),['/cmd/reconnect-like','/cmd/like','/cmd/unlike','/cmd/reconnect-like'])
 mode='ok';snapshot=original;await ctx.poll()
 console.log('OK explicit reconnect only, correct track, no duplicate clicks, like/unlike, offline and failed reconnect')
}
async function main(){
 await wait()
 verifyMask(2047)
 assert.equal(id.status.textContent,'ПК подключён')
 let valid=0,rejected=0
 for(let mask=0;mask<=2047;mask++){
  ctx.editLayout(mask);checkEdits(mask)
  if(!(mask&63)){
   const before=requests.length
   await submit();assert.equal(requests.length,before)
   rejected++;continue
  }
  const before=['cpu','gpu','temp'].map(p=>id[p+'g'].draws)
  ctx.paint({...snapshot,layout:mask});verifyMask(mask)
  for(const [i,p] of ['cpu','gpu','temp'].entries())assert.equal(id[p+'g'].draws-before[i],+visible(p+'Panel'))
  valid++
 }
 assert.equal(valid,2016);assert.equal(rejected,32)
 console.log('OK '+valid+' valid layouts, '+rejected+' rejected empty layouts, all switches, visibility and paint paths')
 const before=requests.length
 for(const b of presets){
  id.customize.onclick();assert(id.settings.open);checkEdits(2047)
  b.onclick();checkEdits(+b.value);id.cancel.onclick();assert(!id.settings.open);verifyMask(2047)
 }
 assert.equal(requests.length,before)
 for(const b of presets){
  id.customize.onclick();b.onclick();await submit();assert(!id.settings.open)
  assert.equal(requests.at(-1)[0],'/layout/'+b.value)
  verifyMask(+b.value);assert.equal(snapshot.layout,+b.value)
 }
 console.log('OK presets, cancel, successful POST, shared layout')
 const toggle=bit=>{const el=switches.find(s=>+s.value===bit);assert.equal(el.disabled,false);el.checked=!el.checked;el.onchange()}
 id.customize.onclick();presets[0].onclick();toggle(64);toggle(32);checkEdits(1951);toggle(32);checkEdits(1983)
 mode='error';await submit();assert(id.settings.open);assert(id.layoutHint.classList.contains('error'));assert(!id.save.disabled);verifyMask(1055)
 mode='offline';await submit();assert(id.settings.open);assert(id.layoutHint.classList.contains('error'));assert(!id.cancel.disabled);verifyMask(1055)
 mode='ok';deferSave=true
 const pending=submit();assert(id.save.disabled&&id.cancel.disabled);assert(switches.every(s=>s.disabled));assert(presets.every(b=>b.disabled))
 let esc=false;id.settings.oncancel({preventDefault:()=>esc=true});assert(esc)
 const n=requests.length;await submit();assert.equal(requests.length,n)
 deferSave(response(204));deferSave=null;await pending;verifyMask(1983);assert(!id.settings.open)
 console.log('OK switches retain values, save failure, network error, retry, duplicate save and escape blocked while pending')
 snapshot={...snapshot,layout:1}
 deferState=true;const stale=ctx.poll()
 id.customize.onclick();presets[1].onclick();await submit();verifyMask(2016)
 deferState(response(200,{...snapshot,layout:1}));deferState=null;await stale;verifyMask(2016)
 snapshot={...snapshot,layout:2047,title:'Two',artist:'Artist',playing:false,volume:0,liked:false,art:8,track:2}
 await ctx.poll();await wait();verifyMask(2047);assert.equal(urls.size,1)
 assert.equal(id.song.textContent,'Two');assert.equal(id.toggle.ariaLabel,'Воспроизвести');assert.equal(id.heart.attrs['aria-pressed'],'false');assert.equal(id.pct.textContent,'0%')
 assert.equal(id.ramfill.style.width,'25%');assert.equal(id.vramfill.style.width,'50%');assert.equal(id.heat.textContent,'42 °C')
 assert.equal(visible('image'),true)
 snapshot={...snapshot,layout:4,points:[{temp:61}]};await ctx.poll();await wait();verifyMask(4)
 assert.equal(urls.size,0);assert.equal(id.temp.textContent,'61');assert.match(id.tempsc.textContent,/°C/)
 const coverCount=count('/cover')
 snapshot={...snapshot,layout:1985,art:9};await ctx.poll();assert.equal(count('/cover'),coverCount)
 snapshot={...snapshot,layout:2047,points:[{temp:null,cpu:null,gpu:null}],volume:-1,liked:null,art:0}
 await ctx.poll();assert.equal(id.cpu.textContent,'—');assert.equal(id.heat.textContent,'');assert.equal(id.ram.textContent,'—');assert(id.heart.disabled);assert(id.level.hidden&&!id.volumeHint.hidden)
 mode='offline';await ctx.poll();assert(id.toggle.disabled);assert.equal(id.status.textContent,'Нет связи с ПК')
 mode='ok';await ctx.poll();assert(!id.toggle.disabled)
 console.log('OK stale GET after save, desktop changes, track and status changes, missing metrics, hidden artwork, offline and reconnect')
 await checkReconnect()
 deferCover=true;ctx.paint({...snapshot,art:99});ctx.paint({...snapshot,layout:1,art:99});deferCover(response(200));deferCover=null
 await wait();assert.equal(urls.size,0);assert(!visible('image'))
 console.log('OK late artwork cannot reappear when hidden')
 mode='cover-fail';ctx.paint({...snapshot,art:100});await wait()
 mode='ok';ctx.paint({...snapshot,art:100});await wait()
 if(!visible('image'))problems.push('After a non-2xx /cover response the client never retries the same artwork ID.')
 ctx.paint({...snapshot,layout:0})
 if(!visible('metrics')&&!visible('player'))problems.push('A malformed GET /state with layout=0 can hide all content. Real server validates its values.')
 assert.deepEqual(problems,[])
}
main().catch(e=>{console.error(e);process.exitCode=1})
