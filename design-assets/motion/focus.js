{
const post=(p,q,w=14)=>line(p,q,ink,w+5)+line(p,q,metal,w);
const pin=p=>dot(p,11)+dot(p,4,light);
const feet=(h,k,a,side,angle=0)=>side===1?leg(h,k,a,angle):'<g transform="translate(560 0) scale(-1 1)">'+leg([560-h[0],h[1]],[560-k[0],k[1]],[560-a[0],a[1]],angle)+'</g>';
function seated(open,lean,inner){
 const h=[280,323],q=48+open*77;
 let back=rect(206,135,148,213,25,pad)+rect(255,350,50,151)+rect(73,500,414,19)+rect(172,339,216,30,11,pad);
 let legs='',stations='',arms='';
 for(const f of [-1,1]){
  const pivot=[280+f*38,475],k=[280+q*f,345-17*open],a=add(k,8*f,102);
  const cushion=add(k,31*f*(inner?-1:1),6);
  back+=post(pivot,[a[0],a[1]+24])+post(pivot,cushion)+pin(pivot)+rect(a[0]-47,a[1]+22,94,14);
  legs+=feet(add(h,25*f,0),k,a,f);
  stations+=rect(cushion[0]-14,cushion[1]-35,28,72,12,pad)+pin(add(cushion,0,23));
  if(lean){
   // Leaning towards the viewer: the trunk looks shorter and nearer, and the hands rest on the thighs.
   const s=[h[0]+46*f,h[1]-88],w=add(k,-20*f,-22);
   arms+=arm(s,ik(s,w,66,58,f),w);
   continue
  }
  const grip=[280+f*141,281],s=add(h,42*f,-102);
  back+=post(add(grip,0,32),[grip[0],367],10)+post([grip[0],367],[280+f*46,367],10);
  arms+=post(grip,add(grip,0,44),9)+arm(s,ik(s,grip,68,66,-f),grip)
 }
 const trunk=body(h,0,true,0,false);
 const torso=lean?'<g transform="translate(280 '+(h[1]+6)+') scale(1.09 .9) translate(-280 '+(-h[1])+')">'+trunk+'</g>':trunk;
 return back+torso+legs+stations+arms;
}
register('seated_hip_abduction_lean',5,'Hinge forward from the hips. Press both outer thigh pads apart and return under control.',(t,u)=>seated(u,true,false));
register('seated_hip_abduction_upright',5,'Keep your back on the pad. Open both knees together without rocking.',(t,u)=>seated(u,false,false));
register('seated_adduction_machine',5,'Start wide with the pads inside the thighs. Bring your knees together and reopen slowly.',(t,u)=>seated(1-u,false,true));
register('standing_cable_abduction',4.6,'Keep the supporting foot still. Lead with the heel and keep the pelvis level.',(t,u)=>{
 const h=[242,315],joint=add(h,24,0),k=polar(joint,94,81-39*u),a=polar(k,92,84-39*u);
 const ankle=add(a,0,-5);
 return rect(61,154,28,356)+rect(30,510,98,17)+dot([84,472],22)+pin([84,472])+line([103,472],ankle,ink,4)+body(h,0,true,0,false)+
 feet(add(h,-24,0),[210,408],[204,499],-1)+leg(joint,k,a,-24*u)+group(rect(-16,-8,32,16,5,pad),...ankle,-30*u)+
 arm([201,208],[143,237],[88,204],true)+arm([284,208],[322,259],[283,301])
});
register('banded_lateral_walk',5.5,'Keep light tension above the knees. Step out, follow with the trailing leg, then return.',(t,u)=>{
 const r=ease(t,0,.24)-ease(t,.75,1),l=ease(t,.25,.49)-ease(t,.51,.75);
 const h=[230+50*(l+r),348-4*wave(t*4)],a=[166+100*l,497-36*l*(1-l)],b=[294+100*r,497-36*r*(1-r)];
 const k1=add(a,-3,-81),k2=add(b,3,-81),p=add(k1,0,-20),q=add(k2,0,-20);
 return body(h,0,true)+feet(add(h,-26,0),k1,a,-1)+feet(add(h,26,0),k2,b,1)+line(add(p,-16,0),add(q,16,0),ink,19)+line(add(p,-16,0),add(q,16,0),'#D36C82',13)+[-1,1].map(f=>arm(add(h,43*f,-107),add(h,64*f,-46),add(h,(70+4*(l+r))*f,8))).join('')
});
// Top foot stays on the bench, elbow stays on the floor. The hips dip a little, then rise into one straight line.
register('copenhagen_plank',5,'Hold the top foot on the bench and the elbow under the shoulder. Keep the hips lifted.',(t,u)=>{
 const top=[480,281],line0=7,q=line0-7*u,h=polar(top,-186,q),elbow=[185,345];
 const s=ik(elbow,h,100,111,1),angle=Math.atan2(s[1]-h[1],s[0]-h[0])/rad-270+(s[1]>h[1]?360:0);
 const low=q+15,lk=polar(h,94,low),la=polar(lk,92,low+1);
 return group(post([532,326],[532,355])+post([513,355],[546,355])+leg(h,lk,la,-8,true)+rect(424,306,122,20,7,pad)+
  body(h,angle,false,0,false,[0,-186,24,true])+arm(s,elbow,add(elbow,63,0),true)+leg(h,polar(h,94,q),top,0)+arm(add(s,4,-21),ik(add(s,4,-21),add(h,-8,-29),62,62,1),add(h,-8,-29)),16,20,0,.94)
});
function lateral(t,u,bench){
 const h=[287,bench?268:354],angle=bench?-78:-90,s=shoulder(h,angle);
 const farK=add(h,91,bench?19:3),farA=add(h,182,bench?35:5);
 let k=polar(h,94,bench?4:-5-33*u),a=polar(k,92,bench?4:-5-33*u);
 const elbow=[s[0]-2,bench?345:403],hand=add(elbow,63,0)
 const support=bench?rect(414,306,132,20,7,pad)+post([532,326],[532,355])+post([513,355],[546,355]):'';
 const low=bench?leg(h,polar(h,93,17-u),polar(polar(h,93,17-u),92,20-u),-11,true):leg(h,farK,farA,0,true);
 return group(support+low+body(h,angle,false,0,false,[0,-186,bench?29:23,true])+arm(s,elbow,hand,true)+leg(h,k,a,bench?0:-30*u)+arm(add(s,4,-21),add(s,47,-60),add(h,-8,-29)),16,20,0,.94);
}
register('side_lying_abduction',4.8,'Keep the hips stacked and lift the upper leg without rolling back.',(t,u)=>lateral(t,u,false));
const TAU=2*Math.PI;
// Ground marks that travel backwards by a whole number of gaps in one loop.
const track=(x0,x1,y,gap,offset)=>'<path d="M'+x0+' '+y+'H'+x1+'" fill="none" stroke="'+shade+'" stroke-width="6" stroke-linecap="butt" stroke-dasharray="'+gap*.62+' '+gap*.38+'" stroke-dashoffset="'+offset%gap+'"/>';
// Turns of the crank so far: n turns a loop, quicker in the middle of the loop by the given swing.
const surge=(t,n,swing)=>n*t-swing*Math.sin(TAU*t)/TAU;
// c crank centre, r crank length, h hip, a torso lean, w grip. Bike parts sit behind the rider.
function rider(bike,c,r,turn,h,a,w,head,sign=-1){
 const s=shoulder(h,a),near=polar(c,r,turn*360),far=polar(c,r,turn*360+180);
 const limb=(p,back)=>{const q=add(p,-15,-23);return leg(h,ik(h,q,94,92),q,0,back)+line(add(p,-25,1),add(p,25,1),ink,6)};
 const reach=(p,back)=>arm(s,ik(s,p,67,62,sign),p,back);
 return bike+line(c,far,ink,10)+limb(far,true)+reach(add(w,9,-2),true)+body(h,a,false,head)+line(c,near,ink,10)+limb(near,false)+reach(w,false)
}
const spokes=(p,r,n,turn,color=metal,w=4)=>Array.from({length:n},(_,i)=>line(p,polar(p,r,turn*360+i*360/n),color,w)).join('');
// Studio bike: easy turns, then a fast stretch with the chest low and wind lines.
register('bike_intervals',6,'Ride easy, then turn the pedals fast with the chest low. Ease off again when the interval ends.',(t,u)=>{
 const c=[285,392],turn=surge(t,8,4.4),push=ease(u,.25,.8),h=[222+6*push,284],w=[368,250],wheel=[404,404];
 const wind=push<=0?'':'<g opacity="'+push+'">'+[[60,196,66],[36,250,58],[58,318,50]].map(([x,y,l],i)=>line([x-14*push+8*Math.sin(TAU*(turn+i/3)),y],[x+l*push,y],shade,6)).join('')+'</g>';
 const bike=wind+post([140,480],[138,498])+post([428,474],[442,498])+post([92,500],[190,500])+post([392,500],[490,500])+
  dot(wheel,68,metal)+dot(wheel,52,shorts)+spokes(wheel,44,5,turn*1.5,metal,6)+pin(wheel)+post([140,482],c)+post(c,[414,372])+post(c,[222,308])+rect(170,304,96,15,7,pad)+
  post([416,384],[376,262])+post([354,247],[402,259],11)+dot(c,46,metal)+pin(c);
 return rider(bike,c,43,turn,h,26+21*push,w,-(26+21*push)*.62)
});
// Upright bike: tall chest, high handles, calm even turns.
register('zone_2_ride',4.8,'Sit tall with loose shoulders. Turn the pedals at a calm, even pace you could chat through.',t=>{
 const c=[276,404],turn=4*t,h=[230,290],w=[348,226];
 const bike=post([134,500],[448,500],16)+path('M250 492Q236 420 262 372Q322 346 372 366L392 230L414 232L424 420Q426 470 408 492Z',metal,ink,5)+dot([366,428],36,shorts)+spokes([366,428],28,3,turn/2,'#9E7D8A',5)+pin([366,428])+
  post([214,498],[222,320],18)+rect(170,309,108,18,9,pad)+group(rect(-9,-34,18,62,7,shorts)+rect(-5,-26,8,30,3,light,ink,2),410,206,14)+post([396,250],[346,228],11)+dot(c,40,metal)+pin(c);
 return rider(bike,c,38,turn,h,7,w,-6)
});
// Road bike outside: seated and easy, then up out of the saddle for the hard stretch.
register('cycling_intervals',6,'Roll along seated, then stand and drive the pedals for the hard stretch. Sit back down to recover.',(t,u)=>{
 const c=[256,434],turn=surge(t,8,3.6),up=ease(u,.25,.8),R=74,rear=[122,438],frontW=[432,438];
 const bob=5*up*Math.cos(2*TAU*turn),h=[206+54*up,297-17*up+bob],a=54-13*up,w=[392,302];
 const wheel=p=>dot(p,R,'none',ink,13)+dot(p,R,'none',metal,7)+spokes(p,R-6,5,turn*1.5,'#9E7D8A',3)+dot(p,8);
 const road=track(40,520,516,TAU*R*1.5/4,TAU*R*1.5*turn);
 const bike=road+wheel(rear)+wheel(frontW)+post(rear,c,8)+post(rear,[212,346],8)+post(c,[204,326],10)+post(c,[384,356],11)+post([212,346],[378,334],10)+post([374,318],frontW,10)+
  path('M374 320L382 304Q412 292 420 312Q422 334 400 336','none',ink,15)+path('M374 320L382 304Q412 292 420 312Q422 334 400 336','none',berry,8)+rect(166,316,72,13,6,pad)+dot(c,30,metal)+pin(c);
 return rider(bike,c,38,turn,h,a,w,-a*.62)
});
// One stride cycle. The planted shoe moves with the ground: it rolls over the heel, lies flat, then rolls over the ball.
function stride(g,f,hipY){
 const V=(g.front-g.back)/g.stance;
 const foot=x=>{
  const r=-g.heel*(1-ease(x,0,.16*g.stance))+g.push*ease(x,.5*g.stance,g.stance*1.05);
  const p=r<0?[-16,22]:[28,22],n=polar([0,0],Math.hypot(...p),Math.atan2(p[1],p[0])/rad+r);
  return [265+g.front-V*x+p[0]-n[0],489+p[1]-n[1],r]
 };
 if(f<=g.stance)return foot(f);
 const T=1-g.stance,e=.004,o=foot(g.stance),b=foot(g.stance-e),i=foot(0),n=foot(e);
 const v0=o.map((q,j)=>(q-b[j])/e),v1=n.map((q,j)=>(q-i[j])/e);
 const keys=[[0,o,v0],...g.swing.map(([z,x,y,r])=>[z*T,[265+x,489-y,r]]),[T,i,v1]];
 for(let j=1;j<keys.length-1;j++)keys[j][2]=keys[j][1].map((_,q)=>(keys[j+1][1][q]-keys[j-1][1][q])/(keys[j+1][0]-keys[j-1][0]));
 const x=f-g.stance;let j=0;while(j<keys.length-2&&x>keys[j+1][0])j++;
 const [ta,pa,va]=keys[j],[tb,pb,vb]=keys[j+1],d=tb-ta,z=(x-ta)/d;
 return pa.map((q,m)=>(2*z**3-3*z*z+1)*q+(z**3-2*z*z+z)*d*va[m]+(3*z*z-2*z**3)*pb[m]+(z**3-z*z)*d*vb[m])
}
function gait(t,g){
 // Runners sink over the planted foot and float between steps. A walker does the opposite.
 const h=[265,g.hip+g.bounce*Math.cos(2*TAU*(t-g.stance/2))],s=shoulder(h,g.lean);
 const V=(g.front-g.back)/g.stance;
 const step=far=>{
  const f=(t+(far?.5:0))%1,[x,y,r]=stride(g,f,h[1]),foot=[x,y],q=Math.cos(TAU*(f+.05));
  const e=polar(s,67,g.arm[0]+g.arm[1]*q),w=polar(e,62,g.arm[0]+g.arm[1]*q-g.arm[2]+g.arm[3]*q);
  return [leg(h,ik(h,foot,94,92),foot,r,far),arm(s,e,w,far)]
 };
 const l=step(true),r=step(false);
 return track(70,490,517,V/g.marks,V*t)+l[0]+l[1]+body(h,g.lean,false,-g.lean*.8)+r[0]+r[1]
}
// front and back: where the planted ankle lands and leaves, next to the hip. swing: time, x, height, shoe tilt.
// arm: upper arm angle, swing, elbow bend, extra bend in front. Each loop holds four strides.
for(const [slug,seconds,cue,g] of [
 ['running_intervals',2.4,'Run tall and quick. Drive the knee forward and push the ground away behind you.',
  {stance:.29,front:32,back:-69,heel:0,push:52,hip:315,bounce:11,lean:13,marks:2,arm:[98,46,96,10],swing:[[.3,-98,108,80],[.62,10,84,36],[.85,60,46,2]]}],
 ['tempo_run',2.8,'Settle into a strong, even stride. Lean slightly from the ankles and keep the arms compact.',
  {stance:.35,front:32,back:-62,heel:4,push:44,hip:314,bounce:7,lean:8,marks:2,arm:[98,30,92,8],swing:[[.32,-78,82,66],[.64,12,62,24],[.86,49,27,-2]]}],
 ['easy_run',3.2,'Keep it light and relaxed. Take short, soft steps and let the shoulders drop.',
  {stance:.42,front:28,back:-46,heel:3,push:34,hip:313,bounce:4.5,lean:3,marks:1,arm:[94,17,78,6],swing:[[.34,-48,46,44],[.66,6,34,14],[.88,38,15,-2]]}],
 ['easy_walk',4.8,'Walk at an easy pace. Land on the heel, roll to the toes and let the arms swing loose.',
  {stance:.61,front:52,back:-54,heel:20,push:28,hip:307,bounce:-3,lean:1,marks:2,arm:[88,27,20,-9],swing:[[.34,-34,26,32],[.66,20,13,2],[.88,50,9,-16]]}]
])register(slug,seconds,cue,t=>gait(t*4%1,g));
function floorBridge(u,slide){
 const s=[163,346],foot=[slide?400+53*(1-u):395,351];
 const hip=polar(s,111,slide?-12-10*u:-2-31*u);
 const angle=Math.atan2(s[1]-hip[1],s[0]-hip[0])/rad+90-360;
 const k=ik(hip,foot,94,92,1);
 const dx=-64,dy=-31;const fixed=[dx*Math.cos(angle*rad)+dy*Math.sin(angle*rad),-111-dx*Math.sin(angle*rad)+dy*Math.cos(angle*rad),-angle-80];return group(leg(add(hip,4,-7),add(k,14,-5),add(foot,15,-5),-4,true)+body(hip,angle,false,0,false,fixed)+leg(hip,k,foot,slide?-17:0)+arm(s,add(s,63,4),add(s,123,3))+(slide?rect(foot[0]-25,373,81,8,4,pad):''),11,0,0,.98)
}
register('floor_glute_bridge',4.6,'Press through both feet. Raise the hips while keeping the ribs down, then lower slowly.',(t,u)=>floorBridge(u,false));
register('slider_leg_curl',5,'Rest heels on sliders. Keep the pelvis elevated as you draw both heels in and extend again.',(t,u)=>floorBridge(u,true));
function unloaded(t,u,kind){
 const split=kind===2,rev=kind===1;
 const distance=split?1:rev?ease(u,0,.46):0;
 const bend=rev?ease(u,.26,1):u;
 const h=[265-(split||rev?24:36)*bend,316+((split||rev)?66:91)*bend+distance*(split?30:20)];
 const angle=(split||rev?5:3)+bend*(split||rev?5:27);
 const ankle=[split?335:rev?306:284,494],rear=[(split||rev?230:304)-distance*(split?71:88),(split||rev?494:490)-(rev?35*Math.sin(distance*Math.PI):0)-distance*(rev?29:0)];
 const s=shoulder(h,angle);
 const rearTilt=split?30+29*bend:rev?49*distance:0;
 if(split){
  const toe=[177,517],off=polar([0,0],Math.hypot(42,21),rearTilt+26.565);
  rear[0]=toe[0]-off[0];rear[1]=toe[1]-off[1]
 }
 return leg(h,ik(h,rear,94,92),rear,rearTilt,true)+body(h,angle,false,-angle*.7)+leg(h,ik(h,ankle,94,92),ankle)+arm(s,add(s,47,46),add(s,74,-3))
}
for(const [i,slug,cue] of [[0,'bodyweight_squat','Sit down between the hips. Keep the feet grounded and the knees tracking over the toes.'],[1,'bodyweight_reverse_lunge','Step back, lower with the front heel planted, then return to standing.'],[2,'bodyweight_split_squat','Keep both feet in the same split stance. Lower the back knee and rise without taking a step.']])register(slug,5,cue,(t,u)=>unloaded(t,u,i));
}
