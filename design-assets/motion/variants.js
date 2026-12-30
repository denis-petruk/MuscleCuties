// Side and three-quarter variations. Units in the shared Bloom body coordinate system.
;(()=>{
 // Rib-cage expansion only: supports, shoulders and head stay at their original coordinates.
 const fcBreath=(h,a,u,tail,pin=null)=>body(h,a,false,0,tail,pin).replace(/<path d="[^"]*" fill="#A93659" stroke="#351E25" stroke-width="3.4"[^>]*>/,shape=>'<g transform="scale('+(1+.033*u)+' 1)">'+shape+'</g>')
 const fcBase=(x,y,w)=>rect(x,y,w,13,5,metal)
 const fcBench=(x,y,w,floor)=>line([x+18,y+9],[x+10,floor-7],metal,12)+line([x+w-18,y+9],[x+w-10,floor-7],metal,12)+fcBase(x-1,floor-11,w+2)+rect(x,y,w,21,8,pad)
 const fcPost=(x,y,floor)=>rect(x-9,y,18,floor-y-4,5,metal)+fcBase(x-34,floor-11,68)
 const fcCable=(out,w)=>line(out,w,ink,4)
 const fcBand=(a,b)=>line(a,b,ink,7)+line(a,b,berry,4)
 const fcHandle=w=>line(add(w,-5,-10),add(w,5,10),metal,8)
 const fcSquatLeg=(h,f,far=false)=>leg(h,ik(h,f,94,92,1),f,0,far)
 const fcFrontLegs=h=>[-1,1].map(s=>leg(add(h,25*s,0),add(h,36*s,89),add(h,43*s,180),0,s<0)).join('')
 const fcFront=(h,a=0)=>body(h,a,true,-a*.7)+fcFrontLegs(h)
 const fcPair=(h,fn)=>[-1,1].map(s=>fn(s,add(shoulder(h),s*42,0))).join('')
 const fcArms=(h,w,f,style)=>[-1,1].map(s=>{
   const p=add(shoulder(h),s*12,0),hand=add(w,s*14,s*6)
   return f(s,p,hand)+arm(p,ik(p,hand,66,62,-1),hand,s===1)+style(hand)
 })
 register('calf_raise',4.6,'Keep both forefeet planted. Lift the heels together and lower under control.',(t,u)=>{
   const a=32*u
   const ankle=polar(polar([300,507],-40,a),-25,90+a), h=add(ankle,0,-184)
   const w=[368,222],s=shoulder(h)
   return fcPost(379,221,508)+rect(348,215,62,14,6,pad)+leg(add(h,14,-5),add(ankle,14,-97),add(ankle,14,-5),a,true)+arm(add(s,7,0),add(s,20,64),add(s,1,115),true)+body(h)+leg(h,add(ankle,0,-92),ankle,a)+arm(s,ik(s,w,67,62,-1),w)
 })
 register('incline_push_up',4.8,'Keep the hands on the bench and the body straight as the chest approaches the edge.',(t,u)=>{
   const a=-31+12*u
   const ankle=[89,413],h=polar(ankle,185,a),s=shoulder(h,a+90)
   const w=[358,361]
   const limb=(k,far)=>arm(add(s,k,0),ik(add(s,k,0),add(w,k,0),67,62,-1),add(w,k,0),far)
   return fcBench(328,374,149,460)+leg(add(h,8,-5),polar(add(ankle,8,-5),92,a),add(ankle,8,-5),77,true)+limb(21,true)+body(h,a+90,false,-6)+leg(h,polar(ankle,92,a),ankle,77)+limb(0,false)
 })
 register('incline_dumbbell_press',5,'Stay supported on the incline. Press both weights above the upper chest, then lower together.',(t,u)=>{
   const h=[291,343],s=shoulder(h,-52)
   const padTop=polar(h,206,218)
   const bench=fcBench(269,373,112,482)+line([123,465],[165,270],metal,15)+fcBase(94,471,84)+line(add(h,-15,26),add(padTop,-16,29),ink,28)+line(add(h,-15,26),add(padTop,-16,29),pad,22)
   const limb=(k,far)=>{const p=add(s,k,0),w=add(p,47-15*u,-28-91*u),el=ik(p,w,67,62,-1)
     return arm(p,el,w,far)+plate(w,20)}
   return bench+fcSquatLeg(add(h,11,-6),[414,452],true)+limb(61,true)+body(h,-52,false,3)+fcSquatLeg(h,[384,457])+limb(-6,false)
 })
 register('dumbbell_row',4.8,'Keep the bracing hand and knee planted. Draw the working elbow toward the hip.',(t,u)=>{
   const h=[239,281],s=shoulder(h,73),support=[390,365]
   const w=add(s,-17-44*u,101-68*u)
   // Narrow bench seen obliquely: the working bell hangs beyond the near edge.
   const bench=fcBench(117,378,302,485)
   return bench+leg(h,[245,357],[158,349],12,true)+arm(add(s,18,0),ik(add(s,18,0),support,64,61,1),support,true)+body(h,73,false,-5)+fcSquatLeg(add(h,-8,0),[204,460])+arm(s,ik(s,w,54,49,-1),w)+db(w,6)
 })
 register('single_arm_cable_row',5,'Brace the feet and keep the torso quiet. Pull one handle toward the lower ribs.',(t,u)=>{
   const h=[177,322],s=shoulder(h),out=[460,329],w=add(s,121-112*u,37+27*u)
   const st=fcPost(477,136,418)+rect(449,177,45,115,4,metal)+dot(out,16)+dot(out,5,light)+fcBench(113,354,125,418)+line([389,296],[349,405],metal,16)+fcBase(320,406,87)
   return st+leg(add(h,10,-6),[279,287],[356,336],-61,true)+arm(add(s,15,0),[212,270],[269,282],true)+body(h)+leg(h,[257,294],[344,345],-61)+fcCable(out,add(w,22,0))+line(add(w,0,-14),add(w,22,0),metal,4)+line(add(w,0,14),add(w,22,0),metal,4)+fcHandle(w)+arm(s,ik(s,w,67,62,-1),w)
 })
 register('assisted_pull_up',5.3,'Keep the knees on the moving pad. Pull toward the fixed handles and lower with control.',(t,u)=>{
   const h=[280,347-83*u], y=h[1]+108
   const frame=fcPost(90,82,516)+fcPost(470,82,516)+rect(87,74,386,15,5,metal)+line([99,110],[461,110],metal,11)+fcBase(82,506,396)+line([115,114],[115,506],'#9E7D8A',6)+rect(106,y-10,182,17,4,metal)+rect(105,y-30,20,50,4,metal)+rect(198,y-8,164,22,7,pad)
   // She kneels facing us: the shins run away behind the knees, only the shoes show past them.
   const kneel=k=>{const hip=add(h,24*k,0),knee=add(h,k*36,80),a=add(knee,0,-3);return leg(hip,knee,a,90,k<0).replace(shoe(a,90),'')}
   const shoes=group(shoe([0,0]),h[0]+50,y-37)+group('<g transform="scale(-1 1)">'+shoe([0,0])+'</g>',h[0]-50,y-37)
   return frame+shoes+body(h,0,true)+kneel(-1)+kneel(1)+fcPair(h,(k,p)=>{
     const w=[280+97*k,110]
     return line(add(w,-23,0),add(w,23,0),ink,14)+arm(p,ik(p,w,74,69,-k),w,k<0)
   })
 })
 register('overhead_press',5,'Keep the ribs stacked. Press a level bar above the shoulders and control the return.',(t,u)=>{
   const h=[280,309],y=206-154*(.5-.5*Math.cos(Math.PI*u))
   const clear=Math.sin(Math.PI*u)
   const chest=body(h,0,true,0,true,[0,-186-8*clear,0,true])+fcFrontLegs(h)
   return chest+line([91,y],[469,y],metal,7)+fcPair(h,(k,p)=>{
     const w=[280+81*k,y],e=ik(p,w,80,76,-k)
     return rect(280+166*k-11,y-34,22,68,5,metal)+rect(280+146*k-6,y-27,12,54,4,metal)+arm(p,e,w,k<0)
   })
 })
 register('lateral_raise',4.6,'Sweep the dumbbells out to shoulder height with a soft bend in the elbows.',(t,u)=>{
   const h=[280,296]
   return fcFront(h)+fcPair(h,(k,p)=>{
     const e=polar(p,65,90-k*(13+83*u)),w=polar(e,62,90-k*(6+76*u))
     return arm(p,e,w,k<0)+plate(polar(w,7,90-k*(6+76*u)),19)
   })
 })
 register('rear_delt_fly',4.8,'Hold a steady hip hinge and sweep both dumbbells out with softly bent elbows.',(t,u)=>{
   // Oblique view. The near shoulder is lower on the page. The pair
   // sweeps apart while the pelvis, chest and stance stay fixed.
   const h=[218,312],a=49,s=shoulder(h,a),v=(5+84*u)*Math.PI/180
   const leg0=fcSquatLeg(add(h,22,-5),[273,473],true)
   const leg1=fcSquatLeg(add(h,-12,0),[183,490])
   const fly=k=>{
     const p=add(s,k*31,-k*6)
     const e=add(p,k*(3+56*Math.sin(v)),62*Math.cos(v)+2)
     const w=add(e,k*(-10+66*Math.sin(v)),57*Math.cos(v)+9+7*k*u)
     return arm(p,e,w,k>0)+db(w,a-90)
   }
   return leg0+fly(1)+body(h,a,false,0,true,[0,-181,-21,true])+leg1+fly(-1)
 })
 function fcCurl(u,band){
   const h=[280,293],a=add(h,-43,205),b=add(h,43,205)
   return (band?fcBand(a,b):'')+fcFront(h)+fcPair(h,(k,p)=>{
     const e=add(p,k*15,65),v=(12+126*u)*Math.PI/180,w=add(e,k*(8+35*Math.sin(v)),62*Math.cos(v))
     return (band?fcBand(add(h,k*43,205),w)+fcHandle(w):'')+arm(p,e,w,k<0)+(band?'':db(w,k*5))
   })
 }
 register('biceps_curl',4.4,'Keep the elbows near the ribs and curl both dumbbells without swinging.',(t,u)=>fcCurl(u,false))
 register('triceps_pressdown',4.6,'Keep the elbows close to the sides. Extend the forearms and let the rope rise slowly.',(t,u)=>{
   const h=[226,298],s=shoulder(h,8),e=add(s,24,62),w=polar(e,63,-27+108*u),join=add(w,35,-54),out=[436,85]
   const rope=k=>{const hand=add(w,k*(11+10*u),k*6)
     return line(join,hand,metal,7)+dot(add(hand,-2,9),8,ink)+arm(add(s,k*10,0),add(e,k*10,0),hand,k>0)}
   return fcPost(464,77,504)+rect(429,59,48,18,5,metal)+dot(out,17)+dot(out,6,light)+fcCable(out,join)+dot(join,6)+fcSquatLeg(add(h,10,-3),[h[0]+21,h[1]+175],true)+rope(1)+body(h,8)+fcSquatLeg(add(h,-8,0),[h[0]-15,h[1]+181])+rope(-1)
 })
 register('copenhagen_side_plank',5.6,'Rest the top ankle on the bench and the elbow under the shoulder. Lower the hip a little, then lift it level.',(t,u)=>{
   const seat=line([505,392],[505,424],metal,13)+fcBase(440,418,92)+rect(424,376,104,17,7,pad)
   return sidePlankPose({ankle:[468,349],foot:0,elbow:[176,416],dip:7*u,rise:7.6,support:h=>{
     const hip=add(h,2,10),foot=[448,404]
     return leg(hip,ik(hip,foot,94,92,1),foot,-20,true)+seat
   }})
 })
 register('cable_woodchop',5,'Move the handle diagonally from high to low with a controlled turn through the torso.',(t,u)=>{
   const h=[303,298],a=-9+18*u,s=shoulder(h,a),out=[76,60],arc=Math.sin(Math.PI*u)
   const w=add(s,-90+158*u,-34+122*u+44*arc)
   // Both hands stay on one handle; the arms come toward the viewer while they cross the chest.
   const reach=k=>{const p=add(s,k*(28+12*arc),0),hand=add(w,k*8,k*5)
     return towardArm(p,add(mix(p,hand,.52),k*16*arc,-12*arc),hand,.7*arc,k<0)}
   const paw=k=>group(pawGrip([0,0],k<0?kcFar:fur),...add(w,k*8,k*5),0,1+.42*arc)
   return fcPost(57,46,500)+dot(out,16)+dot(out,6,light)+fcFront(h,a)+reach(1)+reach(-1)+fcCable(out,w)+fcHandle(w)+paw(1)+paw(-1)
 })
 register('plank',5.6,'Stay long from shoulders through heels. Keep the forearms and toes planted while breathing.',(t,u)=>{
   const f=[105,308],h=polar(f,185,-7),s=shoulder(h,83)
   return leg(add(h,7,-3),polar(add(f,7,-3),92,-7),add(f,7,-3),80,true)+arm(add(s,8,0),[403,346],[470,346],true)+fcBreath(h,83,u,true)+leg(h,polar(f,92,-7),f,80)+arm(s,[397,351],[459,351])
 })
 register('hanging_knee_raise',5,'Hang from the fixed bar. Lift bent knees without swinging and lower under control.',(t,u)=>{
   const h=[244,315],s=shoulder(h),bar=66
   const arms=k=>{const w=[h[0]+k*76,bar],p=add(s,k*(k<0?4:16),0);return arm(p,ik(p,w,77,73,-k),w,k>0)}
   const legs=k=>{const p=add(h,k*8,k*2),joint=polar(p,94,86-101*u)
     return leg(p,joint,polar(joint,92,93+13*u),14+8*u,k<0)}
   return fcPost(96,64,530)+fcPost(460,64,530)+line([99,bar],[460,bar],metal,12)+arms(1)+legs(-1)+body(h)+legs(1)+arms(-1)
 })
 register('reverse_crunch',4.8,'Keep the shoulders down. Curl the pelvis toward the ribs with the knees bent, then gently uncurl.',(t,u)=>{
   const s=[209,318],a=-90-14*u,h=polar(s,111,-14*u)
   const limb=k=>{const p=add(h,k*6,-k*4),joint=polar(p,94,-91-31*u)
     return leg(p,joint,polar(joint,92,-31*u),-62-25*u,k<0)}
   return limb(-1)+arm(s,[270,353],[331,353],true)+body(h,a,false,0,false).replace(group(catHead(false),6,-186,0),'')+group(catHead(false),134,312,-90)+limb(1)+arm(add(s,0,9),[267,365],[328,365])
 })
 function fcMount(press,u){
   const h=[press?277:219,296],anchor=[press?78:484,press?185:206]
   const w=add(shoulder(h),press?36+89*u:125-90*u,press?16*(1-u):15+53*u)
   const arms=fcArms(h,w,(k,p,hand)=>fcBand(add(anchor,0,5*k),hand),fcHandle)
   return fcPost(anchor[0],123,500)+rect(anchor[0]-16,anchor[1]-21,32,42,5,metal)+dot(anchor,10,light)+fcSquatLeg(add(h,10,-3),[h[0]+21+(press?32:3),h[1]+175],true)+arms[1]+body(h)+fcSquatLeg(add(h,-8,0),[h[0]-15-(press?32:3),h[1]+181])+arms[0]
 }
 register('resistance_band_row',4.6,'Face the secure mid-height anchor. Draw the elbows back past the ribs and release slowly.',(t,u)=>fcMount(false,u))
 register('resistance_band_chest_press',4.6,'Keep the anchor behind the chest and the stance staggered. Press forward without leaning.',(t,u)=>fcMount(true,u))
 register('resistance_band_biceps_curl',4.6,'Pin the band under both shoes and curl the ends with the elbows close to the sides.',(t,u)=>fcCurl(u,true))
})()
