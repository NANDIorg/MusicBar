// Galaxy A55 landscape cradle, dimensioned in millimetres. X goes from
// the viewer to the back, Y is up, Z lies along the long phone edge.
const fs=require('fs'), path=require('node:path');
const out=path.join(__dirname,'generated');
fs.mkdirSync(out,{recursive:true});
const assert=require('node:assert/strict');
const add=(a,b)=>a.map((v,i)=>v+b[i]);
const sub=(a,b)=>a.map((v,i)=>v-b[i]);
const mul=(a,k)=>a.map(v=>v*k);
const dot=(a,b)=>a.reduce((r,v,i)=>r+v*b[i],0);
const cross=(a,b)=>a[0]*b[1]-a[1]*b[0];
const orient=(a,b,c)=>cross(sub(b,a),sub(c,a));
const unit=(a)=>mul(a,1/Math.hypot(...a));
const left=([x,y])=>[-y,x];
const round=(x)=>Math.round(x*1000)/1000;
const wrap=(i,n)=>(i%n+n)%n;
const angle=65*Math.PI/180, c=Math.cos(angle), s=Math.sin(angle);
const up=[c,s], outward=[-s,c];
const width=82, mouth=14, lip=4.4, cheek=4.6;
const origin=[20.4,8.0];
const seat=(height,depth)=>add(origin,add(mul(up,height),mul(outward,depth)));
const top=seat(62,0);
const rear=[84,5.2];
const yFront=origin[1]+(mouth+cheek-c*origin[0])/s; // x=0 intersection solved below
const front=[0,origin[1]+((mouth+cheek)-s*origin[0])/c];
assert(front[1]>6);
const outer=[
 [0,0,2.4],[84,0,2.4],[...rear,2.8],[...top,8.2],
 [...origin,0.8],[...seat(0,mouth),0.9],[...seat(lip,mouth),1.85],
 [...seat(lip,mouth+cheek),2.1],[...front,3.8]];
const beam=5.4,floor=5.0;
const mLeft=c/s;
const xLeft=y=>origin[0]+(y-origin[1])*mLeft+beam/s;
const mRight=(top[0]-rear[0])/(top[1]-rear[1]);
const xRight=y=>rear[0]+mRight*(y-rear[1])-beam*Math.hypot(1,mRight);
const apexY=(xRight(0)-xLeft(0))/(mLeft-mRight);
const inner=[[xLeft(floor),floor,4.8],[xLeft(apexY),apexY,2.8],[xRight(floor),floor,4.8]];
function fillet(raw) {
 const n=raw.length, points=[], curves=[];
 for(let i=0;i<n;i++) {
  const b=raw[i].slice(0,2), r=raw[i][2];
  const a=raw[wrap(i-1,n)].slice(0,2),z=raw[(i+1)%n].slice(0,2);
  const u=unit(sub(b,a)),v=unit(sub(z,b));
  const turn=Math.atan2(cross(u,v),dot(u,v)), sign=Math.sign(turn);
  const len=r*Math.tan(Math.abs(turn)/2);
  const start=sub(b,mul(u,len)),end=add(b,mul(v,len));
  const centre=add(start,mul(left(u),sign*r));
  const first=Math.atan2(start[1]-centre[1],start[0]-centre[0]);
  const steps=Math.max(3,Math.ceil(Math.abs(turn)/0.12));
  for(let j=0;j<=steps;j++){
    const theta=first+turn*j/steps;
    points.push(add(centre,mul([Math.cos(theta),Math.sin(theta)],r)));
  }
  curves.push({start,end,v,len});
 }
 for(let i=0;i<n;i++){
   const run=sub(curves[(i+1)%n].start,curves[i].end);
   assert(dot(run,curves[i].v)>0.05,'overlapping radii at '+i+' '+dot(run,curves[i].v));
 }
 return points;
}
const o=fillet(outer), h=fillet(inner);
function offset(points,dist) {
 const n=points.length;
 return points.map((b,i)=>{
  const a=points[wrap(i-1,n)],c=points[(i+1)%n];
  const U=unit(sub(b,a)), V=unit(sub(c,b));
  return add(b,mul(left(add(U,V)),dist/(1+dot(U,V))));
 });
}
function inTriangle(a,b,c,p) {
 return orient(a,b,p)>=-1e-8 && orient(b,c,p)>=-1e-8 && orient(c,a,p)>=-1e-8;
}
function triangulate(pts,ids) {
 const out=[], ix=ids.slice();
 while(ix.length>3){
  let winner=-1,score=-Infinity;
  for(let j=0;j<ix.length;j++){
    const v=[ix[wrap(j-1,ix.length)],ix[j],ix[(j+1)%ix.length]];
    const [a,b,c]=v.map(i=>pts[i]);
    const area=orient(a,b,c);
    if(area<=1e-9) continue;
    if(ix.some(i=>!v.includes(i)&&inTriangle(a,b,c,pts[i])))continue;
    const quality=area/(Math.hypot(...sub(c,a))**2+Math.hypot(...sub(b,a))**2+Math.hypot(...sub(c,b))**2);
    if(quality>score){winner=j;score=quality}
  }
  assert(winner>=0,'ear clipping failed');
  out.push([ix[wrap(winner-1,ix.length)],ix[winner],ix[(winner+1)%ix.length]]);
  ix.splice(winner,1);
 }
 assert(orient(...ix.map(i=>pts[i]))>1e-8);
 out.push(ix);
 return out;
}
const layers=[[0,.60],[.8,0],[width-.8,0],[width,.60]];
const vertices=[], triangles=[];
const N=o.length+h.length;
for(const [z,d] of layers){
 const pts=[...offset(o,d),...offset(h,d)];
 vertices.push(...pts.map(p=>[...p,z].map(Math.fround)));
}
for(let k=0;k<layers.length-1;k++){
 for(const [offset,n] of [[0,o.length],[o.length,h.length]]){
  for(let i=0;i<n;i++){
    const a=k*N+offset+i,b=k*N+offset+(i+1)%n;
    triangles.push([a,b,b+N],[a,b+N,a+N]);
  }
 }
}
const cap=vertices.slice(0,N).map(v=>v.slice(0,2));
const floorEnds=(start,n)=>{
 let k=start;
 for(let j=start;j<start+n;j++)if(cap[j][1]<cap[k][1])k=j;
 const ids=[];
 for(let j=start;j<start+n;j++)if(Math.abs(cap[j][1]-cap[k][1])<1e-5)ids.push(j);
 assert(ids.length===2, 'base endpoints '+ids);
 return ids.sort((a,b)=>cap[a][0]-cap[b][0]);
};
const [ol,or]=floorEnds(0,o.length), [il,ir]=floorEnds(o.length,h.length);
function arc(i,j,start,n){
 const ids=[i];
 while(i!==j){i=(i-start+1)%n+start;ids.push(i);}
 return ids;
}
const capFaces=[...triangulate(cap,[ol,or,ir,il]),
 ...triangulate(cap,[...arc(or,ol,0,o.length),...arc(il,ir,o.length,h.length)])];
