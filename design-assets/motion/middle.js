// Core holds, loaded carries and machine drills. World units are fixed within each set.
// Side plank seen from the front of the body. The elbow and the ankle stay put, only the hip moves.
function sidePlankPose({ankle,elbow,dip,rise,support=null,foot=-49}){
 const h=polar(ankle,186,180+rise-dip),reach=Math.hypot(34,111);
 const low=ik(h,elbow,reach,67,-1);
 const a=(Math.atan2(low[1]-h[1],low[0]-h[0])-Math.atan2(-111,-34))/rad;
 const at=(x,y)=>add(h,x*Math.cos(a*rad)-y*Math.sin(a*rad),x*Math.sin(a*rad)+y*Math.cos(a*rad));
 const top=at(36,-111),hand=at(41,-14),knee=mix(h,ankle,94/186);
 const under=support?support(h):leg(add(h,4,6),add(knee,2,8),add(ankle,-4,8),-49,true);
 return under+arm(low,elbow,add(elbow,-62,0),true)+body(h,a,true,-4,false)+leg(h,knee,ankle,foot)+
 arm(top,ik(top,hand,67,62,1),hand);
}
(()=>{
const D=Math.PI/180, c=a=>Math.cos(a*D), s=a=>Math.sin(a*D);
const post=(p,q,w=13,fill=metal)=>line(p,q,ink,w+5)+line(p,q,fill,w);
const cable=(p,q)=>line(p,q,ink,4);
const rail=(x,y,w)=>rect(x,y,w,14,5);
const pin=(p,r=10)=>dot(p,r,metal)+dot(p,r*.38,light,ink,2);
const hand=(p)=>pawGrip(p);
const limb=(a,b,sign=1,far=false)=>arm(a,ik(a,b,67,62,sign),b,far);
const crossed=(h,a)=>arm(shoulder(h,a),polar(shoulder(h,a),63,a+60),polar(shoulder(h,a),30,a-5));
const offset=(hip,a,dx,dy)=>add(hip,c(a)*dx-s(a)*dy,s(a)*dx+c(a)*dy);
function kneel(h,k,far=false){
 const shift=far?13:0;
 return leg(add(h,shift,0),add(k,shift,0),add(k,shift-91,-13),126,far);
}
register('ab_wheel_rollout',5.6,'Keep the knees still. Roll out only as far as the trunk stays braced.',(t,u)=>{
 const k=[167,374], a=47+20*u+22*Math.sin(Math.PI*u), h=polar(k,94,-145+122*u), sh=shoulder(h,a);
 const axle=[sh[0]+Math.sqrt(Math.max(0,128**2-(361-sh[1])**2)),361];
 const rim=dot(axle,31,metal)+dot(axle,21,pad);
 let spokes='';
 for(let i=0;i<3;i++)spokes+=line(axle,polar(axle,20,i*120+axle[0]*180/Math.PI/31),ink,4);
 const farW=add(axle,11,-3),nearW=add(axle,-8,3);
 return rect(58,395,150,11,5,pad)+kneel(h,k,true)+arm(add(sh,11,-3),mix(add(sh,11,-3),farW,.52),farW,true)+
 body(h,a,false,-22)+kneel(h,k)+rim+spokes+pin(axle,8)+post(farW,nearW,6)+arm(sh,mix(sh,nearW,.52),nearW);
});
register('hollow_hold',5.5,'Keep the lower back down and both ends lifted. Breathe without rocking.',(t,u)=>{
 const h=[307,359],a=-73+u*.6,sh=shoulder(h,a);
 function reach(far){
  const start=add(sh,-4,far?7:0),el=polar(start,67,far?169:178);
  return arm(start,el,polar(el,62,far?173:183),far);
 }
 function straight(far){
  const start=add(h,0,far?8:0),angle=far?-13:-18,k=polar(start,94,angle);
  return leg(start,k,polar(k,92,angle),angle-48,far);
 }
 return straight(true)+body(h,a,false,5,false,[24,-183,5,false])+reach(true)+straight(false)+reach(false);
});
register('cable_crunch',5,'Keep the rope by the temples. Draw ribs toward the hips, then uncurl slowly.',(t,u)=>{
 const k=[229,440],h=[205,349],a=6+47*u,top=[466,80];
 // The lower lumbar anchor stays over the pelvis as the ribs curl toward it.
 const rib=add(h,5+19*u,-64+18*u), sh=polar(rib,47,a-90);
 const neck=polar(sh,75,a-90), skew=6+6*u;
 const chestAt=polar(polar(rib,47,a-90),9,a+180),hipA=6+6*u;
 const back='M'+add(h,0,-14)+'Q'+add(mix(h,rib,.5),-8*u,-6-4*u)+' '+offset(rib,a,0,-10);
 const spine=path(back,'none',ink,57)+path(back,'none',fur,48.5);
 const waist=kcPelvis(h,hipA),chest=kcChest(chestAt,a);
 const torso=spine+waist+chest+group(catHead(false),...neck,a+skew);
 const hands=offset(neck,a+skew,-36,2),split=add(hands,44,-60);
 const stack=rect(456,54,28,411,6)+rail(397,460,142)+rect(435,240,61,193,6)+
 Array.from({length:8},(_,n)=>rect(439,253+n*22-47*u,53,17,3)).join('');
 return stack+cable(top,split)+pin(top,16)+line(split,add(hands,12,-8),ink,9)+kneel(h,k,true)+
 torso+kneel(h,k)+line(split,hands,ink,9)+limb(sh,hands,1);
});
register('pallof_press',5,'Stand side-on to the cable. Press straight out from the chest and do not let it turn you.',(t,u)=>{
 // Front view: the stack stands beside her, the hands press toward the viewer, so they grow and the cable stays square to the press.
 const h=[312,318],sh=shoulder(h),stack=[92,232],hands=[h[0],sh[1]+46+12*u],size=1+.55*u;
 const stance=side=>{const hip=add(h,side*25,0),foot=[h[0]+side*66,490];return leg(hip,ik(hip,foot,94,92,side),foot,0,side<0)};
 const reach=side=>{const from=add(sh,side*33,2),to=add(hands,side*9,0);return towardArm(from,add(mix(from,to,.5),side*(30-20*u),26-6*u),to,.9*u,side<0)};
 const paw=side=>group(pawGrip([0,0],side<0?kcFar:fur),hands[0]+side*9*size,hands[1],0,size);
 return rect(82,85,20,417,6)+rail(30,502,126)+pin(stack,14)+stance(-1)+stance(1)+body(h,0,true,0,false)+reach(1)+reach(-1)+
 cable(stack,add(hands,-22*size,0))+line(add(hands,-22*size,-12*size),add(hands,-22*size,12*size),ink,7)+paw(1)+paw(-1);
});
register('bird_dog',6,'Reach the opposite hand and heel away. Return to all fours before changing sides.',(t,u)=>{
 const tilt=83,h=[265,303],sh=shoulder(h,tilt),r=(1-Math.cos(t*4*Math.PI))/2;
 const reach=t<.5?r:0, kick=t<.5?0:r;
 function upper(amt,far){
  // The reaching arm swings up past the ear, so the face stays free.
  const start=add(sh,far?14:-9,3),planted=[start[0]+8,409],el=ik(start,planted,62,58,-1);
  const a1=Math.atan2(el[1]-start[1],el[0]-start[0])/rad,a2=Math.atan2(planted[1]-el[1],planted[0]-el[0])/rad;
  const e=polar(start,62,a1+(-17-a1)*amt);
  return arm(start,e,polar(e,58,a2+(-20-a2)*amt),far);
 }
 function lower(amt,far){
  const hip=add(h,far?15:-6,0),k=polar(hip,94,90+90*amt),foot=polar(k,92,191-11*amt);
  return leg(hip,k,foot,134+26*amt,far);
 }
 return lower(reach,true)+upper(kick,true)+body(h,tilt,false,0,false,[26,-181,2,false])+lower(kick,false)+upper(reach,false);
});
register('side_plank',5.6,'Stack the shoulder over the elbow. Lower the hip a little, then lift it back into one straight line.',(t,u)=>
 sidePlankPose({ankle:[474,402],elbow:[176,416],dip:8*u,rise:16.5}));
register('suitcase_carry',3.2,'Walk tall with one weight. Let the free arm swing and keep the shoulders level.',(t,u)=>{
 const h=[255,312+4*Math.cos(t*Math.PI*4)],sh=shoulder(h),swing=20*Math.cos(t*2*Math.PI);
 function stride(phase,far){
  const r=(t+phase)%1, contact=r<.5;
  const arc=contact?0:Math.sin((r-.5)*Math.PI*2),x=contact?53-r*212:-53+(r-.5)*212;
  const hip=add(h,far?6:0,0),heel=add([hip[0],488],x,-38*arc);
  return leg(hip,ik(hip,heel,94,92,1),heel,arc*22,far);
 }
 const e=polar(sh,67,80+swing),w=polar(e,62,59+swing);
 const grip=add(sh,8,126),held=add(grip,0,8);
 return stride(.5,true)+arm(sh,e,w,true)+body(h,0)+stride(0,false)+limb(sh,grip,-1)+db(held,0)+hand(held);
});
// The same forefoot world point drives both calf patterns.
function ankle(p,a){return offset(p,a,-37,-24)}
register('standing_calf_raise',4.4,'Rise through both forefeet together. Lower the heels without rocking forward.',(t,u)=>{
 const a=42*u,f=ankle([291,502-15*Math.sin(a*D)],a),h=add(f,-3,-184),sh=shoulder(h),grip=[362,299];
 const calf=far=>{
  const step=far?30:0,k=add(h,4+step,93);
  return leg(add(h,step,0),k,add(f,step,0),a,far);
 };
 return group(rail(222,503,215)+rect(365,297,15,207,4)+rail(328,288,80)+calf(true)+
 body(h,0)+calf(false)+limb(sh,grip,-1),0,16);
});
register('seated_calf_raise',4.8,'Balance the forefeet on the block. Lift the thigh pad by raising both heels.',(t,u)=>{
 const h=[223,326],a=-10+46*u,f=ankle([351,441-15*Math.max(0,Math.sin(a*D))],a),k=ik(h,f,94,92,1);
 const pivot=[438,316],contact=add(k,-8,-34),grip=add(contact,-3,-32);
 return rect(196,355,25,122,5)+rail(120,472,344)+rect(321,441,84,31,5)+rect(429,316,18,156,4)+
 rect(153,344,128,24,8,pad)+leg(add(h,19,0),add(k,19,0),add(f,19,0),a,true)+
 body(h,0)+leg(h,k,f,a)+post(pivot,contact)+pin(pivot)+rect(contact[0]-26,contact[1]-12,54,24,7,pad)+post(contact,grip,8)+limb(shoulder(h),grip,-1);
});
register('rock_climbing',5,'Maintain three points of contact while one hand reaches to the next hold.',(t,u)=>{
 const go=ease(t,.08,.4)-ease(t,.6,.92),h=[255-6*go,325-10*go],sh=shoulder(h),feet=[[159,445],[374,407]];
 // The hand leaves one hold, travels, then stays closed on the next one for a while.
 const right=[403,215],low=[122,224],high=[150,112];
 const left=add(mix(low,high,go),-16*Math.sin(go*Math.PI),0);
 function jug(x,y){return rect(x-31,y-11,62,23,11,pad)+line([x-17,y-4],[x+17,y-4],'#C86A85',4)}
 let wall=rect(60,62,440,447,17,'#9E7D8A');
 for(const p of [low,high,right,[434,109],[103,328],[439,320],[293,451],...feet.map(f=>add(f,15,31))])wall+=jug(...p);
 const rearHead=path('M-53 -13Q-65 -44 -53 -61Q-46 -69 -22 -47Q1 -56 22 -47Q46 -69 53 -61Q65 -44 53 -13Q54 1 63 8L54 11L60 17Q41 48 0 48Q-41 48 -60 17L-54 11L-63 8Q-54 1 -53 -13Z',fur,ink,5);
 const back=body(h,0,true,0,false).replace(catHead(true),rearHead+
 path('M-37 24Q-19 37 -6 28L-1 34L8 27Q21 33 34 23','none',shade,3))+
 group(path('M-19 -123L-10 -128L0 -112L10 -128L19 -123L10 -100L24 -79L-24 -79L-10 -100Z',berry,'none')+
 path('M0 -110L-23 -84M0 -110L23 -84','none',ink,2)+
 path('M-5 3C-50 13 -22 65 5 53C18 46 26 63 12 71C-41 93 -75 1 -8 -13Q4 -10 -5 3Z',fur,ink,5),...h);
 return wall+leg(add(h,-24,0),ik(add(h,-24,0),feet[0],94,92,-1),feet[0],0,true)+
 leg(add(h,24,0),ik(add(h,24,0),feet[1],94,92),feet[1])+
 back+limb(add(sh,-42,0),left,1)+hand(left)+limb(add(sh,42,0),right,-1,true)+pawGrip(right,kcFar);
});
function bridge(u,bench){
 const base=bench?[185,288]:[189,377],a=bench?-56-34*u:-90-27*u;
 const h=polar(base,111,a+90),foot=bench?[394,374]:[385,390],k=ik(h,foot,94,92,1);
 const near=leg(h,k,foot),far=leg(add(h,23,0),add(k,23,-5),add(foot,23,0),0,true);
 const seat=bench?post([150,330],[150,390])+post([204,330],[204,390])+rail(122,389,110)+rect(134,311,86,25,8,pad):'';
 const load=add(h,-1,-33);
 const arms=bench?db(load,0)+limb(base,load,-1):arm(base,add(base,61,22),add(base,122,24));
 if(bench)return seat+far+body(h,a,false,26,false)+near+arms;
 const torso=body(h,a,false,0,false).replace(group(catHead(false),6,-186,0),'');
 const head=[112,352];
 return far+torso+post(base,add(head,37,4),30,fur)+group(catHead(false),...head,-80)+near+arms;
}
register('hip_thrust',5,'Steady the dumbbell across the hips. Keep the shoulders on the bench and lift to level.',(t,u)=>bridge(u,true));
register('single_leg_romanian_deadlift',5.4,'Hinge at the hip. Reach the free heel back as the opposite hand lowers the weight.',(t,u)=>{
 const foot=[268,491],k=[283+7*u,401],h=polar(k,94,-103-18*u),a=6+68*u;
 const sh=shoulder(h,a),trail=polar(h,94,98+66*u),heel=polar(trail,92,97+68*u);
 const far=add(sh,6,-4),grip=polar(far,127,90+22*u);
 const free=polar(sh,67,105+28*u);
 return leg(h,k,foot,0,true)+arm(far,mix(far,grip,.52),grip,true)+db(grip)+
 body(h,a,false,-8*u)+leg(h,trail,heel,a)+arm(sh,free,polar(free,62,67+23*u));
});
register('leg_extension',5,'Keep the thighs supported. Straighten both knees into the shin roller and lower slowly.',(t,u)=>{
 const h=[204,324],k=add(h,94,0),a=96-91*u,foot=polar(k,92,a);
 const roller=polar(polar(k,71,a),25,a-90);
 const seat=rect(170,347,127,23,7,pad)+rect(144,202,27,161,9,pad)+post([191,363],[191,461])+rail(101,455,286);
 const grip=add(h,-32,16);
 return seat+leg(add(h,16,-4),add(k,16,-4),add(foot,16,-4),a-90,true)+
 body(h,0)+leg(h,k,foot,a-90)+post(k,roller,11)+pin(k)+dot(roller,18,pad)+pin(roller,8)+
 post(add(grip,0,21),grip,10)+limb(shoulder(h),grip,-1);
});
register('glute_bridge',5,'Keep both feet flat. Lift the hips without arching the lower back.',(t,u)=>bridge(u,false));
function tower(x,y=480){
 return rect(x-13,110,26,y-110,5)+rail(x-55,y,110)+rect(x-23,y-142,46,125,6)+pin([x,y-32],18);
}
register('cable_glute_kickback',5.3,'Hold the supports. Drive the cuffed leg backward without moving the pelvis.',(t,u)=>{
 const h=[252,320],a=23,sh=shoulder(h,a),foot=[277,496],base=[417,466];
 const grip=[417,262],k=polar(h,94,88+34*u),heel=polar(k,92,118+30*u);
 const cuff=polar(k,75,118+30*u);
 return tower(417,498)+leg(h,ik(h,foot,94,92),foot,0,true)+limb(add(sh,7,-3),add(grip,0,-19),-1,true)+
 body(h,a,false,-22)+leg(h,k,heel,5+28*u)+limb(sh,grip,-1)+cable(base,cuff)+group(rect(-17,-10,34,20,5,shorts)+rect(-7,-9,15,18,2,berry),...cuff,28+30*u);
});
register('cable_hip_abduction',5,'Stand side-on. Keep the pelvis still while the outside ankle travels out and back.',(t,u)=>{
 const h=[272,308],sh=shoulder(h),support=[302,493],working=add(h,-23,0);
 const k=polar(working,94,104+30*u),f=polar(k,92,108+30*u),cuff=polar(k,75,108+30*u);
 const grip=[425,245],fixed=add(h,25,0);
 return tower(425,486)+leg(fixed,ik(fixed,support,94,92),support,0,true)+
 body(h,0,true,0,false)+leg(working,k,f,2+33*u)+limb(add(sh,40,0),grip,-1,true)+
 limb(add(sh,-40,0),add(h,-46,-24),-1)+cable([425,454],cuff)+
 group(rect(-18,-11,36,22,4,shorts)+pin([12,0],6),...cuff,18+30*u);
});
register('back_extension',5.2,'Fold forward over the hip pad, then rise until the torso lines up with the legs.',(t,u)=>{
 const h=[266,235],k=[172,235],foot=[80,235],a=90+49*u;
 const frame=post([83,239],[83,419])+post([218,272],[218,419])+rail(36,410,244)+post([87,293],[216,375]);
 return frame+rect(129,253,120,25,8,pad)+leg(h,k,foot,95,true)+body(h,a,false,-6,false)+
 leg(h,k,foot,95)+dot([95,207],17,pad)+dot([95,262],17,pad)+pin([95,207],7)+pin([95,262],7)+crossed(h,a);
});
})();
