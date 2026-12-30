// Catalog 31–50. All positions in the same 560-unit drawing space as the mascot.
// Arm that points toward the viewer: z 0..1 grows the forearm and paw as they come closer.
function towardArm(p,e,w,z,far=false){
  const c=far?kcFar:fur,mid=12.5+3*z;
  return kcBuild([kcSeg(p,e,17,mid,3,3),kcSeg(e,w,mid,9+5*z,3,3.5)],c,9.6)+group(pawGrip([0,0],c),w[0],w[1],0,1+.6*z)
}
{
const beam=(a,b,c=metal,w=12)=>line(a,b,ink,w+5)+line(a,b,c,w);
const wire=(a,b)=>line(a,b,ink,5)+line(a,b,metal,2);
const axle=(p,r=11)=>dot(p,r,metal)+dot(p,r*.38,light,ink,2);
const grip=(p,q)=>beam(p,q,shorts,9);
const rail=(x,y,floor,dx=34)=>rect(x-10,y,20,floor-y,4)+rect(x-dx,floor-10,dx*2,14,6);
function tower(x,y,floor,side=-1){
  const base=x-side*14;
  return rail(base,Math.min(y-8,floor-138),floor,33)+
    rect(base-18,floor-124,36,99,5,shorts)+
    Array.from({length:6},(_,n)=>rect(base-16,floor-120+15*n,32,13,2,metal,ink,2)).join('')+
    beam([base,y],[x,y])+axle([x,y],15)
}
const padBeam=(p,q,w=27)=>beam(p,q,pad,w);
function bench(h,floor,recline=0){
  const q=add(h,-38,2),b=polar(q,192,-90+recline);
  return beam([h[0],h[1]+33],[h[0],floor])+rect(h[0]-85,floor-10,182,14,5)+
    beam([h[0]-64,floor-6],mix(q,b,.42))+padBeam(q,b)+rect(h[0]-41,h[1]+24,117,25,9,pad)
}
function sideLeg(h,far,seated=false){
  const start=add(h,far?8:0,far?-5:0);
  const foot=add(h,seated?(far?126:90):(far?40:-21),seated?(far?91:96):(far?173:178));
  return leg(start,ik(start,foot,94,92,1),foot,0,far)
}
function frontLeg(h,s,seated){
  const root=add(h,s*25,0),ankle=add(h,s*(seated?79:50),seated?119:182);
  // Foreshortened seated thighs lead toward the viewer.
  return leg(root,add(h,s*(seated?76:41),seated?29:92),ankle,0,s<0)
}
const signs=[-1,1],both=draw=>signs.map(draw).join('');
function seat(h){
  return rect(h[0]-64,h[1]-168,128,200,20,pad)+rect(h[0]-10,h[1]+34,20,109,4)+
    rect(h[0]-70,h[1]+135,140,12,4)+rect(h[0]-84,h[1]+19,168,22,8,pad)
}
function front(h,arms,seated=false){
  return body(h,0,true)+both(s=>frontLeg(h,s,seated))+both(s=>arms(s,add(h,42*s,-111)))
}
const fit=(svg,scale)=>group(svg,280*(1-scale),280*(1-scale),0,scale);
register('pull_up',5,'Keep your grip fixed. Draw the elbows down and lower under control.',(t,u)=>{
  const h=[280,342-128*u],a=shoulder(h),bar=104;
  let svg=both(s=>rail(280+s*195,43,534)+beam([280+s*195,bar],[280+s*68,bar]))+beam([85,46],[475,46]);
  svg+=body(h,0,true)+both(s=>{
    const hip=add(h,s*24,0),k=add(hip,s*13,87),foot=add(k,-s*17,76);
    return leg(hip,k,foot,14,s<0)
  });
  return fit(svg+both(s=>{
    const p=add(a,s*42,0),w=[280+s*95,bar];
    return grip(add(w,-21,0),add(w,21,0))+arm(p,ik(p,w,74,69,-s),w,s<0)
  }),.82)
});
register('lat_pulldown',5,'Keep the thighs under the pad. Lead with the elbows and return slowly.',(t,u)=>{
  // Side projection places the entire connected bar ahead of the face.
  const h=[194,359],a=shoulder(h,-8),anchor=[291,49],bar=[292-35*u*u,145+108*u];
  const near=add(bar,-25,10),far=add(bar,25,-10);
  const back=add(a,40,-27);
  const support=rail(446,41,483)+beam([446,45],anchor)+axle(anchor,14)+
    beam([188,394],[188,483])+beam([128,483],[446,483])+rect(135,384,127,22,9,pad);
  return support+sideLeg(h,true,true)+arm(back,ik(back,far,67,62,-1),far,true)+
    body(h,-8,false,7)+sideLeg(h,false,true)+padBeam([238,325],[282,325],23)+
    wire(anchor,bar)+beam(add(bar,-44,17),add(bar,44,-17),metal,10)+
    arm(a,ik(a,near,67,62,-1),near)
});
register('chest_supported_row',5,'Keep the sternum on the sloped pad and pull the elbows behind the ribs.',(t,u)=>{
  const h=[212,326],angle=53,a=shoulder(h,angle);
  const support=beam([113,530],[410,530])+beam([329,530],[329,294])+beam([249,365],[326,500])+padBeam([245,361],[364,272],23);
  function limb(far){
    const p=add(a,far?12:-5,far?-8:7);
    const w=add(p,far?23-32*u:-16-41*u,123-83*u);
    return arm(p,ik(p,w,67,62,-1),w,far)+db(w,far?12:0)
  }
  return sideLeg(h,true)+limb(true)+support+body(h,angle,false,-12)+sideLeg(h,false)+limb(false)
});
register('seated_cable_row',5,'Keep both feet braced. Pull to the low ribs without rocking back.',(t,u)=>{
  const h=[185,341],p=[468,302],w=[306-76*u,272+18*u];
  const feet=far=>leg(add(h,far?8:0,0),add(h,87,far?-31:-17),add(h,far?182:169,far?-5:10),-55,far);
  function limb(far){
    const a=add(shoulder(h),far?8:0,far?-5:0),b=add(w,far?7:-2,far?-10:6);
    return arm(a,ik(a,b,67,62,-1),b,far)
  }
  return beam([117,443],[500,443])+tower(p[0],p[1],443)+beam([188,443],[188,369])+rect(125,367,134,24,8,pad)+
    beam([363,408],[402,293],metal,19)+feet(true)+limb(true)+body(h)+feet(false)+
    wire(p,add(w,22,0))+grip(add(w,6,-11),add(w,23,0))+grip(add(w,23,0),add(w,-1,9))+limb(false)
});
register('single_arm_db_row',5,'Brace one hand and knee on the bench. Draw the working elbow toward the hip.',(t,u)=>{
  const h=[209,267],a=shoulder(h,74),k=[209,361],w=add(a,-23-49*u,114-78*u);
  return rect(92,376,349,26,9,pad)+beam([128,402],[127,470])+beam([402,402],[402,470])+
    leg(h,k,[118,356],90,true)+arm(add(a,11,8),[350,302],[370,365],true)+body(h,74,false,-9)+
    leg(h,[233,362],[178,442],0)+arm(a,ik(a,w,67,62,-1),w)+db(w)
});
register('straight_arm_pulldown',5,'Hold the hinge and a soft elbow. Sweep the bar toward the thighs.',(t,u)=>{
  const h=[218,321],p=[468,69],a=shoulder(h,16),v=-23+107*u;
  function points(far){
    const start=add(a,far?9:-3,far?-5:5),e=polar(start,67,v+6);
    return [start,e,polar(e,62,v-7)]
  }
  const f=points(true),n=points(false),q=mix(f[2],n[2],.5);
  return tower(...p,524)+sideLeg(h,true)+wire(p,q)+arm(...f,true)+body(h,16,false,-9)+sideLeg(h,false)+
    grip(add(q,-21,14),add(q,21,-14))+arm(...n)
});
register('face_pull',5,'Reach forward first, then pull the rope ends apart beside your face with the elbows high.',(t,u)=>{
  // Side view: she faces the pulley, so the load pulls straight ahead. The rope passes below the mouth.
  const h=[190,321],a=shoulder(h,-3),p=[486,150],hub=[410-124*u,171+6*u];
  function limb(far){
    const from=add(a,far?10:-3,far?-5:3);
    const w=mix(add(from,121,-32),add(from,-12,-43),u),e=mix(add(from,64,-10),add(from,-56,-6),u);
    e[1]-=10*Math.sin(Math.PI*u);
    return beam(hub,w,shorts,6)+dot(add(w,-4,8),8,shorts)+arm(from,e,w,far)
  }
  return tower(...p,524)+sideLeg(h,true)+wire(p,hub)+limb(true)+body(h,-3)+sideLeg(h,false)+limb(false)+dot(hub,6)
});
for(const machine of [false,true]){
  register(machine?'machine_shoulder_press':'db_shoulder_press',5,'Stay against the backrest and press both handles up. Lower them evenly.',(t,u)=>{
    const h=[280,359];
    let frame=seat(h);
    if(machine)frame+=both(s=>rail(280+s*221,108,503)+beam([280+s*221,108],[280+s*215,175]));
    let arms=front(h,(s,a)=>{
      const pivot=[280+s*215,175],w=machine?[pivot[0]-s*122*Math.cos(.33-.86*u),175+122*Math.sin(.33-.86*u)]:[280+s*(114-14*u),213-107*u];
      const e=ik(a,w,80,76,-s);
      return (machine?beam(pivot,w)+axle(pivot)+grip(add(w,-15,0),add(w,15,0)):'')+arm(a,e,w,s<0)+(machine?'':db(w))
    },true);
    return frame+arms
  })
}
register('incline_db_press',5,'Keep the back against the incline. Press both weights above the upper chest.',(t,u)=>{
  const h=[305,374],a=shoulder(h,-46);
  const limb=far=>{
    const p=add(a,far?30:-5,far?-7:7),w=add(p,(far?88:66)-(far?44:22)*u,-16-100*u);
    return arm(p,ik(p,w,67,62,-1),w,far)+plate(w,20)
  };
  return bench(h,495,-46)+sideLeg(h,true,true)+body(h,-46,false,7)+sideLeg(h,false,true)+limb(true)+limb(false)
});
register('machine_chest_press',5,'Keep the shoulder blades against the pad and press the handles forward together.',(t,u)=>{
  const h=[215,369],a=shoulder(h);
  // One rigid bent lever: over the head, down in front of the face, back to the handle.
  function lever(far){
    const root=[205+(far?16:0),62-(far?12:0)],turn=-18*u;
    const at=(x,y)=>polar(root,Math.hypot(x,y),Math.atan2(y,x)/rad+turn);
    const over=at(128,40),front=at(124,168),w=at(70,220);
    const start=add(a,far?12:-4,far?-7:3);
    return beam(root,over)+beam(front,w)+beam(over,front)+axle(root)+grip(add(w,0,-19),add(w,0,19))+
      arm(start,ik(start,w,67,62,-1),w,far)+pawGrip(w,far?kcFar:fur)
  }
  return rail(95,62,490)+beam([95,62],[221,62])+bench(h,490)+sideLeg(h,true,true)+lever(true)+body(h)+sideLeg(h,false,true)+lever(false)
});
register('push_up',4.5,'Move shoulders and hips together. Lower the chest between planted hands, then press up.',(t,u)=>{
  const theta=74+14*u,ankle=[81,331],h=polar(ankle,186,theta-90),a=shoulder(h,theta);
  function limbs(far){
    const dx=far?9:0,dy=far?-8:0;
    const shoulderPoint=add(a,dx,dy),hand=[365+dx,369+dy];
    return leg(add(h,dx,dy),add(mix(h,ankle,.5),dx,dy),add(ankle,dx,dy),65,far)+
      arm(shoulderPoint,ik(shoulderPoint,hand,67,62,-1),hand,far)
  }
  return limbs(true)+body(h,theta,false,-11-17*u)+limbs(false)
});
for(const cable of [false,true]){
  register(cable?'cable_lateral_raise':'db_lateral_raise',4.5,'Keep the torso quiet. Lead with the elbow to shoulder height and lower slowly.',(t,u)=>{
    const h=[cable?310:280,313],anchor=[93,469];
    let svg=cable?tower(...anchor,521,1):'';
    const limbs=both(s=>{
      const a=add(h,s*42,-111);
      if(cable && s<0)return arm(a,add(a,-30,57),add(a,1,108),true);
      const theta=75-80*u;
      const e=polar(a,67,s===1?theta:180-theta),w=polar(e,62,s===1?theta+9:171-theta);
      // Neutral grip: the handle points at the viewer, so the weight is seen end-on.
      const weight=cable?'':plate(polar(w,7,s===1?theta+9:171-theta),19);
      const d=add(w,-24,15);
      return (cable?line(anchor,d,light,6)+wire(anchor,d)+grip(add(w,-5,-9),d)+grip(add(w,5,9),d):'')+
        arm(a,e,w,s<0)+weight
    });
    return svg+body(h,0,true)+both(s=>frontLeg(h,s,false))+limbs
  })
}
register('reverse_pec_deck',5,'Keep the chest on the pad. Open both arms at shoulder height with soft elbows.',(t,u)=>{
  const h=[280,365];
  // The vertical grip is rigidly attached to a rotating horizontal boom.
  // Project the depth direction to 35% of its length in this elevated view.
  const machine=beam([73,52],[487,52])+both(s=>rail(280+s*207,51,510))+
    rect(214,388,132,24,7,pad)+beam([280,411],[280,508])+beam([176,508],[384,508]);
  const chest=beam([280,508],[280,345])+rect(248,267,64,85,15,pad);
  return machine+body(h,0,true)+both(s=>frontLeg(h,s,true))+chest+both(s=>{
    const a=add(h,s*42,-111),pivot=[a[0],52],phi=(18+68*u)*Math.PI/180;
    const reach=122*Math.sin(phi),depth=122*.35*Math.cos(phi);
    const high=add(pivot,s*reach,depth),w=add(a,s*reach,depth);
    const elbow=add(a,64*s*Math.sin(phi+.21),9+22*Math.cos(phi+.21));
    return beam(pivot,high)+axle(pivot)+beam(high,w)+axle(high,8)+
      grip(add(w,0,-19),add(w,0,19))+arm(a,elbow,w,s<0)
  })
});
for(const cable of [false,true]){
  register(cable?'cable_curl':'incline_db_curl',4.5,'Keep the upper arms still. Bend at the elbows and lower under control.',(t,u)=>{
    const h=cable?[223,315]:[311,365],angle=cable?0:-27,a=shoulder(h,angle);
    const anchor=[458,481];
    const points=far=>{
      const origin=add(a,far?21:-11,far?-13:6),e=polar(origin,67,cable?83:94);
      const w=polar(e,62,(cable?65:72)-(cable?122:132)*u);
      return [origin,e,w]
    };
    const f=points(true),n=points(false),mid=mix(f[2],n[2],.5);
    return (cable?tower(...anchor,518)+wire(anchor,mid):bench(h,486,angle))+
      sideLeg(h,true,!cable)+arm(...f,true)+body(h,angle,false,cable?0:8)+sideLeg(h,false,!cable)+
      (cable?grip(add(mid,-19,12),add(mid,19,-12)):db(f[2],-7))+
      arm(...n)+(cable?'':db(n[2],8))
  })
}
register('overhead_cable_extension',5,'Keep the upper arms raised and steady. Extend at the elbows, then bend slowly.',(t,u)=>{
  const anchor=[91,475],h=[302,326],a=shoulder(h,13);
  function points(far){
    const p=add(a,far?-8:7,far?-6:4),e=polar(p,67,-107),w=polar(e,62,147+105*u);
    return [p,e,w]
  }
  const f=points(true),n=points(false),joint=add(mix(f[2],n[2],.5),-28,29);
  return tower(...anchor,529,1)+wire(anchor,joint)+sideLeg(h,true)+beam(joint,f[2],shorts,7)+arm(...f,true)+
    body(h,13,false,-6)+sideLeg(h,false)+beam(joint,n[2],shorts,7)+arm(...n)
});
register('rope_pushdown',4.5,'Pin the elbows by the ribs and press down. Separate the rope ends near the thighs.',(t,u)=>{
  const h=[215,318],a=shoulder(h,9),anchor=[434,69];
  function points(far){
    const p=add(a,far?12:-4,far?-4:0),e=polar(p,67,79);
    const w=polar(e,62,-17+(far?74:112)*u);
    return [p,e,w]
  }
  const f=points(true),n=points(false),hub=add(mix(f[2],n[2],.5),23,-36);
  return tower(...anchor,522)+wire(anchor,hub)+sideLeg(h,true)+beam(hub,f[2],shorts,7)+arm(...f,true)+
    body(h,9,false,-5)+sideLeg(h,false)+beam(hub,n[2],shorts,7)+dot(hub,6)+
    arm(...n)+both(s=>dot(add(s<0?f[2]:n[2],-4,12),8,shorts))
});
register('dead_bug',7,'Keep the back supported. Extend opposite arm and leg, return to center, then switch.',(t,u)=>{
  const h=[285,353],a=shoulder(h,-90);
  function pair(far){
    const armPhase=far?t*2:t*2-1;
    const reach=armPhase>=0&&armPhase<=1?wave(armPhase):0,extend=armPhase<0||armPhase>1?wave(armPhase):0;
    const root=add(h,far?20:-10,far?-15:5),k=polar(root,94,(far?-72:-98)+(far?60:90)*extend),ankle=polar(k,92,4-4*extend);
    const p=add(a,far?17:-8,far?-14:6),e=polar(p,67,-89-37*reach),w=polar(e,62,-86-46*reach);
    // A deeper tone keeps the far leg apart from the near one.
    const limb=leg(root,k,ankle,-78,far);
    return arm(p,e,w,far)+(far?limb.replaceAll(kcFar,'#D79FA8'):limb)
  }
  return pair(true)+body(h,-90,false,5,false)+pair(false)+group(catHead(false),99,347,-85)
});
}
