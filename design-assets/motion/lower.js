// A1–A3. Segment positions are solved continuously in the same plane as the equipment.
{
 const joint=(p,q)=>ik(p,q,94,92,1), bent=(p,q,s=-1)=>ik(p,q,67,62,s);
 const shaft=(p,q,w=12,c=metal)=>line(p,q,ink,w+5)+line(p,q,c,w);
 const roller=(p,r=17)=>dot(p,r,pad)+dot(p,6,metal);
 const bench=(x,y,w,h)=>shaft([x+18,y],[x+10,y+h])+shaft([x+w-18,y],[x+w-10,y+h])+shaft([x+3,y+h],[x+w-3,y+h])+rect(x,y-8,w,19,8,pad);
 const tower=(x,y,h)=>rect(x-13,y-h,26,h,6,metal)+rect(x-33,y-9,66,15,5,metal)+dot([x,y-24],18,metal)+dot([x,y-24],6,ink);
 const pair=(h,k,a,shoe=0,offset=22)=>leg(add(h,offset,-4),add(k,offset,-4),add(a,offset,-4),shoe,true);
 const cueArm=(s,far=false)=>arm(s,add(s,20,60),add(s,60,14),far);
 const chest=(s)=>arm(s,add(s,50,40),add(s,2,-1));
 // Bar across the upper back, behind the neck: disc first, then the arm with the paw closed on the bar.
 const loaded=(h,a)=>{const s=shoulder(h,a),bar=polar(polar(h,122,a-90),34,a+180);return plate(bar,33)+arm(s,bent(s,bar,1),bar)+pawGrip(bar)};
 const registerLower=(slug,cue,render,seconds=5)=>register(slug,seconds,cue,render);

 function thrust(kind,u){
   const floor=kind===3, machine=kind===1,split=kind===2;
   const s=floor?[173,415]:[184,346], a=floor?-91-27*u:-49-41*u;
   const h=polar(s,111,a+90),foot=floor?[372,452]:[387,442],k=joint(h,foot);
   const far=split?[432,442]:add(foot,24,-5);
   let bg=floor?'':bench(67,378,139,81);
   const load=add(h,-1,-20);
   if(machine)bg+=shaft([159,460],[451,460])+shaft([228,462],[228,372],18)+shaft([228,372],load,14)+dot([228,372],13,metal)+rect(350,463,126,15,6,metal);
   const freeK=polar(h,94,-122-16*u),freeF=polar(freeK,92,8-10*u);
   let im=bg+(floor?leg(h,freeK,freeF,-72-10*u,true):leg(h,joint(h,far),far,split?-13:0,true));
   const rad=-a*Math.PI/180,dx=108-h[0],dy=415-h[1];
   const pin=floor?[dx*Math.cos(rad)-dy*Math.sin(rad),dy*Math.cos(rad)+dx*Math.sin(rad),-82-a,false]:null;
   im+=body(h,a,false,26,false,pin)+leg(h,k,foot);
   if(floor)return im+arm(s,[225,451],[285,455]);
   if(machine)im+=rect(load[0]-36,load[1]-15,76,32,12,pad);
   im+=arm(s,bent(s,load,1),load);
   if(kind===0) im+=plate(load,39);
   if(split)im+=db(load);
   return im;
 }
 registerLower('barbell_hip_thrust','Keep the upper back against the bench. Push through the feet and finish with ribs stacked over the pelvis.',(t,u)=>thrust(0,u));
 registerLower('machine_hip_thrust','Press into the hip pad, then lower with control while keeping both feet planted.',(t,u)=>thrust(1,u));
 registerLower('b_stance_hip_thrust','Keep the forward heel light. Drive through the nearer foot, keeping the hips level.',(t,u)=>thrust(2,u));
 registerLower('single_leg_glute_bridge','Hold the raised leg steady and extend the planted hip without arching the back.',(t,u)=>thrust(3,u));

 function hinge(kind,u){
   const single=kind==='single',cable=kind==='cable',deficit=kind==='deficit';
   const foot=[cable?309:single?277:257,deficit?466:497],k=polar(foot,92,-79+(single?1:6)*u);
   const a=(single?82:kind==='good'?60:72)*u;
   const h=polar(k,94,-104-(single?22:36)*u),s=shoulder(h,a);
   const rk=polar(h,94,93+a),rf=polar(rk,92,95+a);
   let bg=deficit?rect(197,491,134,33,5,metal):cable?tower(59,518,190):'';
   const wrist=cable?polar(s,125,78+a*.93):[foot[0]+44,s[1]+Math.sqrt(127**2-(s[0]-foot[0]-44)**2)];
   const elbow=mix(s,wrist,.52);
   if(cable)bg+=line([59,494],wrist,ink,4);
   let im=bg+(single?leg(h,rk,rf,a,true):pair(h,k,foot));
   if(kind==='db'||single){const w=add(wrist,30,-5);im+=arm(s,mix(s,w,.5),w,true)+db(w)}
   if(cable)im+=arm(s,elbow,wrist,true);
   im+=body(h,a,false,-a*.36)+leg(h,k,foot);
   if(kind==='good')return im+loaded(h,a);
   if(cable)return im+arm(s,elbow,wrist)+line(wrist,add(wrist,-9,16),ink,7)+dot(add(wrist,-9,16),7,metal);
   return im+arm(s,elbow,wrist)+(single||kind==='db'?db(wrist):plate(wrist,40));
 }
 for(const [slug,kind,cue] of [
   ['cable_pull_through','cable','Face away from the low pulley. Let the rope pass between the thighs as the hips travel back.'],
   ['romanian_deadlift','bar','Keep the bar close. Push the hips back, then drive the hips forward with a neutral spine.'],
   ['deficit_rdl','deficit','Stand securely on the platform. Hinge until the hamstrings limit the range.'],
   ['dumbbell_rdl','db','Keep both weights close to the thighs and let the hips move back.'],
   ['single_leg_rdl','single','Keep a soft supporting knee. Reach the other heel back as the torso tips forward.'],
   ['good_morning','good','Rest the bar across the upper back. Hinge at the hips while keeping the spine long.']
 ])registerLower(slug,cue,(t,u)=>hinge(kind,u));

 registerLower('45_degree_back_extension','Brace the ankles, keep the hip crease free of the pad and hinge back to a straight body line.',(t,u)=>{
   const h=[250,266],k=polar(h,94,135),f=polar(k,92,135),a=45+63*u,s=shoulder(h,a);
   return shaft([65,448],[348,448])+shaft([100,444],[262,322],21)+shaft([250,334],[318,446])+group(rect(-46,-12,92,25,11,pad),243,334,-45)+pair(h,k,f,44,12)+body(h,a,false,-4)+leg(h,k,f,44)+roller(add(f,-13,-7))+arm(s,polar(s,65,a+51),polar(s,7,a-28))
 });
 registerLower('kneeling_cable_kickback','Keep the shoulders over the hands. Press the cuffed heel back with a bent knee and a still pelvis.',(t,u)=>{
   const h=[238,319],s=shoulder(h,86),k=polar(h,94,101+61*u),f=polar(k,92,200-2*u);
   const wrist=[353,418],pulley=[494,412];
   // The cable runs low from the pulley, under the torso, behind arms and legs.
   return tower(494,436,260)+line(pulley,f,ink,6)+line(pulley,f,'#9E7D8A',2.4)+leg(h,[244,413],[158,378],78,true)+arm(s,[381,360],[395,418],true)+body(h,86,false,-43)+leg(h,k,f,92-14*u)+arm(s,bent(s,wrist),wrist)+group(rect(-9,-16,18,32,6,metal),f[0],f[1],20)+dot(f,4,light)
 });
 registerLower('seated_leg_curl','Keep the thighs under the restraint. Draw the heel under the seat and return without lifting the hips.',(t,u)=>{
   const h=[218,308],k=[312,308],f=polar(k,92,6+102*u),s=shoulder(h,-5),p=mix(k,f,.83);
   return bench(145,343,144,119)+rect(166,179,23,154,8,pad)+shaft([209,461],[354,461])+shaft([343,462],k)+shaft(k,p,18)+pair(h,k,f,-78+96*u,12)+body(h,-5,false,4,false)+leg(h,k,f,-78+96*u)+rect(247,266,63,22,11,pad)+roller(p)+dot(k,9,metal)+arm(s,[168,258],[204,309])+line([183,309],[217,309],metal,7)
 });
 registerLower('lying_leg_curl','Keep the hips down on the pad. Curl the heels toward the glutes, then extend slowly.',(t,u)=>{
   const h=[263,300],k=[169,307],f=polar(k,92,185+101*u),p=mix(k,f,.84),s=shoulder(h,90);
   const contact=polar(p,15,275+101*u);
   return bench(172,334,234,117)+shaft([184,346],k)+pair(h,k,f,87+101*u,10)+body(h,90,false,-22,false)+leg(h,k,f,87+101*u)+shaft(k,contact,8)+roller(contact)+dot(k,11,metal)+dot(k,4,light)+shaft([390,385],[380,345])+arm(s,[331,350],[389,383])
 });
 registerLower('nordic_curl','Secure both ankles. Keep the knees, hips and shoulders aligned as you resist the forward lean.',(t,u)=>{
   const k=[173,412],f=[81,412],a=66*u,h=polar(k,94,a-90),s=shoulder(h,a),down=ease(a,34,57);
   const guard=polar(s,55,a*.8-11),floor=[378,421];
   const hand=(dx,far)=>{let w=mix(guard,add(floor,dx,0),down);const d=Math.hypot(w[0]-s[0],w[1]-s[1]);w=mix(s,w,Math.min(1,127/d));return arm(s,bent(s,w),w,far)};
   return rect(36,434,478,14,6,pad)+shaft([56,432],[56,385])+pair(h,k,f,83,9)+hand(16,true)+body(h,a,false,-a*.25)+leg(h,k,f,83)+roller([80,397],20)+hand(0)
 });
 function squat(goblet,u){
    const f=[277,496],k=polar(f,92,-80+26*u),h=polar(k,94,-106-69*u),a=4+(goblet?16:28)*u,s=shoulder(h,a);
    const grip=add(s,57,10);
    return pair(h,k,f)+body(h,a,false,-a*.9)+leg(h,k,f)+(goblet?arm(s,bent(s,grip,-1),grip)+db(grip,90):loaded(h,a))
 }
 registerLower('back_squat','Brace under the bar. Sit down between the feet while keeping both heels in contact.',(t,u)=>squat(false,u));
 registerLower('goblet_squat','Hold the weight close to the chest. Track the knees over the toes as you sit down.',(t,u)=>squat(true,u));
 registerLower('hack_squat','Stay against the carriage. Lower along the rails and drive through the entire footplate.',(t,u)=>{
    const h=add([261,298],56*u,97*u),a=-30,s=shoulder(h,a),f=[389,425],k=joint(h,f);
    const padCenter=add(h,-56,-28);
    return shaft([46,496],[491,496],19)+shaft([77,142],[281,496],21)+shaft([57,150],[257,496],7)+shaft([76,495],[104,202])+shaft([340,487],[467,414],20)+shaft([466,412],[485,491])+group(rect(-17,-107,34,202,12,pad),padCenter[0],padCenter[1],-30)+plate(add(h,-104,-44),38)+pair(h,k,f,-30,10)+body(h,a,false,20,false)+leg(h,k,f,-30)+shaft(add(s,-38,-14),add(s,38,1),22,pad)+arm(s,add(s,48,41),add(s,32,-12))+dot(add(s,32,-12),9,metal)
 });
 registerLower('leg_press','Keep the pelvis against the seat. Bend both knees and push the sled away without snapping them straight.',(t,u)=>{
    const h=[247,385],a=-43,s=shoulder(h,a),f=add([387,270],-62*u,51*u),k=joint(h,f);
    const plateCenter=add(f,35,-3);
    return shaft([56,477],[489,477],19)+shaft([209,472],[500,233],15)+shaft([427,474],[477,255])+group(rect(-15,-94,30,190,8,metal),plateCenter[0],plateCenter[1],-39)+plate(add(plateCenter,52,45),36)+shaft([241,413],[96,258],29,pad)+bench(178,420,119,50)+pair(h,k,f,-129,10)+body(h,a,false,25,false)+leg(h,k,f,-129)+arm(s,bent(s,add(h,-26,27)),add(h,-26,27))+shaft(add(h,-44,31),add(h,-9,28),8)
 });
 function split(kind,t,u){
    const elevated=kind==='bench', reverse=kind==='reverse';
    const step=reverse?ease(t,0,.23)-ease(t,.77,1):1;
    const depth=reverse?ease(t,.17,.5)-ease(t,.5,.83):u;
    const f=[344,489],back=add([291,489],-(elevated?174:140)*step,-(elevated?84:23)*step-(reverse?36*Math.sin(Math.PI*step):0));
    const h=elevated?[262-22*depth,338+82*depth]:[313-55*step+13*depth,309+29*step+67*depth];
    const s=shoulder(h,5+(elevated?11:7)*depth),w=add(h,6,-24);
    return (elevated?bench(73,467,79,46):'')+leg(h,joint(h,back),back,68*step,true)+body(h,5+(elevated?11:7)*depth,false,-5-(elevated?4*depth:0))+leg(h,joint(h,f),f)+arm(s,bent(s,w),w)
 }
 registerLower('bulgarian_split_squat','Keep the rear foot supported. Lower the back knee and push through the front foot.',(t,u)=>split('bench',t,u));
 registerLower('reverse_lunge','Take a controlled step back, lower the back knee and return to the planted front leg.',(t,u)=>split('reverse',t,u));
 registerLower('step_up','Plant the whole lead foot. Stand through the lead leg, then lower the trailing foot softly.',(t,u)=>{
    const f=[318,414],h=[226+68*u,329-98*u],a=18-16*u,s=shoulder(h,a),back=[164+114*u,492-78*u-38*Math.sin(Math.PI*u)];
    const k=joint(h,f);
    return group(bench(247,447,170,70)+leg(h,joint(h,back),back,16*Math.sin(Math.PI*u),true)+cueArm(s,true)+body(h,a,false,-a)+leg(h,k,f)+arm(s,polar(s,67,131-79*u),polar(polar(s,67,131-79*u),62,38-101*u)),22,38,0,.91)
 });
 registerLower('walking_lunge','Step through with the trailing leg. Alternate sides and keep the front heel down through each descent.',(t,u)=>{
    const phase=2*t,index=Math.floor(phase),v=phase-index;
    const rise=ease(v,.32,.72),reach=ease(v,.65,1),drop=ease(v,0,.32);
    const h=[268,353+54*drop-95*rise+41*reach],s=shoulder(h,7);
    const travel=16*drop+53*rise+91*reach;
    const lead=[337-travel,490-24*ease(v,.73,1)];
    const swing=ease(v,.55,1);
    const rear=[177-travel+320*swing,466+24*swing-52*Math.sin(Math.PI*swing)];
    const alt=index%2===0,ang1=66*ease(v,.73,1),ang2=66*(1-swing);
    function gaitLeg(leadSide,far){
       const f=leadSide?lead:rear;
       return leg(h,joint(h,f),f,leadSide?ang1:ang2,far)
    }
    const armSwing=Math.cos(2*Math.PI*(t-.14));
    function swingArm(q,far){
       const e=polar(s,67,100+48*q),w=polar(e,62,30+80*q);
       return arm(s,e,w,far)
    }
    return gaitLeg(!alt,true)+swingArm(-armSwing,true)+body(h,7,false,-6)+gaitLeg(alt,false)+swingArm(armSwing,false)
 },6);
}