assert(capFaces.length===N);
for(let [a,b,c] of capFaces)triangles.push([c,b,a],[a+3*N,b+3*N,c+3*N]);
const file=Buffer.alloc(84+50*triangles.length);
file.write('Galaxy A55 Landscape Stand | Slot 14 mm | 65 deg | Side down | Units: mm',0);
file.writeUInt32LE(triangles.length,80);
const normal=([x,y,z],[u,v,w])=>[y*w-z*v,z*u-x*w,x*v-y*u];
let volume=0,centroid=[0,0,0],area=0;
const edges=new Map();
for(let idx=0;idx<triangles.length;idx++){
 const ids=triangles[idx], [a,b,c]=ids.map(i=>vertices[i]);
 const n=normal(sub(b,a),sub(c,a));
 const size=Math.hypot(...n);
 assert(size>1e-6);
 area+=size/2;
 const vol=dot(a,normal(b,c))/6;
 volume+=vol;centroid=add(centroid,mul(add(add(a,b),c),vol/4));
 for(let j=0;j<3;j++){
  const u=ids[j],v=ids[(j+1)%3];
  const id=[Math.min(u,v),Math.max(u,v)].join(',');
  if(!edges.has(id))edges.set(id,[]);
  edges.get(id).push(u<v ? 1 : -1);
 }
 [...unit(n),...a,...b,...c].forEach((v,j)=>file.writeFloatLE(v,84+idx*50+j*4));
}
for(const pair of edges.values())assert(pair.length===2 && pair[0]+pair[1]===0);
assert(vertices.length-edges.size+triangles.length===0);
assert(volume>0);
centroid=mul(centroid,1/volume);
const size=[0,1,2].map(j=>Math.max(...vertices.map(v=>v[j]))-Math.min(...vertices.map(v=>v[j])));
console.log({volume,centroid,area,size,edges:edges.size,nVertices:vertices.length,nFaces:triangles.length});
for(const thickness of [8.2,11,13]){
 const centre=seat(77.4/2,thickness/2);
 const minX=seat(0,thickness)[0], maxX=seat(77.4,0)[0];
 console.log({thickness,centre,minX,maxX,frontMargin:centre[0]-2.4,rearMargin:81.6-centre[0]});
}
const svgPath=(pts)=>'M'+pts.map(([x,y])=>[x,y].map(round).join(',')).join('L')+'Z';
const svg='<svg xmlns="http://www.w3.org/2000/svg" width="900" height="800" viewBox="-4 -80 92 84"><rect x="-4" y="-80" width="92" height="84" fill="#ffffff"/><g transform="scale(1 -1)"><path d="'+svgPath(o)+svgPath(h)+'" fill="#355269"/><path d="'+svgPath(cap.slice(0,o.length))+svgPath(cap.slice(o.length))+'" fill="#5f7893"/><g transform="translate('+origin.join(' ')+') rotate(65)"><rect x="0" y="0" width="77.4" height="13" rx="1.7" fill="#ccb380"/><rect x="0" y="0" width="77.4" height="8.2" rx="1.5" fill="#66b8af"/></g></g></svg>';
fs.writeFileSync(path.join(out,'profile.svg'),svg);
fs.writeFileSync(path.join(out,'Galaxy-A55-Stand.stl'),file);
