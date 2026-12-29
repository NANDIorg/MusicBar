'use strict'
// Deterministic WebView logic checks. No browser, device or live music commands.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm')
const assert=require('node:assert/strict')
const page=fs.readFileSync(path.resolve(__dirname,'../android/assets/index.html'),'utf8')
const script=page.match(/<script>([\s\S]+?)<\/script>/)[1]
const noop=()=>{},wait=()=>new Promise(resolve=>setImmediate(resolve))
const key='ab'.repeat(24)
function parse(html,parent){
 const stack=[parent]
 for(const [,end,tag,raw] of html.matchAll(/<(\/?)([\w-]+)([^>]*)>/g)){
  if(end){assert.equal(stack.pop().tag,tag);continue}
  const el=new Element(tag)
  for(const [,name,value] of raw.matchAll(/([\w-]+)(?:="([^"]*)")?/g))el.setAttribute(name,value??'')
  stack.at(-1).append(el)
  if(tag!=='input'&&tag!=='img'&&!raw.endsWith('/'))stack.push(el)
 }
 assert.equal(stack.length,1)
}
class Element{
 constructor(tag){
  this.tag=tag;this.tagName=tag.toUpperCase();this.style={setProperty:noop};this.children=[]
  this.dataset={};this.attrs={};this.textContent='';this.className='';this.clientWidth=780
  this.hidden=this.disabled=this.inert=false
  this.classList={toggle:noop}
 }
 setAttribute(k,v){
  this.attrs[k]=v
  if(k.startsWith('data-'))this.dataset[k.slice(5)]=v
  else if(['disabled','inert','hidden'].includes(k))this[k]=true
  else if(k==='class')this.className=v
 }
 getAttribute(k){return this.attrs[k]}
 removeAttribute(k){delete this.attrs[k]}
 set src(v){this.attrs.src=v}
 set innerHTML(html){this.replaceChildren();parse(html,this)}
 append(el){el.parent=this;this.children.push(el)}
 replaceChildren(){this.children=[]}
 get lastElementChild(){return this.children.at(-1)}
 closest(s){
  if(s[0]==='.'?this.className.split(' ').includes(s.slice(1)):s[0]==='['?s.slice(1,-1) in this.attrs:this.tag===s)return this
  return this.parent?.closest(s)
 }
 querySelectorAll(s){
  const [a,b]=s.split(' '),items=[]
  const visit=el=>{
   if(el.closest(b||a)===el&&(!b||el.parent?.closest(a)))items.push(el)
   el.children.forEach(visit)
  }
  this.children.forEach(visit)
  return items
 }
 querySelector(s){return this.querySelectorAll(s)[0]||null}
 addEventListener(type,fn){this['on'+type]=fn}
 focus(){} scrollIntoView(){} setPointerCapture(){}
}
function start(session=key,prefs='',dashboard,publishResult){
 const root=new Element('root')
 root.innerHTML=page.split('<body>')[1].split('<script>')[0]
 const ids={}
 function collect(el){
  const id=el.attrs.id
  if(id){assert(!ids[id],id);ids[id]=el}
  el.children.forEach(collect)
 }
 collect(root)
 const requests=[],store={prefs,ok:true,publications:[],publishResult},urls=new Set()
 const api={dashboard,available:true,track:9,playing:true,toggle:true,prev:true,next:true,volume:62,liked:null,
  art:12,title:'<i>Title</i>',artist:'Test',points:[{cpu:17,gpu:19,temp:57,ram:14,ramMax:32,vram:4096,vramMax:8192}]}
 async function fetch(url,options){
  requests.push({url,options})
  if(store.offline)throw Error('offline')
  if(url==='/state'&&store.deferState){
   const snapshot={...api}
   await new Promise(resolve=>store.deferState=resolve)
   return {ok:true,json:async()=>snapshot}
  }
  if(url==='/state')return {ok:true,json:async()=>({...api})}
  if(url==='/cover')return {ok:true,blob:async()=>({})}
  if(store.defer)return new Promise(resolve=>store.defer=resolve)
  return {ok:true}
 }
 const app={getLayout:()=>store.prefs,saveLayout:v=>{if(store.ok)store.prefs=v;return store.ok},publishLayout(json){
  const sent=JSON.parse(json)
  store.publications.push(sent)
  if(store.publishResult!==undefined)return store.publishResult
  const revision=api.dashboard?.revision||0
  if(sent.revision!==revision)return -1
  api.dashboard={...sent,revision:revision+1}
  return api.dashboard.revision
 }}
 const document={body:root,hidden:false,addEventListener:noop,getElementById:k=>{assert(ids[k],k);return ids[k]},createElement:tag=>new Element(tag)}
 const window={MusicBarApp:app,MUSICBAR_KEY:session,matchMedia:()=>({matches:true})}
 const URL={createObjectURL(){const url='blob:'+api.art;urls.add(url);return url},revokeObjectURL:url=>urls.delete(url)}
 const ctx=vm.createContext({document,window,URL,fetch,AbortController,setInterval:noop,clearTimeout:noop,setTimeout:(fn,delay)=>{if(delay===0)fn()}})
 vm.runInContext(script,ctx,{filename:'index.html'})
 const evaluate=code=>vm.runInContext(code,ctx)
 const active=()=>ids.rail.children.find(el=>!el.inert)
 const act=name=>active().querySelectorAll('[data-act]').find(e=>e.dataset.act===name)
 function swipe(target,dx,dy=0){
  const e={isPrimary:true,button:0,pointerId:1,target,timeStamp:50,clientX:300,clientY:100}
  ids.viewport.onpointerdown(e)
  e.clientX+=dx;e.clientY+=dy;e.timeStamp+=350
  ids.viewport.onpointermove(e)
  ids.viewport.onlostpointercapture({...e,type:'lostpointercapture'})
  ids.viewport.onpointerup({...e,type:'pointerup'})
 }
 return {ctx,ids,store,api,requests,evaluate,active,act,swipe,urls}
}
async function checkSync(){
 const first={widgets:['cpu','gpu'],name:'Нагрузка'},second={widgets:['player'],name:'Плеер'}
 const prefs=JSON.stringify({version:1,active:1,pages:[first,second]})
 const pc=(revision,...pages)=>({pages,revision,version:1})
 const seeded=start(key,prefs,null)
 await wait()
 const {ids,store,api,ctx,evaluate}=seeded
 assert.deepEqual(store.publications,[pc(0,first,second)])
 assert.equal(ids.caption.textContent,'Плеер')
 assert(!JSON.stringify(store.publications).includes('active'))
 api.dashboard=null;await ctx.poll();await ctx.poll()
 assert.equal(store.publications.length,1,'never retry stale null')
 api.dashboard=pc(2,second,first)
 await ctx.poll();assert.equal(ids.caption.textContent,'Плеер')
 assert.equal(JSON.parse(store.prefs).active,0,'selection follows reordered page')
 const node=seeded.active()
 api.dashboard=pc(3,...[second,first].map(({name,widgets})=>({name,widgets})))
 await ctx.poll();assert.equal(seeded.active(),node,'key order does not rebuild the UI')
 ids.nextPage.onclick()
 assert.equal(ids.caption.textContent,'Нагрузка')
 assert.equal(store.publications.length,1,'swipes stay local')
 api.dashboard=pc(4,{name:'Датчики',widgets:['cpu','gpu']},second)
 await ctx.poll();assert.equal(ids.caption.textContent,'Датчики','renamed page still active')
 const bad=[pc(5),pc(5,{name:'Плохой',widgets:['cpu','cpu']}),pc(5,{name:'a\nb',widgets:['gpu']}),
  pc(5,{name:' ',widgets:['clock']}),pc(5,{name:'X',widgets:['constructor']}),pc(2147483648,first),
  pc(5,...Array(13).fill(first)),pc(5,{name:'A'.repeat(25),widgets:['clock']})]
 for(const value of bad){api.dashboard=value;await ctx.poll();assert.equal(ids.caption.textContent,'Датчики')}
 const failed=start(key,prefs,null,0),old=start(key,prefs),empty=start('',prefs,null)
 await wait()
 for(const app of [failed,old,empty]){
  await app.ctx.poll();await app.ctx.poll()
  assert.equal(app.ids.caption.textContent,'Плеер')
  assert.equal(app.store.publications.length,app===failed?1:0)
 }
 old.ids.edit.onclick();old.ids.name.oninput({target:{value:'Локально'}})
 old.ids.save.onclick()
 assert.equal(old.ids.caption.textContent,'Локально')
 assert(!old.store.publications.length,'no publication without dashboard field')
 console.log('OK one-time phone import, old PC, absent key, stale null, schema, property order and selection')

 api.dashboard=pc(5,first,second)
 const pointer={target:seeded.active(),isPrimary:true,button:0,pointerId:42,timeStamp:50,clientX:520,clientY:100}
 ids.viewport.onpointerdown(pointer)
 pointer.clientX=100
 ids.viewport.onpointermove(pointer)
 await ctx.poll()
 assert.equal(ids.caption.textContent,'Датчики','no remount mid-swipe')
 ids.viewport.onlostpointercapture({...pointer,type:'lostpointercapture'})
 ids.viewport.onpointerup({...pointer,timeStamp:300,type:'pointerup'})
 assert.equal(ids.caption.textContent,'Плеер','remote applied after the completed swipe')
 assert.deepEqual(JSON.parse(store.prefs).pages,[first,second])
 ids.edit.onclick()
 ids.name.oninput({target:{value:'Черновик'}})
 api.dashboard=pc(6,first,{name:'Версия ПК',widgets:['player']})
 await ctx.poll()
 assert.equal(evaluate('selected().name'),'Черновик')
 assert(!ids.conflict.hidden&&ids.save.hidden)
 ids.save.onclick()
 assert.equal(store.publications.length,1,'no unconfirmed overwrite')
 ids.usePC.onclick()
 assert(ids.editor.hidden);assert.equal(ids.caption.textContent,'Версия ПК')
 ids.edit.onclick();ids.name.oninput({target:{value:'С телефона'}})
 api.dashboard=pc(7,first,second)
 ids.save.onclick()
 assert(!ids.editor.hidden)
 assert.equal(store.publications.at(-1).revision,6,'compare against original PC revision')
 await wait()
 assert(!ids.conflict.hidden)
 assert.equal(evaluate('selected().name'),'С телефона')
 ids.usePhone.onclick()
 assert(ids.editor.hidden)
 assert.equal(api.dashboard.revision,8)
 assert.equal(api.dashboard.pages[1].name,'С телефона')
 assert.deepEqual(Object.keys(store.publications.at(-1)).sort(),['pages','revision','version'])
 assert.deepEqual(Object.keys(store.publications.at(-1).pages[1]).sort(),['name','widgets'])
 assert.equal(JSON.parse(store.prefs).active,1)
 store.deferState=true
 const older=ctx.poll()
 ids.edit.onclick();ids.name.oninput({target:{value:'Назад не откатывать'}});ids.save.onclick()
 store.deferState();store.deferState=null;await older
 assert.equal(ids.caption.textContent,'Назад не откатывать')
 assert.equal(api.dashboard.revision,9)
 ids.edit.onclick();ids.name.oninput({target:{value:'Отклонено'}})
 store.publishResult=-2;ids.save.onclick()
 assert(!ids.editor.hidden);assert.match(ids.toast.textContent,/не принял/)
 assert.equal(JSON.parse(store.prefs).pages[1].name,'Назад не откатывать')
 ids.cancel.onclick()
 store.publishResult=undefined
 ids.edit.onclick()
 api.dashboard=pc(10,first,second)
 await ctx.poll();ids.cancel.onclick()
 assert.equal(ids.caption.textContent,'Плеер')
 console.log('OK no mid-swipe clobber, GET delayed past save, explicit conflict choice, rejection and cancellation')

 store.offline=true;await ctx.poll()
 ids.edit.onclick();ids.name.oninput({target:{value:'Без кабеля'}});ids.save.onclick()
 assert(ids.editor.hidden);assert.equal(ids.caption.textContent,'Без кабеля')
 assert(JSON.parse(store.prefs).pending)
 const restarted=start(key,store.prefs,pc(11,first,second))
 await wait();assert.equal(restarted.ids.caption.textContent,'Без кабеля')
 assert(!restarted.ids.resolve.hidden)
 assert.equal(restarted.store.publications.length,0)
 restarted.ids.resolve.onclick();restarted.ids.usePhone.onclick()
 assert.equal(restarted.store.publications[0].revision,11)
 assert.equal(restarted.api.dashboard.pages[1].name,'Без кабеля')
 assert(!JSON.parse(restarted.store.prefs).pending)
 assert(restarted.ids.resolve.hidden)
 console.log('OK offline editing survives restart, explicit reconciliation, no unprompted push to existing PC')
}
async function main(){
 const noKey=start('','broken')
 await noKey.ctx.poll()
 assert.equal(noKey.requests.length,0);assert(noKey.act('toggle').disabled)
 assert.equal(noKey.ids.caption.textContent,'Обзор')
 assert(!noKey.ids.hint.hidden)
 const {ctx,ids,store,api,requests,evaluate,active,act,swipe,urls}=start()
 await wait()
 assert.deepEqual(requests.map(r=>r.url),['/state','/cover'])
 assert(ids.hint.hidden)
 assert.equal(active().querySelector('.songName').textContent,api.title)
 assert.equal(active().querySelector('.number').textContent,'17%')
 assert.equal(active().querySelector('.degrees').textContent,'57 °C')
 assert.equal(active().querySelector('.vram small').textContent,'4 / 8 ГБ')
 assert.equal(active().querySelector('.volume output').textContent,'62%')
 assert.equal(urls.size,1)
 assert.equal(ctx.paths([{cpu:0},{cpu:null},{cpu:29}],'cpu').line.match(/M/g).length,2)
 assert.equal(ctx.paths([{}],'cpu').line,'')
 console.log('OK startup without key, invalid prefs, artwork, missing samples, player and real sensor fields')
 assert(act('like').disabled&&act('reconnect-like').hidden)
 await ctx.activate(act('like'));await ctx.activate(act('reconnect-like'))
 api.canReconnectLike=true;await ctx.poll()
 assert(act('like').hidden&&!act('reconnect-like').disabled)
 assert(!requests.some(r=>r.url.startsWith('/cmd/')))
 store.defer=true
 const pending=ctx.activate(act('reconnect-like'))
 await ctx.activate(act('reconnect-like'))
 api.liked=false;store.defer({ok:true});store.defer=null;await pending
 assert.match(ids.toast.textContent,/Лайк не менялся/)
 await ctx.activate(act('like'))
 api.liked=true;await ctx.poll();await ctx.activate(act('like'))
 for(const id of ['previous','toggle','next','mute'])await ctx.activate(act(id))
 const input=active().querySelector('input')
 swipe(input,-290)
 assert.equal(ids.caption.textContent,'Обзор')
 input.type='range';input.valueAsNumber=41
 ids.rail.oninput({target:input});ids.rail.onchange({target:input});await wait()
 const commands=requests.filter(r=>r.url.startsWith('/cmd/'))
 assert.deepEqual(commands.map(r=>r.url.slice(5)),['reconnect-like','like','unlike','previous','toggle','next','level/0','level/41'])
 for(const r of requests)assert.equal(r.options.headers['X-Dock-Key'],key)
 for(const r of commands){assert.equal(r.options.method,'POST');assert.equal(r.options.headers['X-Dock-Track'],'9')}
 store.offline=true;await ctx.poll()
 assert(!ids.hint.hidden&&act('like').disabled&&input.disabled&&!urls.size)
 store.offline=false;await ctx.poll()
 console.log('OK reconnect without toggling, explicit like and unlike, playback, volume, track binding, offline recovery')
 swipe(active(),-12,80);assert.equal(ids.caption.textContent,'Обзор')
 swipe(active(),-230);assert.equal(ids.caption.textContent,'Музыка')
 assert.equal(active().querySelectorAll('.tile').length,1)
 ids.nextPage.onclick();assert.equal(ids.caption.textContent,'Нагрузка')
 ids.nextPage.onclick();assert.equal(ids.caption.textContent,'Часы')
 ids.nextPage.onclick();assert.equal(ids.caption.textContent,'Обзор')
 swipe(active(),230);assert.equal(ids.caption.textContent,'Часы')
 assert.equal(JSON.parse(store.prefs).active,3)
 console.log('OK horizontal swipes, ignored vertical and slider gestures, circular navigation and saved active page')
 ids.edit.onclick();ids.addPage.onclick()
 assert(!ids.catalog.hidden)
 ids.save.onclick();assert(!ids.editor.hidden)
 ids.addBlock.onclick();ids.choices.children[1].onclick()
 ids.addBlock.onclick();ids.choices.children[0].onclick()
 ids.name.oninput({target:{value:'My page'}})
 ids.blockList.children[1].children[1].onclick()
 ids.pageList.children[4].children[1].onclick()
 store.ok=false;ids.save.onclick()
 assert(!ids.editor.hidden)
 store.ok=true;ids.save.onclick()
 assert(ids.editor.hidden)
 const saved=JSON.parse(store.prefs)
 assert.deepEqual(saved.pages[3],{name:'My page',widgets:['player','cpu']})
 assert(!store.prefs.includes(key))
 const reopened=start('',store.prefs)
 assert.equal(reopened.ids.caption.textContent,'My page')
 assert.equal(reopened.active().querySelectorAll('.tile').length,2)
 ids.edit.onclick();ids.blockList.children[0].lastElementChild.onclick()
 assert.equal(ids.blockList.children.length,1)
 ids.deletePage.onclick();assert.equal(ids.pageList.children.length,4)
 ids.cancel.onclick();assert.equal(JSON.parse(store.prefs).pages.length,5)
 ids.edit.onclick();ids.addBlock.onclick();assert(ctx.window.dismissEditor());assert(!ids.editor.hidden)
 assert(ctx.window.dismissEditor());assert(ids.editor.hidden);assert(!ctx.window.dismissEditor())
 ids.edit.onclick();ids.defaults.onclick();ids.save.onclick()
 assert.equal(JSON.parse(store.prefs).pages.length,4)
 assert.equal(evaluate("restore('{\"version\":1,\"pages\":[{\"widgets\":[\"bad\",\"constructor\",\"clock\",\"clock\"]}]}').pages[0].widgets.join()"),'clock')
 evaluate("makePage({widgets:Object.keys(widgets)},true)")
 console.log('OK editor, invalid page, add and reorder pages and widgets, deletion, cancel, back, reset and restart')
 await checkSync()
}
main().catch(e=>{console.error(e);process.exitCode=1})
