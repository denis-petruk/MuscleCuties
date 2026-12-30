// Flow, interval, breathing and water movements (14). Loaded after the other motion files.
// Poses are keyframed joint angles. Segment lengths are fixed by forward kinematics:
// thigh 94, shin 92, upper arm 67, forearm 62, torso hip-to-shoulder 111.
// Keyframes are blended with smoothstep, so every key is a held pose and the loop closes on itself.
{
const flS=x=>{x=Math.min(1,Math.max(0,x));return x*x*(3-2*x)};
const flANG=new Set(['T','hd','L','R','sh']);
const flWrap=d=>((d+540)%360)-180;
const flAng=(p,q)=>Math.atan2(q[1]-p[1],q[0]-p[0])/rad;
function flBlend(a,b,f,key){
 if(typeof a==='number')return flANG.has(key)?a+flWrap(b-a)*f:a+(b-a)*f;
 if(Array.isArray(a))return a.map((v,i)=>flBlend(v,b[i],f,key));
 if(a&&typeof a==='object')return Object.fromEntries(Object.keys(a).map(k=>[k,flBlend(a[k],b[k],f,k)]));
 return a;
}
function flAt(K,t){const n=K.length,x=(((t%1)+1)%1)*n,i=Math.floor(x);return flBlend(K[i%n],K[(i+1)%n],flS(x-i),'')}
// Thigh and shin angles reaching ankle A from hip H.
function flLegA(H,A,sg=1){const k=ik(H,A,94,92,sg);return [flAng(H,k),flAng(k,A)]}
// Keep a point within reach r of origin o, on the same bearing.
function flClamp(o,p,r){const d=Math.hypot(p[0]-o[0],p[1]-o[1]);if(d<=r)return p;return [o[0]+(p[0]-o[0])*r/d,o[1]+(p[1]-o[1])*r/d]}
// Pose from hip, torso angle and either explicit leg/arm angles or ankle and wrist targets.
function flP(o){
 const H=o.H,T=o.T??0,S=shoulder(H,T);
 const armA=W=>{const e=ik(S,W,67,62,o.es??-1);return [flAng(S,e),flAng(e,W)]};
 return {H,T,hd:o.hd??0,L:o.L??[flLegA(H,o.nA,o.ls??1),flLegA(H,o.fA,o.ls??1)],R:o.R??[armA(o.nW),armA(o.fW)],sh:o.sh??[0,0],br:o.br??0,tl:o.tl??(H[1]<440)}
}
function flPaw(h,k,a,far){const c=far?shade:fur;return segment(h,k,26,18,6,c,true)+segment(k,a,18,11,4.2,c,true)+dot(a,9,c,ink,2.5)}
function flDraw(p,o={}){
 const H=p.H,S=shoulder(H,p.T);
 const K=i=>polar(H,94,p.L[i][0]),A=i=>polar(K(i),92,p.L[i][1]);
 const E=i=>polar(S,67,p.R[i][0]),W=i=>polar(E(i),62,p.R[i][1]);
 const lg=(i,far)=>o.paws?flPaw(H,K(i),A(i),far):leg(H,K(i),A(i),p.sh[i],far);
 const far=lg(1,true)+arm(S,E(1),W(1),true);
 const near=lg(0,false)+arm(S,E(0),W(0),false);
 const b=body(H,p.T,false,p.hd,o.tail??p.tl);
 const bs=p.br?'<g transform="translate('+H[0]+' '+H[1]+') scale('+(1+p.br)+') translate('+(-H[0])+' '+(-H[1])+')">'+b+'</g>':b;
 return (o.pre||'')+far+bs+near+(o.post||'');
}
const flMat=(x0,x1)=>rect(x0,519,x1-x0,12,6,shade,ink,2.4);
const flMatOpt={pre:flMat(40,520)};
// Straight body on the toes. Shoulder above the wrist at height Sy, toes on the mat (ankle at Ay).
function flPlankAt(Wx,Sy=377,Ay=470,sh=70){
 const S=[Wx,Sy];const dx=Math.sqrt(297*297-(Sy-Ay)*(Sy-Ay));const A=[Wx-dx,Ay];
 const H=[A[0]+186/297*(S[0]-A[0]),A[1]+186/297*(S[1]-A[1])];
 const a=flAng(H,A);
 return {H,T:flAng(H,S)+90,A,a,sh};
}
function flPlank(Wx,Sy=377,Ay=470,opt={}){
 const q=flPlankAt(Wx,Sy,Ay);
 return flP({H:q.H,T:q.T,L:[[q.a,q.a],[q.a,q.a]],sh:[q.sh,q.sh],nW:[Wx,506],fW:[Wx+10,506],hd:opt.hd??-8,br:0});
}

// 85 hiit_intervals: plank with mountain climbers. Support leg straight, the other knee drives toward the chest.
// The ankles follow a low arc between both ends, so the shoes clear the mat while the legs change over.
const flPlankBase=flPlank(348,377,470),flClimbA=flPlankAt(348,377,470).A;
function flClimb(t){
 const x=(((t%1)+1)%1)*16,i=Math.floor(x),f=flS(x-i),H=flPlankBase.H,near=add(H,8,52);
 const foot=k=>add(mix(flClimbA,near,k),0,-40*Math.sin(Math.PI*k)),k=i%2?f:1-f;
 return {...flPlankBase,L:[flLegA(H,foot(k)),flLegA(H,foot(1-k))],sh:[70-10*k,60+10*k]};
}

// 92 mobility_flow: cat-cow with a flexible spine (rib and pelvis groups joined by a curved spine).
const flCatH=[240,405],flCatS=[345,377];
const flCatK=(b,hy,hd)=>({H:flCatH,S:flCatS,b,hy,hd});
const flMobK=[flCatK(30,22,30),flCatK(-24,-14,-20),flCatK(30,22,30),flCatK(-24,-14,-20)];

// 93 yoga_flow: downward dog, plank, low cobra, plank.
const flDogW=[370,506],flDogS=polar(flDogW,129,-110),flDogA=[100,470];
const flDogH=(()=>{const h1=ik(flDogA,flDogS,186,111,1),h2=ik(flDogA,flDogS,186,111,-1);return h1[1]<h2[1]?h1:h2})();
const flDog=flP({H:flDogH,T:flAng(flDogH,flDogS)+90,L:[[flAng(flDogH,flDogA),flAng(flDogH,flDogA)],[flAng(flDogH,flDogA),flAng(flDogH,flDogA)]],sh:[70,70],nW:flDogW,fW:[flDogW[0]+10,506],hd:-10});
const flMidMat=[296,497];
const flOnMat=(T,W,hd,br=0)=>{const H=flMidMat;const A=[110,497];return flP({H,T,L:[[180,180],[180,180]],sh:[180,180],nW:W,fW:[W[0]+10,506],hd,br})};
const flCobra=flOnMat(50,[350,506],-20);
const flYogaK=[flDog,flPlank(348,377,470),flCobra,flPlank(348,377,470)];

// 94 slow_flow_yoga: child's pose, tabletop.
const flChild=flP({H:[175,452],T:91,hd:4,L:[[28,180],[26,178]],sh:[180,180],nW:[405,506],fW:[412,506],es:1});
const flTable=flP({H:[250,405],T:75.5,hd:-8,L:flKneel(),sh:[180,180],nW:[358,506],fW:[358,506],es:1});
function flKneel(){return [[90,180],[88,178]]}
const flSlowMid=flP({H:[212,430],T:88,hd:0,L:[[60,180],[58,178]],sh:[180,180],nW:[384,506],fW:[390,506],es:1});
const flSlowK=[flChild,flTable];

// 95 hip_opening_yoga: low lunge, back knee on the mat, hips sink forward and down.
const flBackKnee=[170,500];
function flLunge(sweep,T){
 const H=[flBackKnee[0]+94*Math.cos(sweep*rad),flBackKnee[1]+94*Math.sin(sweep*rad)];
 const Af=[300,497],Kf=ik(H,Af,94,92,1),S=shoulder(H,T);
 const W=flClamp(S,[Kf[0]-6,Kf[1]-26],126);
 return flP({H,T,hd:-8,L:[flLegA(H,Af),[flAng(H,flBackKnee),180]],sh:[0,180],nW:W,fW:[W[0]+6,W[1]+4]});
}
const flHipK=[flLunge(-90,0),flLunge(-56,8)];

// 96 vinyasa_flow: plank, chaturanga, upward dog, downward dog.
const flChat=flPlank(340,440,470,{hd:0});
const flUpDog=flOnMat(15,[350,506],-30);
const flVinK=[flPlank(348,377,470),flChat,flUpDog,flDog];

// 97 power_yoga: chair to warrior I with a lifted step.
const flChairH=[230,385],flChairS=shoulder(flChairH,10);
const flChairN=[flChairS[0]+125*Math.cos(-20*rad),flChairS[1]+125*Math.sin(-20*rad)];
const flChairF=polar(flChairS,125,-28);
const flChair=flP({H:flChairH,T:10,hd:-6,nA:[255,495],fA:[245,495],nW:flChairN,fW:flChairF});
const flWarH=[230,350],flWarS=shoulder(flWarH,0);
const flWarrior=flP({H:flWarH,T:0,hd:-6,nA:[300,497],fA:[116,497],nW:polar(flWarS,129,-6),fW:polar(flWarS,129,-14)});
const flStepS=shoulder([235,368],5);
const flStep=flP({H:[235,368],T:5,hd:-6,nA:[280,452],fA:[190,470],nW:polar(flStepS,129,-6),fW:polar(flStepS,129,-14)});
const flPowerK=[flChair,flStep,flWarrior,flStep];

// 98 yin_yoga: long seated forward fold. Chest over the thighs, head above the shins, face never covered.
const flYinH=[170,493];
const flYinUp=flP({H:flYinH,T:0,hd:0,L:[[0,0],[-3,-3]],sh:[0,0],nW:[295,415],fW:[300,418]});
const flYinFold=flP({H:flYinH,T:54,hd:-16,L:[[0,0],[-3,-3]],sh:[0,0],nW:[342,472],fW:[350,470],br:0.02});
const flYinK=[flYinUp,flYinFold,flYinFold,flYinUp];

// 99 restorative_yoga: bolster under the back and under the knees, chest slightly raised, arms relaxed.
const flResH=[330,455];
const flResT=-82;
const flResK0=flLegA(flResH,[420,495]);
const flRes=(br)=>flP({H:flResH,T:flResT,hd:0,L:[flResK0,flLegA(flResH,[432,489])],sh:[0,0],nW:[262,506],fW:[256,506],br,tl:false});
const flResKnee=(()=>{const k=polar(flResH,94,flResK0[0]);return k})();
const flResK=[flRes(0.02),flRes(0.07)];
const flBolster=rect(44,482,112,37,16,pad,ink,2.4)+rect(150,446,250,73,28,pad,ink,2.4)+rect(flResKnee[0]-30,flResKnee[1]+8,60,18,9,pad,ink,2.4);

// 100 pilates_flow: single leg stretch with head and shoulders lifted.
const flPilH=[300,493];
const flPilS=shoulder(flPilH,-70);
const flPilArms=[polar(flPilS,129,-40),polar(flPilS,129,-30)];
const flPilK=[
 flP({H:flPilH,T:-70,hd:-20,L:[[-105,30],[-25,-25]],nW:flPilArms[0],fW:flPilArms[1],tl:false}),
 flP({H:flPilH,T:-70,hd:-20,L:[[-25,-25],[-105,30]],nW:flPilArms[0],fW:flPilArms[1],tl:false})
];

// 101 active_recovery_flow: standing march. Arms go up behind the head, never over the face.
const flStH=[265,316],flStS=shoulder(flStH,0);
const flStand=(lifted,arms)=>flP({H:flStH,T:0,hd:0,L:[lifted===0?[0,90]:flLegA(flStH,[250,494]),lifted===1?[0,90]:flLegA(flStH,[268,494])],nW:arms[0],fW:arms[1]});
const flUp=polar(flStS,129,-102),flDown=polar(flStS,129,75),flMid=polar(flStS,129,25);
const flActK=[
 flStand(0,[flDown,flUp]),
 flStand(-1,[flMid,flMid]),
 flStand(1,[flUp,flDown]),
 flStand(-1,[flMid,flMid])
];

// 102 breathing_reset: front view, cross-legged, one hand on the chest and one on the belly.
const flBrK=[{b:0,ring:0},{b:1,ring:1}];
function flBreathFront(p){
 const H=[280,448];
 const b=p.b;
 const ring='<circle cx="280" cy="318" r="'+(206+8*b).toFixed(1)+'" fill="none" stroke="'+shade+'" stroke-width="'+(4+3*b).toFixed(1)+'" opacity="'+(0.35+0.25*b).toFixed(2)+'"/>';
 // Knees out, shins crossed in front. The second leg is the mirror image of the first.
 const mir=x=>'<g transform="translate(560 0) scale(-1 1)">'+x+'</g>',shin=far=>leg([H[0]-24,H[1]+4],[H[0]-108,H[1]+36],[H[0]-2,H[1]+46],4,far);
 const legs=shin(true)+mir(shin(false));
 const torso=body(H,0,true,0,false);
 const sL=[H[0]-42,H[1]-107],sR=[H[0]+42,H[1]-107];
 const wR=[H[0]+22,H[1]-74],wL=[H[0]-14,H[1]-22-2*b];
 const armR=arm(sR,ik(sR,wR,67,62,1),wR,false);
 const armL=arm(sL,ik(sL,wL,67,62,-1),wL,true);
 return ring+torso+legs+armL+armR;
}

// 103 swimming: front crawl. One arm pulls under the body while the other comes over the water with a high elbow.
const flSwimH=[238,306];
// Upper arm makes a full turn; the forearm swings down and back in the pull, then hangs from the elbow in the recovery.
const flCrawl=[[4,4],[38,72],[92,112],[150,158],[196,150],[250,112],[306,66],[340,24]];
function flCrawlArm(t){
 const n=flCrawl.length,x=(((t%1)+1)%1)*n,i=Math.floor(x),f=x-i,at=(k,j)=>flCrawl[((k%n)+n)%n][j]+(j===0?360*Math.floor(k/n):0);
 return [0,1].map(j=>{const p=at(i-1,j),q=at(i,j),r=at(i+1,j),s=at(i+2,j);
  return .5*(2*q+(r-p)*f+(2*p-5*q+4*r-s)*f*f+(3*q-p-3*r+s)*f*f*f)});
}
function flFin(h,phase,far){
 const c=far?kcFar:fur,k=polar(h,94,180+7*Math.sin(phase)),a=polar(k,92,180+11*Math.sin(phase-.9));
 return axis(a,add(a,Math.cos((180+16*Math.sin(phase-1.3))*rad),Math.sin((180+16*Math.sin(phase-1.3))*rad)),path('M-14 -9Q10 -13 32 -4Q37 0 32 4Q10 10 -14 9Z',c,ink,5))+leg(h,k,a,90,far).replace(shoe(a,90),'')+path('M'+(a[0]-3)+' '+(a[1]-7)+'V'+(a[1]+7),'none',far?kcFar:fur,8);
}
function flSwim(t){
 const S=shoulder(flSwimH,88),arms=far=>{const [u,f]=flCrawlArm(t+(far?.5:0)),e=polar(S,67,u);return arm(S,e,polar(e,62,f),far)};
 const kick=6*Math.PI*t;let top='';
 for(let x=20;x<=540;x+=10){const edge=Math.min(1,(x-20)/60,(540-x)/60);top+=(x===20?'M':'L')+x+' '+(290+5*edge*Math.sin(2*Math.PI*(x/130+2*t))).toFixed(2)}
 const water=path(top+'V436Q540 456 520 456H40Q20 456 20 436Z',shade,'none',0).replace('<path','<path fill-opacity="0.42"')+path(top,'none',shade,5);
 return flFin(flSwimH,kick+Math.PI,true)+arms(true)+body(flSwimH,88,false,-42)+flFin(flSwimH,kick,false)+arms(false)+water;
}

// 104 dance_cardio: front-view side step with arm swing, hip sway and a small bounce.
const flDanceP=[
 {H:[280,316],T:0,rf:[330,494],lf:[230,494],wr:[378,262],wl:[182,262]},
 {H:[274,312],T:-2,rf:[362,468],lf:[230,494],wr:[392,216],wl:[176,270]},
 {H:[268,316],T:-4,rf:[394,494],lf:[230,494],wr:[400,200],wl:[160,280]},
 {H:[274,312],T:-2,rf:[362,468],lf:[230,494],wr:[392,216],wl:[176,270]},
 {H:[280,316],T:0,rf:[330,494],lf:[230,494],wr:[378,262],wl:[182,262]},
 {H:[286,312],T:2,rf:[330,494],lf:[198,468],wr:[384,270],wl:[168,216]},
 {H:[292,316],T:4,rf:[330,494],lf:[166,494],wr:[384,280],wl:[160,200]},
 {H:[286,312],T:2,rf:[330,494],lf:[198,468],wr:[384,270],wl:[168,216]}
];
function flDance(p){
 const H=p.H,hR=[H[0]+25,H[1]],hL=[H[0]-25,H[1]];
 const kR=ik(hR,p.rf,94,92,1),kL=ik(hL,p.lf,94,92,1);
 const sR=[H[0]+42,H[1]-107],sL=[H[0]-42,H[1]-107];
 const eR=ik(sR,p.wr,67,62,-1),eL=ik(sL,p.wl,67,62,1);
 const mir=s=>'<g transform="translate(560 0) scale(-1 1)">'+s+'</g>';
 const mx=q=>[560-q[0],q[1]];
 const torso=body(H,p.T,true,0,false);
 const legs=leg(hR,kR,p.rf,0,false)+mir(leg(mx(hL),mx(kL),mx(p.lf),0,true));
 const arms=arm(sR,eR,p.wr,false)+mir(arm(mx(sL),mx(eL),mx(p.wl),true));
 return torso+legs+arms;
}

// Cat-cow body: spine is a curved tube from pelvis to chest. Bulge b > 0 arches up, b < 0 dips.
function flCat(p){
 const H=p.H,S=p.S;
 const mid=[(H[0]+S[0])/2,(H[1]+S[1])/2];
 const nx=S[1]-H[1],ny=-(S[0]-H[0]),nl=Math.hypot(nx,ny);
 const C=[mid[0]+nx/nl*p.b,mid[1]+ny/nl*p.b];
 const spine='M'+H[0]+' '+H[1]+'Q'+C[0].toFixed(1)+' '+C[1].toFixed(1)+' '+S[0]+' '+S[1];
 const hipA=flAng(H,C)+90,ribA=flAng(C,S)+90;
 const pelvis=kcPelvis(H,hipA),chest=kcChest(S,ribA);
 const legs=leg(H,[H[0],H[1]+94],[H[0]-92,H[1]+92],180,true);
 const farArm=arm(S,ik(S,[S[0]-4,506],67,62,-1),[S[0]-4,506],true);
 const nearLeg=leg(H,[H[0],H[1]+94],[H[0]-92,H[1]+92],180,false);
 const nearArm=arm(S,ik(S,[S[0],506],67,62,-1),[S[0],506],false);
 const body=path(spine,'none',ink,60)+path(spine,'none',fur,51)+chest+pelvis;
 const head=group(catHead(false),S[0]+52,S[1]-22+p.hy,p.hd);
 return farArm+legs+body+head+nearLeg+nearArm;
}

const flTailOpt={...flMatOpt,tail:true}; // the tail stays for the whole loop, so it never pops in
const flReg=(slug,sec,cue,K,opt={})=>register(slug,sec,cue,(t)=>flDraw(flAt(K,t),opt));

register('hiit_intervals',6,'Keep the body in one straight line. Drive one knee toward the chest, then switch quickly.',(t)=>flDraw(flClimb(t),flMatOpt));
register('mobility_flow',8,'Round the spine on the exhale, then lift and arch on the inhale. Keep the hands under the shoulders.',(t)=>flCat(flAt(flMobK,t)));
flReg('yoga_flow',8,'Move from downward dog to plank, then lower to a low cobra and back. One breath for each change.',flYogaK,flTailOpt);
flReg('slow_flow_yoga',9,'Rest in child\u2019s pose, then lift to tabletop with the arms long. Move slowly and breathe with each change.',flSlowK,flTailOpt);
flReg('hip_opening_yoga',8,'Sink the hips forward and down over the front knee, keeping the torso tall.',flHipK,flMatOpt);
flReg('vinyasa_flow',7,'Move through plank, chaturanga, upward dog and downward dog with the breath.',flVinK,flTailOpt);
flReg('power_yoga',7,'Rise from chair pose into a strong warrior. Step through with a lift and keep the arms clear of the face.',flPowerK,flMatOpt);
flReg('yin_yoga',9,'Fold slowly over the legs and stay still. Let each breath soften the stretch.',flYinK,flMatOpt);
flReg('restorative_yoga',9,'Rest on the bolsters with arms relaxed. Let the belly rise and fall slowly.',flResK,{pre:flBolster+flMat(40,520)});
flReg('pilates_flow',7,'Lift the head and shoulders, draw one knee in and reach the other leg long. Keep the middle still.',flPilK,flMatOpt);
flReg('active_recovery_flow',8,'March gently in place and reach each arm up in turn. Keep the pace easy enough to breathe through the nose.',flActK);
register('breathing_reset',8,'Sit tall with one hand on your chest and one on your belly. Breathe in so the ribs widen, then let them soften.',(t)=>flBreathFront(flAt(flBrK,t)));
register('swimming',4,'Stay long and level in the water. Pull one arm past the hip while the other comes over the water.',(t)=>flSwim(t));
register('dance_cardio',7,'Step wide to one side and back with the arms swinging. Land softly with the knees bent.',(t)=>flDance(flAt(flDanceP,t)));
}
