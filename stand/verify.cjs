const fs=require('fs'), assert=require('node:assert/strict');
const stl=fs.readFileSync(process.argv[2] || require('node:path').join(__dirname,'Galaxy-A55-Stand.stl'));
const n=stl.readUInt32LE(80), tol=1e-8;
assert.equal(stl.length,84+50*n);
const pts=[], tris=[], dic=new Map(),edges=new Map();
const add=(a,b)=>a.map((v,i)=>v+b[i]),sub=(a,b)=>a.map((v,i)=>v-b[i]),mul=(a,k)=>a.map(v=>v*k);
const dot=(a,b)=>a.reduce((r,v,i)=>r+v*b[i],0), len=a=>Math.hypot(...a);
const normal=([x,y,z],[u,v,w])=>[y*w-z*v,z*u-x*w,x*v-y*u];
const unit=a=>mul(a,1/len(a));
const readVec=i=>[0,4,8].map(j=>stl.readFloatLE(i+j));
const axes=[0,1,2];
for(let i=0;i<n;i++){
 const offset=84+50*i;
 const p=axes.map(k=>readVec(offset+12*(k+1)));
 const ids=p.map(point=>{
   const k=point.join(',');
   if(!dic.has(k)){dic.set(k,pts.length);pts.push(point);}
   return dic.get(k);
 });
 const dir=unit(normal(sub(p[1],p[0]),sub(p[2],p[0])));
 assert(len(sub(dir,readVec(offset)))<1e-6);
 const min=axes.map(j=>Math.min(...p.map(v=>v[j]))),max=axes.map(j=>Math.max(...p.map(v=>v[j])));
 tris.push({p,ids,dir,min,max});
 for(let k=0;k<3;k++){
   const u=ids[k],v=ids[(k+1)%3],tag=[Math.min(u,v),Math.max(u,v)].join(',');
   if(!edges.has(tag))edges.set(tag,[]);
   edges.get(tag).push({i,u,v});
 }
}
const adjacency=tris.map(()=>[]);
for(const e of edges.values()){
 assert(e.length==2 && e[0].u==e[1].v && e[0].v==e[1].u);
 adjacency[e[0].i].push(e[1].i);adjacency[e[1].i].push(e[0].i);
}
const visited=new Set([0]);
for(const i of visited)for(const j of adjacency[i])visited.add(j);
assert(visited.size==tris.length);
for(let v=0;v<pts.length;v++){
  const touching=tris.map((t,i)=>t.ids.includes(v)?i:-1).filter(i=>i>=0);
  const link=new Set([touching[0]]);
  for(const i of link)for(const j of adjacency[i])if(touching.includes(j))link.add(j);
  assert(link.size===touching.length);
}
function same(p,q){return len(sub(p,q))<1e-6}
function inside(p,t){
 return axes.every(k=>dot(normal(sub(t.p[(k+1)%3],t.p[k]),sub(p,t.p[k])),t.dir)>=-tol);
}
function touches(start,end,t,shared) {
 const A=dot(t.dir,sub(start,t.p[0])), B=dot(t.dir,sub(end,t.p[0]));
 const invalid=p=>!shared.some(q=>same(q,p));
 if(Math.abs(A)<tol&&Math.abs(B)<tol){
   // Coplanar segment, clip to triangle halfspaces and look for non-shared contacts.
   let lo=0,hi=1;
   for(const k of axes){
     const base=t.p[k],edge=unit(sub(t.p[(k+1)%3],base));
     const m=normal(t.dir,edge);
     const a=dot(m,sub(start,base)),b=dot(m,sub(end,base));
     if(a<-tol && b<-tol)return false;
     if(a<-tol)lo=Math.max(lo,a/(a-b));if(b<-tol)hi=Math.min(hi,a/(a-b));
     if(lo>hi+tol)return false;
   }
   return [lo,hi].some(k=>invalid(add(start,mul(sub(end,start),k))));
 }
 if((A>tol&&B>tol)||(A< -tol&&B< -tol))return false;
 const hit=add(start,mul(sub(end,start),A/(A-B)));
 return inside(hit,t)&&invalid(hit);
}
let tested=0;
for(let i=0;i<n;i++)for(let j=i+1;j<n;j++){
 const t=tris[i],s=tris[j];
 if(axes.some(k=>t.max[k]<s.min[k] || s.max[k]<t.min[k]))continue;
 const common=t.ids.filter(v=>s.ids.includes(v)).map(v=>pts[v]);
 assert(common.length<3);
 tested++;
 if(common.length===2){
   if(len(normal(t.dir,s.dir))<tol)assert(dot(t.dir,s.dir)>0);
   continue;
 }
 for(const [a,b] of [[t,s],[s,t]])for(let k=0;k<3;k++) {
    if(touches(a.p[k],a.p[(k+1)%3],b,common))throw Error('intersecting faces '+i+' '+j);
 }
}
console.log('Verified connected closed oriented manifold; '+tested+' candidate pairs checked, no intersections; V='+pts.length+' E='+edges.size+' F='+n);
