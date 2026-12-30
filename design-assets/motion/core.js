'use strict';
const ink='#351E25',fur='#EDC1C4',shade='#D69EA6',berry='#A93659',shorts='#483038',metal='#564F5A',pad='#982F55',light='#FFF4F0';
const kcFar='#E7B7BC';
const moves=new Map(),rad=Math.PI/180;
function register(slug,seconds,cue,draw){
 if(moves.has(slug))throw Error('Duplicate '+slug);
 moves.set(slug,{slug,seconds,cue,draw});
}
function add(p,x,y){return [p[0]+x,p[1]+y]}
function mix(p,q,t){return [p[0]+(q[0]-p[0])*t,p[1]+(q[1]-p[1])*t]}
function polar(p,r,a){return add(p,r*Math.cos(a*rad),r*Math.sin(a*rad))}
function ease(t,a,b){const x=Math.max(0,Math.min(1,(t-a)/(b-a)));return x*x*(3-2*x)}
function wave(t){return (1-Math.cos(2*Math.PI*t))/2}
function ik(p,q,a,b,sign=1){
 let dx=q[0]-p[0],dy=q[1]-p[1],d=Math.max(.0001,Math.hypot(dx,dy));
 let f=d>=a+b?a/(a+b):(a*a-b*b+d*d)/(2*d*d);
 let h=sign*Math.sqrt(Math.max(0,a*a-f*f*d*d))/d;
 return add(mix(p,q,f),h*dy,-h*dx)
}
function group(svg,x=0,y=0,rotation=0,scale=1){return '<g transform="translate('+x+' '+y+') rotate('+rotation+') scale('+scale+')">'+svg+'</g>'}
function path(d,fill,stroke=ink,sw=3){return '<path d="'+d+'" fill="'+fill+'" stroke="'+stroke+'" stroke-width="'+sw+'" stroke-linejoin="round" stroke-linecap="round"/>'}
function line(p,q,color=metal,width=10){return path('M'+p+'L'+q,'none',color,width)}
function rect(x,y,w,h,r=5,color=metal,stroke=ink,sw=3){return '<rect x="'+x+'" y="'+y+'" rx="'+r+'" width="'+w+'" height="'+h+'" fill="'+color+'" stroke="'+stroke+'" stroke-width="'+sw+'"/>'}
function dot(p,r,color=metal,stroke=ink,sw=3){return '<circle cx="'+p[0]+'" cy="'+p[1]+'" r="'+r+'" fill="'+color+'" stroke="'+stroke+'" stroke-width="'+sw+'"/>'}
// From the side the near shoulder sits a little behind the middle of the chest, as in the paintings.
function shoulder(p,a=0){return kcFrontHip?polar(p,111,a-90):add(polar(p,107,a-90),-9*Math.cos(a*rad),-9*Math.sin(a*rad))}
function plate(p,r=36){return dot(p,r)+dot(p,.74*r,shorts)+dot(p,.25*r,'#9E7D8A')+dot(p,3,ink,ink,0)}
function db(p,a=0,held=true){return group(rect(-29,-5,58,10,3,'#9E7D8A')+[-31,16].map(x=>rect(x,-18,15,36,4)+rect(x+(x<0?-4:14),-12,6,24,2,shorts)).join('')+(held?pawGrip([0,0]):''),p[0],p[1],a)}
// Both faces are traced from the painted originals: front from the hip abduction machine, profile from the walking lunge.
function catHead(front){
 let s='';
 if(front){
  s+=path('M-9.6 -46.0C-17.5 -57.2 -34.3 -69.0 -45.2 -71.8C-50.0 -72.7 -54.4 -62.8 -57.2 -50.5C-60.0 -36.0 -59.1 -20.3 -53.0 -10.0C-54.4 -4.6 -57.8 1.0 -65.6 0.4C-64.3 5.5 -60.0 10.5 -57.2 12.5L-62.5 14.2C-57.8 24.5 -48.8 32.4 -38.8 38.0C-27.6 44.1 -15.2 48.0 0.0 48.0C15.2 48.0 27.6 44.1 38.8 38.0C48.8 32.4 57.8 24.5 62.5 14.2L57.2 12.5C60.0 10.5 64.3 5.5 65.6 0.4C57.8 1.0 54.4 -4.6 53.0 -10.0C59.1 -20.3 60.0 -36.0 57.2 -50.5C54.4 -62.8 50.0 -72.7 45.2 -71.8C34.3 -69.0 17.5 -57.2 9.6 -46.0Q0.0 -47.6 -9.6 -46.0Z',fur,ink,4.2)+
   path('M-43.5 -60.6C-36.5 -58.9 -27.0 -50.5 -22.0 -40.4C-29.8 -37.6 -38.8 -30.4 -46.4 -20.3C-51.6 -33.7 -50.5 -50.5 -46.0 -59.2Q-44.9 -61.0 -43.5 -60.6Z',berry,'none')+path('M-32.6 -17.5Q-23.1 -28.1 -13.9 -16.7Q-23.1 -23.6 -32.6 -17.5Z',shade,'none')+
   path('M-37.1 1.0C-35.4 -2.9 -24.2 -5.7 -18.6 -2.4C-11.9 4.4 -10.2 11.1 -10.8 14.4C-13.0 18.4 -24.2 18.4 -29.2 14.4C-34.3 11.1 -37.1 6.6 -37.1 1.0Z',light,'none')+
   '<ellipse cx="-18.6" cy="7.2" rx="7.1" ry="9.6" fill="'+ink+'"/>'+'<ellipse cx="-17.4" cy="3.8" rx="1.8" ry="2.2" fill="'+light+'"/>'+
   path('M-44.4 -7.7C-41.9 -5.2 -38.8 -4.8 -36.5 -5.7C-32.0 -8.8 -24.2 -9.3 -19.2 -5.5C-13.0 -0.1 -9.9 6.6 -10.1 14.0C-11.3 7.7 -15.2 0.4 -20.3 -2.1C-25.3 -4.6 -33.2 -3.5 -35.6 1.0C-36.7 5.5 -35.6 8.8 -32.0 13.3C-37.1 8.3 -38.5 4.4 -38.2 0.4C-41.6 -0.7 -44.4 -4.6 -44.4 -7.7Z',ink,'none')+
   path('M43.5 -60.6C36.5 -58.9 27.0 -50.5 22.0 -40.4C29.8 -37.6 38.8 -30.4 46.4 -20.3C51.6 -33.7 50.5 -50.5 46.0 -59.2Q44.9 -61.0 43.5 -60.6Z',berry,'none')+path('M32.6 -17.5Q23.1 -28.1 13.9 -16.7Q23.1 -23.6 32.6 -17.5Z',shade,'none')+
   path('M37.1 1.0C35.4 -2.9 24.2 -5.7 18.6 -2.4C11.9 4.4 10.2 11.1 10.8 14.4C13.0 18.4 24.2 18.4 29.2 14.4C34.3 11.1 37.1 6.6 37.1 1.0Z',light,'none')+
   '<ellipse cx="18.6" cy="7.2" rx="7.1" ry="9.6" fill="'+ink+'"/>'+'<ellipse cx="17.4" cy="3.8" rx="1.8" ry="2.2" fill="'+light+'"/>'+
   path('M44.4 -7.7C41.9 -5.2 38.8 -4.8 36.5 -5.7C32.0 -8.8 24.2 -9.3 19.2 -5.5C13.0 -0.1 9.9 6.6 10.1 14.0C11.3 7.7 15.2 0.4 20.3 -2.1C25.3 -4.6 33.2 -3.5 35.6 1.0C36.7 5.5 35.6 8.8 32.0 13.3C37.1 8.3 38.5 4.4 38.2 0.4C41.6 -0.7 44.4 -4.6 44.4 -7.7Z',ink,'none')+
   path('M-6.8 19.5Q0.0 17.8 6.8 19.5Q6.6 22.8 0.0 26.2Q-6.3 22.8 -6.8 19.5Z',berry,ink,2.2)+path('M-15.2 27.7C-13.0 34.0 -2.9 35.7 0.0 27.3C2.9 35.7 12.8 34.0 15.2 27.7','none',ink,2.3)
 }else{
  s+=path('M-21.5 -61.9C-20.4 -76.5 -15.3 -84.9 -10.9 -84.1C-0.8 -81.5 13.8 -66.4 18.8 -51.9L-3.0 -44.0Z',fur,ink,4.2)+
   path('M-5.0 -48.5C-14.2 -60.8 -31.0 -70.9 -42.8 -72.0C-50.1 -72.6 -54.5 -59.7 -56.8 -49.6C-59.0 -36.2 -56.8 -23.9 -52.9 -17.7C-53.4 -10.4 -57.9 -1.5 -65.7 0.2C-64.6 4.1 -60.1 8.6 -54.5 9.7L-59.6 13.1C-53.4 24.3 -38.9 35.5 -19.8 40.5C-6.4 43.9 3.7 45.0 14.9 45.2C30.6 45.0 49.6 41.1 55.8 25.6C61.9 22.1 64.4 16.5 64.2 10.9C67.5 6.4 65.3 4.4 61.9 3.9C55.2 2.5 51.9 0.8 51.9 -3.7C51.3 -28.3 42.9 -41.8 28.3 -48.5C19.4 -53.5 7.1 -54.7 -5.0 -51.9Z',fur,ink,4.2)+
   path('M-56.2 15.3C-47.8 26.5 -31.0 35.5 -17.6 39.4L-3.0 42.4C-19.8 36.6 -41.1 26.5 -56.2 15.3Z',shade,'none')+
   path('M-41.1 -61.4C-32.1 -59.1 -20.9 -50.7 -15.6 -42.9C-24.3 -38.4 -33.3 -29.5 -38.6 -18.8C-45.6 -30.6 -48.4 -46.3 -43.9 -59.1Q-42.8 -61.7 -41.1 -61.4Z',berry,'none')+path('M-52.9 -17.7L-46.1 -9.5','none',ink,3)+
   path('M13.2 -27.4C19.4 -36.4 30.6 -36.4 37.0 -28.1C30.6 -32.6 19.4 -32.6 13.2 -27.4Z',shade,'none')+path('M13.2 -4.8C14.9 -12.7 21.6 -16.6 29.5 -16.6L37.3 -12.7L35.1 6.6C25.0 6.4 16.0 0.8 13.2 -4.8Z',light,'none')+
   '<ellipse cx="36.2" cy="-5.5" rx="6.9" ry="11.2" transform="rotate(-7 36.2 -5.5)" fill="'+ink+'"/>'+'<ellipse cx="34.2" cy="-10.9" rx="1.9" ry="2.5" transform="rotate(0 34.2 -10.9)" fill="'+light+'"/>'+
   path('M1.7 -10.8C4.8 -8.7 8.2 -9.5 10.4 -11.5C14.9 -17.1 21.6 -21.1 28.3 -20.7C36.2 -20.3 41.8 -12.7 43.3 -3.1C40.7 -8.7 36.2 -13.8 31.1 -15.5C23.9 -16.6 17.1 -12.7 12.7 -6.5C10.4 -4.8 3.7 -5.4 1.7 -10.8Z',ink,'none')+
   path('M57.5 5.5Q63.1 3.6 66.4 6.2Q65.9 10.9 63.1 12.2Q58.0 10.3 57.5 5.5Z',berry,ink,2.2)+path('M40.1 17.4C44.0 24.3 50.7 26.5 56.3 24.5','none',ink,2.4)
 }
 return s
}
let kcFrontHip=null; // hip of a figure drawn from the front, read by leg()
// Torso pieces traced from the painted walking lunge, in the frame of the hip.
const KC={SKIN:path('M-14.0 -145.5C-10.2 -137.9 -12.9 -132.7 -21.1 -129.6C-27.4 -125.7 -27.7 -109.6 -21.9 -89.1C-16.2 -79.5 -8.4 -73.7 -6.3 -64.1C-4.1 -54.1 -7.3 -48.7 -13.3 -40.7L-12.3 -12.4L39.0 -23.9L37.1 -45.3C39.5 -53.4 42.2 -60.3 47.1 -72.7C59.3 -85.1 61.0 -96.0 55.8 -105.3C50.2 -116.6 35.6 -127.2 26.1 -128.9C19.9 -132.1 17.6 -140.8 18.9 -144.4L16.4 -152.3Z',fur,ink,4.4),NECK:path('M-13.1 -142.3L19.5 -145.4L19.7 -136.2C9.2 -134.7 -1.4 -135.7 -12.6 -136.9Z',shade,'none'),COLLAR:path('M6.1 -120.6C8.8 -122.4 12.0 -122.3 14.1 -121.1','none',shade,2.2),TOP:path('M-8.3 -129.1C5.5 -126.3 18.3 -103.2 38.9 -107.8C44.9 -109.1 44.9 -112.5 42.0 -116.5C48.4 -112.9 55.5 -106.5 57.8 -99.4C60.7 -90.0 56.6 -81.5 48.8 -76.8C28.7 -72.3 10.7 -71.7 -7.3 -73.1C-9.6 -76.8 -12.2 -79.5 -12.4 -80.3C-3.2 -81.6 9.1 -90.2 7.7 -105.8C6.3 -118.1 -0.2 -125.9 -8.3 -129.1Z',berry,ink,3.4),BAND:path('M-7.6 -72.6C10.8 -71.3 28.8 -71.9 48.3 -76.7L45.1 -66.8C28.8 -63.1 10.9 -62.5 -4.8 -63.6Z',shorts,ink,3),BELLY:path('M30.5 -53.0C31.9 -51.2 32.3 -49.6 32.0 -47.5','none',shade,2.4),SEAT:path('M-17.9 -33.8C-32.9 -22.0 -41.4 -5.8 -39.2 11.3C-35.9 27.4 -20.3 34.8 -0.7 32.1C16.6 29.0 32.5 20.4 38.4 8.2C44.2 -4.0 41.8 -20.3 37.2 -31.0C20.1 -27.2 -3.0 -28.7 -17.9 -33.8Z',shorts,ink,4.4),WAIST:path('M-13.5 -41.5C-0.6 -36.8 15.9 -34.6 38.1 -37.9L35.8 -29.4C20.1 -27.2 -3.0 -28.7 -17.7 -33.0Z',berry,ink,3)};
let kcClip=0;const kcHips=[]; // hips drawn in the first pass, so a leg knows how the pelvis leans
function kcTail(){
 const d='M-18 -4C-60 12 -106 2 -104 -46C-102 -78 -78 -88 -58 -76';
 return path(d,'none',ink,30)+path(d,'none',fur,21)
}
// Pelvis and chest apart, for a spine that rounds: the skin between them is drawn by the caller.
function kcPelvis(hip,angle,tail=true){kcHips.push([hip,angle,false]);return group((tail?kcTail():'')+KC.SEAT+KC.WAIST,hip[0],hip[1],angle)}
function kcChest(shoulderAt,angle){
 const id='kc'+(++kcClip);
 return group('<g transform="translate(9 107)"><clipPath id="'+id+'"><rect x="-80" y="-170" width="160" height="106"/></clipPath><g clip-path="url(#'+id+')">'+KC.SKIN+'</g>'+KC.NECK+KC.COLLAR+KC.TOP+KC.BAND+'</g>',shoulderAt[0],shoulderAt[1],angle)
}
function body(hip,angle=0,front=false,headAngle=0,tail=true,headPin=null){
 kcFrontHip=front?hip:null;kcHips.push([hip,angle,front]);
 let s=tail?kcTail():'';
 if(front){
  s+=path('M-13 -152C-14 -140 -20 -136 -38 -131C-46 -120 -41 -100 -37 -84C-33 -68 -27 -58 -29 -46C-31 -36 -38 -30 -42 -20L42 -20C38 -30 31 -36 29 -46C27 -58 33 -68 37 -84C41 -100 46 -120 38 -131C20 -136 14 -140 13 -152Z',fur,ink,4.4)+
  path('M-13 -149Q0 -138 13 -149L13 -142Q0 -132 -13 -142Z',shade,'none')+path('M-15 -128Q-11 -131 -6 -127M15 -128Q11 -131 6 -127','none',shade,2.2)+
  path('M-23 -134L-17 -134C-18 -108 -12 -100 0 -100C12 -100 18 -108 17 -134L23 -134C25 -116 35 -110 37 -96C38 -84 33 -74 27 -69Q0 -62 -27 -69C-33 -74 -38 -84 -37 -96C-35 -110 -25 -116 -23 -134Z',berry,ink,3.4)+
  path('M-28 -70Q0 -62 28 -70L27 -61Q0 -53 -27 -61Z',shorts,ink,2.8)+path('M0 -108V-102M0 -46V-41','none',shade,2.4)+
  path('M-33 -39Q0 -26 33 -39C43 -28 46 -8 42 10Q26 28 13 35Q0 39 -13 35Q-26 28 -42 10C-46 -8 -43 -28 -33 -39Z',shorts,ink,4)+path('M-33 -40Q0 -26 33 -40L38 -30Q0 -15 -38 -30Z',berry,ink,3)
 }else{
  s+=KC.SKIN+KC.NECK+KC.COLLAR+KC.TOP+KC.BAND+KC.BELLY+KC.SEAT+KC.WAIST
 }
 s+=headPin?group(catHead(headPin[3]||front),headPin[0],headPin[1],headPin[2]):group(catHead(front),front?0:6,-186,headAngle);
 return group(s,hip[0],hip[1],angle)
}
function axis(p,q,svg){return group(svg,p[0],p[1],Math.atan2(q[1]-p[1],q[0]-p[0])/rad)}
function segment(p,q,r1,r2,bulge,c,outline){
 const d=Math.hypot(p[0]-q[0],p[1]-q[1]);
 let s='M0 '+(-r1)+'C'+d*.28+' '+(-r1-bulge)+' '+d*.72+' '+(-r2-bulge)+' '+d+' '+(-r2)+'A'+r2+' '+r2+' 0 0 1 '+d+' '+r2+'C'+d*.68+' '+(r2+bulge)+' '+d*.4+' '+(r1+bulge/2)+' 0 '+r1+'A'+r1+' '+r1+' 0 0 1 0 '+(-r1)+'Z';
 return axis(p,q,path(s,c,outline?ink:'none',3.3))
}
// limb section in its own frame: p to q, radius r1 at p, r2 at q,
// bt bulges the top side (local -y), bb the bottom side (local +y)
function kcSeg(p,q,r1,r2,bt,bb){
 const d=Math.hypot(p[0]-q[0],p[1]-q[1]);
 return {p,q,d:'M0 '+(-r1)+'C'+d*.3+' '+(-r1-bt)+' '+d*.7+' '+(-r2-bt*.6)+' '+d+' '+(-r2)+'A'+r2+' '+r2+' 0 0 1 '+d+' '+r2+'C'+d*.7+' '+(r2+bb*.6)+' '+d*.35+' '+(r1+bb)+' 0 '+r1+'A'+r1+' '+r1+' 0 0 1 0 '+(-r1)+'Z'}
}
// outline pass first (thick ink under each shape), then fills: one clean silhouette
function kcBuild(parts,c,ow){
 const outline=parts.map(s=>axis(s.p,s.q,path(s.d,'none',ink,ow))).join('');
 const fill=parts.map(s=>axis(s.p,s.q,path(s.d,c,'none',0))).join('');
 return outline+fill
}
function leg(h,k,a,angle=0,far=false){
 // One silhouette: full thigh, rounded knee, calf muscle, slim ankle. Local +y is the back of a leg facing right.
 const c=far?kcFar:fur,len=Math.max(1,Math.hypot(k[0]-h[0],k[1]-h[1])),low=Math.max(1,Math.hypot(a[0]-k[0],a[1]-k[1]));
 const bend=Math.atan2((k[0]-h[0])*(a[1]-k[1])-(k[1]-h[1])*(a[0]-k[0]),(k[0]-h[0])*(a[0]-k[0])+(k[1]-h[1])*(a[1]-k[1]));
 const front=kcFrontHip,near=front&&Math.hypot(h[0]-front[0],h[1]-front[1])<=70,mirror=near&&h[0]<=front[0];
 const shape=(p,q,svg)=>axis(p,q,mirror?'<g transform="scale(1 -1)">'+svg+'</g>':svg);
 const thigh=front?'M0 -33C'+len*.3+' -40 '+len*.7+' -31 '+len+' -20.5A20.5 20.5 0 0 1 '+len+' 20.5C'+len*.75+' 25 '+len*.42+' 36 16 34':
  'M-8 -32C'+len*.28+' -40 '+len*.7+' -33 '+len+' -21.5A21.5 21.5 0 0 1 '+len+' 21.5C'+len*.75+' 27 '+len*.42+' 38 -6 36A34 34 0 0 1 -8 -32Z';
 const calf=front?'M0 -20C'+low*.22+' -25 '+low*.42+' -24 '+low*.62+' -17Q'+low*.85+' -11 '+low+' -11.5L'+low+' 11.5C'+low*.8+' 12 '+low*.6+' 25 '+low*.34+' 24Q'+low*.14+' 22 0 20.5A20 20 0 0 1 0 -20Z':
  'M0 -21C'+low*.3+' -22 '+low*.66+' -16 '+low+' -13L'+low+' 12C'+low*.82+' 13 '+low*.66+' 25 '+low*.36+' 28.5Q'+low*.14+' 28 0 21A21 21 0 0 1 0 -21Z';
 const both=[[h,k,thigh],[k,a,calf]];
 let s=both.map(o=>shape(o[0],o[1],path(o[2],'none',ink,8.8))).join('')+both.map(o=>shape(o[0],o[1],path(front&&o[2]===thigh?thigh+'L16 -36Z':o[2],c,'none',0))).join('');
 if(front)s+=shape(h,k,path('M'+(len-3)+' -7L'+(len+7)+' -5M'+(len-3)+' 7L'+(len+7)+' 5','none',shade,2.4));
 // Shorts: curved hem, with the berry side stripe running from the waistband to the hem.
 const e=Math.min(27,len*.32);
 if(front){
  s+=shape(h,k,path('M-12 -28Q2 -36 '+(e+5)+' -36Q'+(e+3)+' 0 '+(e-7)+' 34L-14 24Z',shorts,'none',0)+path('M-10 -31Q2 -37 '+(e+5)+' -36Q'+(e+4)+' -28 '+(e+3)+' -21Q8 -22 -16 -16Z',berry,ink,2.6)+path('M-2 -33.5Q'+e*.5+' -38 '+(e+5)+' -36Q'+(e+4)+' 0 '+(e-7)+' 34','none',ink,4.2));
 }else{
  const hem='Q'+(e-9)+' 2 '+(e-3)+' 34.5',found=kcHips.find(o=>Math.hypot(o[0][0]-h[0],o[0][1]-h[1])<34),ta=Math.atan2(k[1]-h[1],k[0]-h[0])/rad;
  s+=axis(h,k,path('M-10 -33Q'+e*.5+' -39 '+(e+5)+' -36.5'+hem+'Q'+e*.4+' 38 -6 36.5A35 35 0 0 1 -10 -33Z',shorts,ink,4.4));
  if(found){
   // The stripe leaves the waistband and curves round the seat, parallel to the hem: dark, berry, dark.
   const hipAt=found[0],lean=found[1],to=(x,y)=>{const u=x*Math.cos(lean*rad)-y*Math.sin(lean*rad)+hipAt[0]-h[0],v=x*Math.sin(lean*rad)+y*Math.cos(lean*rad)+hipAt[1]-h[1];return [u*Math.cos(ta*rad)+v*Math.sin(ta*rad),-u*Math.sin(ta*rad)+v*Math.cos(ta*rad)]};
   const flex=((90-(ta-lean))%360+540)%360-180,f=Math.max(0,Math.min(1,flex/75));
   const w1=to(-23,-31),w2=to(-5,-27),b1=mix([e-4,20],[-11,35.5],f),b2=mix([e-6,2],[e-13,36.5],f),m1=mix(mix(w1,b1,.5),[-22,4],.7*f+.15),m2=mix(mix(w2,b2,.5),[e-22,4],.7*f+.15);
   s+=axis(h,k,path('M'+w1+'Q'+m1+' '+b1+'L'+b2+'Q'+m2+' '+w2+'Z',berry,ink,2.6));
   s+=group(KC.WAIST,hipAt[0],hipAt[1],lean);
   // A lifted thigh passes in front of the waistband.
   const id='kc'+(++kcClip),limb=both.map(o=>axis(o[0],o[1],path(o[2],'none',ink,8.8))).join('')+both.map(o=>axis(o[0],o[1],path(o[2],c,'none',0))).join('');
   s+='<clipPath id="'+id+'"><path transform="translate('+h[0]+' '+h[1]+') rotate('+ta+')" d="M'+(e+5)+' -60L'+(e+5)+' -36.5'+hem+'L'+(e-3)+' 60H400V-60Z"/></clipPath><g clip-path="url(#'+id+')">'+limb+'</g>'+axis(h,k,path('M'+(e+5)+' -36.5'+hem,'none',ink,4.4));
  }
 }
 // The crease where the calf meets a bent thigh, a small knee mark when the leg faces us.
 if(!front&&bend>.35&&bend<2.6){
  const x=Math.max(len*.3,len-22*Math.tan(bend/2)-4),edge=v=>21.5+Math.min(14,(1-v/len)*24),end=Math.min(len-2,x+30);
  s+=axis(h,k,path('M'+x+' '+edge(x)+'Q'+(x+end)/2+' '+(edge(x)-2)+' '+end+' '+(edge(end)-9),'none',ink,3.2*Math.min(1,(bend-.35)/.4)));
 }
 // Seen from the front, the feet point apart.
 return s+(mirror&&Math.abs(angle)<45&&a[1]-h[1]>60?group('<g transform="scale(-1 1)">'+shoe([0,0])+'</g>',a[0],a[1],angle):shoe(a,angle))
}
// Trainer traced from the painted walking lunge: tongue, three laces, light flash and a chunky sole.
function shoe(a,angle=0){
 return group(path('M-13 -9C-20 -4 -22 8 -23 14C-28 20 -26 28 -17 29C-8 30 -2 27 6 27.5C16 29 26 31.5 38 30.5C52 29 55 22 52 15C49 7 40 4 33 2C27 -1 23 -4 18 -8C16 -17 3 -17 1 -8L0 -4C-4 0 -10 -1 -13 -9Z',berry,ink,4.4)+
 path('M-22 15.5C-14 19 0 16.5 12 18.5C28 22 44 21 51.5 15.5C53 22 50 27.5 38 28.5C26 29.5 16 27 6 25.5C-2 25 -8 28 -17 27C-23.5 26 -24 21 -22 15.5Z',light,ink,2.4)+
 path('M-8 3.5C-3 3 2 6 9 12C3 12.5 0 11 -2 9Z',light,'none')+path('M8 -1L15 -5M13 3.5L20.5 -1M18.5 8L26 3.5','none',ink,7.4)+path('M8 -1L15 -5M13 3.5L20.5 -1M18.5 8L26 3.5','none',light,3.8),a[0],a[1],angle)
}
function arm(s,e,w,far=false){
 // Deltoid, elbow, full forearm and a paw with three fingers.
 const c=far?kcFar:fur,u=Math.max(1,Math.hypot(e[0]-s[0],e[1]-s[1])),d=Math.max(1,Math.hypot(w[0]-e[0],w[1]-e[1]));
 const tip=[w[0]+(w[0]-e[0])/d,w[1]+(w[1]-e[1])/d];
 const parts=[{p:s,q:e,d:'M-3 -19.5C'+u*.2+' -22 '+u*.38+' -18 '+u*.5+' -15.5Q'+u*.8+' -16.5 '+u+' -13A13 13 0 0 1 '+u+' 13C'+u*.75+' 17 '+u*.45+' 18.5 '+u*.25+' 18.5Q4 20 -3 19.5A19.5 19.5 0 0 1 -3 -19.5Z'},
 {p:e,q:w,d:'M0 -13C'+d*.2+' -17 '+d*.45+' -17 '+d*.7+' -11.5Q'+d*.9+' -9 '+d+' -9L'+d+' 9Q'+d*.85+' 9 '+d*.65+' 13C'+d*.4+' 17 '+d*.18+' 16 0 13A13 13 0 0 1 0 -13Z'},
 {p:w,q:tip,d:'M-6 -9Q2 -13.5 10 -12.5Q18 -11 17.5 -4.5Q19.5 0 17 4.5Q16.5 11 9 12Q0 13 -6 9Z'}];
 return kcBuild(parts,c,8.8)+axis(w,tip,path('M17 -4.5Q12 -4.5 9 -5.5M17 4Q12 4 9 3','none',ink,2.4))
}
// paw closed around a handle, seen from outside: covers the grip point
function pawGrip(p,c=fur){
 return group(path('M-13 -8Q-12 -13 -6 -12Q0 -15 6 -12Q13 -13 13.5 -6Q16 0 13 7Q12 13 5 11.5Q0 14 -6 11.5Q-13 12 -13.5 6Q-16 0 -13 -8Z',c,ink,4.2)+path('M-5 -5V7M1 -5V7.5M7 -5V6.5','none',ink,2.2),p[0],p[1])
}
function markup(m,t){
 kcFrontHip=null;kcHips.length=0;kcClip=0;m.draw((t%1+1)%1,wave((t%1+1)%1)); // first pass only finds out whether the figure faces us
 const phase=(t%1+1)%1;
 return '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 560 560" width="560" height="560">'+m.draw(phase,wave(phase))+'</svg>'
}
