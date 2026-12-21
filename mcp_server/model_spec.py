"""Compile measured dimensions into a bounded edit batch. No image or formula evaluation."""
import hashlib
import json
import math
import uuid
from collections import Counter
from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field, ValidationError, model_validator

if __package__:
    from .nx_client import UNCERTAIN, TIMEOUTS
    from .workflows import Journal, Stop, CHANGED
else:
    from nx_client import UNCERTAIN, TIMEOUTS
    from workflows import Journal, Stop, CHANGED

MODEL_TOOLS = ('validate_model_spec','create_model_plan','preview_model_plan','apply_model_plan','compare_model_to_spec')
Label = Annotated[str,Field(min_length=1,max_length=128,pattern=r'\S')]
Key = Annotated[str,Field(pattern=r'^[A-Za-z][A-Za-z0-9_]{0,27}$')]
Size = Annotated[float,Field(strict=True,ge=.1,le=10000)]
Coordinate = Annotated[float,Field(strict=True,ge=-100000,le=100000)]


class Strict(BaseModel):
    model_config=ConfigDict(extra='forbid',allow_inf_nan=False)


class Blind(Strict):
    kind: Literal['blind']
    depth: Size
    tip_angle: Annotated[float,Field(strict=True,ge=30,le=180)]


class Counterbore(Strict):
    kind: Literal['counterbore']
    recess_diameter: Size
    recess_depth: Size


class Countersink(Strict):
    kind: Literal['countersink']
    recess_diameter: Size
    included_angle: Annotated[float,Field(strict=True,ge=30,le=170)]


Drill=Annotated[Blind|Counterbore|Countersink,Field(discriminator='kind')]


class Dimension(Strict):
    source: Literal['explicit','derived','assumed','unknown']
    evidence: Label = Field(description='尺寸所在图号/视图、推导依据或用户给定值')
    confidence: Annotated[float,Field(strict=True,ge=0,le=1)]
    value: Coordinate | None = None

    @model_validator(mode='after')
    def known(self):
        if (self.value is None)!=(self.source=='unknown'):
            raise ValueError('unknown 不得填写数值，其他来源必须有数值')
        return self


class View(Strict):
    direction: Literal['Top','Front','Right','Left','Bottom','Back','Isometric','Section','Detail']
    visible_contours: list[Label] = Field(min_length=1,max_length=32)


class Plate(Strict):
    kind: Literal['plate']
    length: Key
    width: Key
    height: Key


class RoundStock(Strict):
    kind: Literal['shaft','flange']
    diameter: Key
    height: Key


class Located(Strict):
    ref: Key
    x: Key
    y: Key


class Bore(Located):
    diameter: Key


class Through(Bore):
    kind: Literal['through']


class BlindSpec(Bore):
    kind: Literal['blind']
    depth: Key
    tip_angle: Key


class BoreSpec(Bore):
    kind: Literal['counterbore']
    recess_diameter: Key
    recess_depth: Key


class SinkSpec(Bore):
    kind: Literal['countersink']
    recess_diameter: Key
    included_angle: Key


class Ring(Bore):
    kind: Literal['bolt_circle']
    pitch_diameter: Key
    count: Key
    start_angle: Key


class Rectangle(Located):
    length: Key
    width: Key
    depth: Key


class Corner(Strict):
    ref: Key
    edge: Literal['min_min','max_min','min_max','max_max']
    size: Key


class Thread(Strict):
    ref: Key
    hole: Key
    designation: Literal['M6 x 1.0']
    pitch: Key
    depth: Key


Hole=Annotated[Through|BlindSpec|BoreSpec|SinkSpec|Ring,Field(discriminator='kind')]


class LocalFrame(Strict):
    """三个分量分别引用 dimensions，X 和 Y 为右手系正交单位轴，Z 为叉积。"""
    origin: tuple[Key,Key,Key]
    x_axis: tuple[Key,Key,Key]
    y_axis: tuple[Key,Key,Key]


class ReferenceModelSpec(Strict):
    """绝对 XY 或指定局部 XY 底面。局部系支持轴、法兰、矩形板、法向孔、腰形槽、矩形凹腔、台阶、筋、开口箱体和独立外角修饰。板件原点为底面最小角，轴/法兰原点为底面圆心。"""
    units: Literal['mm']
    scale: Annotated[float,Field(gt=0,le=1000)] | Literal['unknown']
    part_name: Label
    version: Label
    views: list[View] = Field(min_length=1,max_length=16)
    datum_plane: Literal['XY','local_XY']
    coordinate_system: Literal['absolute'] | LocalFrame
    dimensions: dict[Key,Dimension] = Field(min_length=1,max_length=192)
    stock: Annotated[Plate|RoundStock,Field(discriminator='kind')]
    holes: list[Hole] = Field(default_factory=list,max_length=31)
    slots: list[Rectangle] = Field(default_factory=list,max_length=4,description='沿 X，x、y 为中心，length 含两端圆弧')
    pockets: list[Rectangle] = Field(default_factory=list,max_length=10,description='x、y 为最小角')
    steps: list[Rectangle] = Field(default_factory=list,max_length=10)
    ribs: list[Rectangle] = Field(default_factory=list,max_length=10)
    fillets: list[Corner] = Field(default_factory=list,max_length=4)
    chamfers: list[Corner] = Field(default_factory=list,max_length=4)
    shell_wall: Key | None = None
    draft_angle: Key | None = None
    threads: list[Thread] = Field(default_factory=list,max_length=16)
    unknown_dimensions: list[Label] = Field(max_length=64)
    assumptions_to_confirm: list[Label] = Field(max_length=64)


def check(condition,reason):
    if not condition:
        raise Stop('SPEC_INVALID',reason,'检查尺寸引用、范围、特征间距和坐标基准')


def local_bounds(world,ex,ey,x,y,h,cuts,ribs,edges):
    # A world-axis extremum lies on a surviving prism corner or a tangent to a fillet.
    points=[]
    corner_boxes=[]
    for edge,(kind,r) in edges.items():
        u,v=x if edge.startswith('max') else 0,y if edge.endswith('max') else 0
        sx,sy=(1 if u else -1),(1 if v else -1)
        cx,cy=u-sx*r,v-sy*r
        # A cut or rib touching this box can split or extend the vertical edge.
        for a,b,l,w,_ in cuts+ribs:
            if not (a>max(u,cx) or a+l<min(u,cx) or b>max(v,cy) or b+w<min(v,cy)):
                raise Stop('API_UNVERIFIED','局部外角区域与矩形特征接触 '+edge,'检查外角尺寸、壁厚和矩形轮廓，需保留完整的竖直边')
        corner_boxes.append((u,v,r))
        xy=[(u,cy),(cx,v)]
        if kind=='fillets':
            for a,b in zip(ex,ey):
                n=math.hypot(a,b)
                for sign in (-1,1):
                    if n>0 and sign*a*sx>0 and sign*b*sy>0:
                        xy.append((cx+r*sign*a/n,cy+r*sign*b/n))
        points.extend(world(a,b,z) for a,b in xy for z in (0,h))
    xs=sorted({0,x,*(v for a,b,l,w,d in cuts for v in (a,a+l))})
    ys=sorted({0,y,*(v for a,b,l,w,d in cuts for v in (b,b+w))})
    for u,v in zip(xs,xs[1:]):
        for p,q in zip(ys,ys[1:]):
            depth=max((d for a,b,l,w,d in cuts if a<=(u+v)/2<=a+l and b<=(p+q)/2<=b+w),default=0)
            for i in (u,v):
                for j in (p,q):
                    # Grid lines from distant cuts may cross a corner box. Its full
                    # height and curved extrema have already been accounted for.
                    if any(abs(i-a)<r and abs(j-b)<r for a,b,r in corner_boxes):continue
                    points.extend(world(i,j,k) for k in (0,h-depth))
    for a,b,l,w,d in ribs:
        points.extend(world(i,j,h+d) for i in (a,a+l) for j in (b,b+w))
    return [min(axis) for axis in zip(*points)],[max(axis) for axis in zip(*points)]


def compile_plan(s,adapter):
    dims=s['dimensions']
    pending=[k for k,d in dims.items() if d['source'] in ('assumed','unknown') or d['confidence']==0]
    pending+=s['unknown_dimensions']+s['assumptions_to_confirm']
    if pending:
        problem=Stop('SPEC_UNCONFIRMED','存在未确认的尺寸或假设','取得明确尺寸依据后更新规格，保留来源')
        problem.detail['pending']=pending
        raise problem

    def value(key):
        check(key in dims,'缺少尺寸 '+key)
        return dims[key]['value']

    def length(key):
        n=value(key)
        check(.1<=n<=10000,'长度越界 '+key)
        return n

    ops=[]
    names=set()
    sequence=[]
    def add(op,ref,**params):
        check(ref.lower() not in names and len(ops)<32,'特征重名或超过 32 步 '+ref)
        names.add(ref.lower())
        ops.append(dict(op=op,params=dict(ref=ref,**params)))
        sequence.append(dict(ref=ref,op=op,parents=[params[k] for k in ('target','tool','sketch') if k in params],
                             expression=params.get('expression'),rollback='entire_batch'))

    stock=s['stock']
    h=length(stock['height'])
    plate=stock['kind']=='plate'
    frame=s['coordinate_system']
    local=frame!='absolute'
    check(local==(s['datum_plane']=='local_XY'),'局部基准和坐标系必须对应')
    if local:
        origin,ex,ey=([value(k) for k in frame[key]] for key in ('origin','x_axis','y_axis'))
        check(max(abs(math.hypot(*v)-1) for v in (ex,ey))<1e-10 and abs(sum(a*b for a,b in zip(ex,ey)))<1e-10,'局部坐标轴须正交归一')
        ez=[ex[i-2]*ey[i-1]-ex[i-1]*ey[i-2] for i in range(3)]
        def world(a,b,c):return [o+a*i+b*j+c*k for o,i,j,k in zip(origin,ex,ey,ez)]
    if local and not plate:
        r=length(stock['diameter'])/2
        end=world(0,0,h)
        radial=[r*math.hypot(i,j) for i,j in zip(ex,ey)]
        lo=[min(a,b)-d for a,b,d in zip(origin,end,radial)]
        hi=[max(a,b)+d for a,b,d in zip(origin,end,radial)]
        check(max(map(abs,lo+hi))<=100000,'局部圆柱超出世界坐标范围')
        volume=math.pi*r*r*h
        add('create_oriented_cylinder','stock',origin=origin,direction=ez,diameter=2*r,height=h)
    elif local:
        x,y=length(stock['length']),length(stock['width'])
        corners=[world(a,b,c) for a in (0,x) for b in (0,y) for c in (0,h)]
        lo,hi=[min(v) for v in zip(*corners)],[max(v) for v in zip(*corners)]
        check(max(map(abs,lo+hi))<=100000,'局部板超出世界坐标范围')
        volume=x*y*h
        add('create_rectangle_sketch','profile',origin=origin,x_axis=ex,y_axis=ey,width=x,height=y,
            width_expression='stock_length',height_expression='stock_width')
        sequence[-1]['expressions']=['stock_length','stock_width']
        add('create_extrude','stock',sketch='profile',height=h)
    elif plate:
        x,y=length(stock['length']),length(stock['width'])
        add('create_block','stock',origin=[0,0,0],size=[x,y,h])
        lo,hi,volume=[0,0,0],[x,y,h],x*y*h
    else:
        r=length(stock['diameter'])/2
        add('create_cylinder','stock',origin=[0,0,0],diameter=2*r,height=h)
        lo,hi,volume=[-r,-r,0],[r,r,h],math.pi*r*r*h

    expected_holes=[]
    if 'draft_angle' in s:
        check(plate and not any(s.get(k) for k in ('holes','slots','pockets','steps','ribs','fillets','chamfers','shell_wall')),'四侧拔模限独立矩形毛坯')
        angle=value(s['draft_angle'])
        check(.1<=angle<=30,'拔模角')
        delta=h*math.tan(math.radians(angle))
        check(2*delta<min(x,y),'拔模后顶面消失')
        add('create_plate_draft','draft',target='stock',angle=angle)
        if local:
            vertices=[world(a,b,0) for a in (0,x) for b in (0,y)]
            vertices+=[world(a,b,h) for a in (delta,x-delta) for b in (delta,y-delta)]
            lo,hi=[min(v) for v in zip(*vertices)],[max(v) for v in zip(*vertices)]
        volume-=h*(delta*(x+y)-4*delta**2/3)
    centers=[]
    for item in s['holes']:
        a,b=value(item['x']),value(item['y'])
        kind=item['kind']
        d=length(item['diameter'])
        rad=d/2
        reach=rad
        cut=h*math.pi*rad**2
        points=[(a,b)]
        if kind=='bolt_circle':
            n=value(item['count'])
            check(n==int(n) and 2<=n<=31,'安装孔数量')
            pitch=length(item['pitch_diameter'])/2
            start=math.radians(value(item['start_angle']))
            points=[(a+pitch*math.cos(start+i*math.tau/n),b+pitch*math.sin(start+i*math.tau/n)) for i in range(int(n))]
        elif kind=='blind':
            depth=length(item['depth'])
            angle=value(item['tip_angle'])
            check(30<=angle<=180,'钻尖角')
            tip=rad/math.tan(math.radians(angle/2))
            check(depth+tip<h,'盲孔穿透底面')
            cut=math.pi*rad**2*(depth+tip/3)
        elif kind in ('counterbore','countersink'):
            reach=length(item['recess_diameter'])/2
            check(reach>rad,'沉孔直径必须大于孔径')
            if kind=='counterbore':
                depth=length(item['recess_depth'])
                cut+=math.pi*depth*(reach**2-rad**2)
            else:
                angle=value(item['included_angle'])
                check(30<=angle<=170,'沉头角')
                depth=(reach-rad)/math.tan(math.radians(angle/2))
                cut+=math.pi*depth*(reach**2+reach*rad-2*rad**2)/3
            check(depth<h,'沉孔穿透底面')
        for i,(u,v) in enumerate(points):
            ref=item['ref']+(f'_{i+1}' if len(points)>1 else '')
            check((min(u,v,x-u,y-v)>reach if plate else math.hypot(u,v)+reach<r),'孔越出毛坯 '+ref)
            check(all(math.hypot(u-p,v-q)>reach+t for p,q,t in centers),'孔相交 '+ref)
            centers.append((u,v,reach))
            args=dict(target='stock',center=[u,v],diameter=d,expression=ref+'_d')
            simple=kind in ('through','bolt_circle')
            if local:
                direction=[-t for t in ez]
                del args['center']
                args.update(entry=world(u,v,h),direction=direction)
                args['depth' if simple else 'thickness']=h
            if simple:
                add('create_oriented_hole' if local else 'create_hole',ref,**args)
            else:
                drill={k:value(key) for k,key in item.items() if k not in ('ref','x','y','diameter','kind')}
                add('create_oriented_drilled_hole' if local else 'create_drilled_hole',ref,**args,drill=dict(kind=kind,**drill))
            expected_holes.append(dict(ref=ref,center=[u,v,h],diameter=d,kind='through' if kind=='bolt_circle' else kind))
            if not simple:
                profile={k+('_deg' if k.endswith('_angle') else '_mm'):v for k,v in drill.items()}
                if kind=='countersink':profile['recess_depth_mm']=depth
                expected_holes[-1]['profile']=profile
            if local:expected_holes[-1].update(center=world(u,v,h),direction=direction)
            volume-=cut

    target='stock'
    cuts,ribs,edges=[],[],{}
    def box_feature(ref,origin,size,mode):
        nonlocal target
        if local:
            p=world(*origin)
            check(max(map(abs,p))<=100000,'局部特征超出世界坐标范围')
            dims=[ref+'_length',ref+'_width']
            add('create_rectangle_sketch',ref+'_rect',origin=p,x_axis=ex,y_axis=ey,width=size[0],height=size[1],
                width_expression=dims[0],height_expression=dims[1])
            sequence[-1]['expressions']=dims
            add('create_extrude',ref+'_box',sketch=ref+'_rect',height=size[2])
        else:
            add('create_block',ref+'_box',origin=origin,size=size)
        add('boolean',ref,target=target,tool=ref+'_box',mode=mode)
        target=ref

    if not plate:
        # Only one end feature may change a round blank. Keep the existing hole-only path.
        groups=('steps','pockets','slots','ribs','fillets','chamfers')
        features=[group for group in groups for _ in s[group]]
        allowed=('pockets','slots') if stock['kind']=='flange' else ('ribs',)
        if 'shell_wall' in s or (features and (local or centers or s['threads'] or
                len(features)!=1 or features[0] not in allowed)):
            raise Stop('API_UNVERIFIED','未验证的圆柱毛坯特征组合','绝对 XY 下限法兰单矩形盲腔、单腰形通槽或轴端单矩形筋，不与孔或其他特征混用')
    if 'shell_wall' in s:
        wall=length(s['shell_wall'])
        check(2*wall<min(x,y) and wall<h and not centers,'开口箱体壁厚或孔干涉')
        box_feature('cavity',[wall,wall,wall],[x-2*wall,y-2*wall,h-wall],'subtract')
        if local:cuts.append((wall,wall,x-2*wall,y-2*wall,h-wall))
        volume-=(x-2*wall)*(y-2*wall)*(h-wall)
    for group in ('pockets','steps','ribs'):
        for item in s[group]:
            a,b=value(item['x']),value(item['y'])
            l,w,z=[length(item[k]) for k in ('length','width','depth')]
            if plate:
                check(0<=a<=x-l and 0<=b<=y-w,'矩形越界')
            else:
                check(math.hypot(max(abs(a),abs(a+l)),max(abs(b),abs(b+w)))<r,'矩形触及或超出圆周')
            if group=='ribs':
                box_feature(item['ref'],[a,b,h],[l,w,z],'unite')
                if local:
                    ribs.append((a,b,l,w,z))
                else:
                    hi[2]=max(hi[2],h+z)
                volume+=l*w*z
            else:
                check(z<h and (not plate or l<x or w<y),'凹腔或台阶深度及范围')
                box_feature(item['ref'],[a,b,h-z],[l,w,z],'subtract')
                cuts.append((a,b,l,w,z))
                volume-=l*w*z
    for item in s['slots']:
        a,b=value(item['x']),value(item['y'])
        l,w,z=[length(item[k]) for k in ('length','width','depth')]
        check(l-w>=.1 and z<=h,'腰形槽长宽或深度越界')
        if plate:
            check(min(a,x-a)>l/2 and min(b,y-b)>w/2,'腰形槽越界')
        else:
            # The farthest cap center plus its radius bounds the whole slot.
            check(math.hypot(abs(a)+(l-w)/2,b)+w/2<r,'腰形槽触及或超出圆周')
            if z<h:
                raise Stop('API_UNVERIFIED','法兰盲槽尚未验证','腰形通槽深度应等于法兰厚度')
        ref=item['ref']
        start=[a-(l-w)/2,b-w/2,h-z]
        if local:
            add('create_rectangle_sketch',ref+'_rect',origin=world(*start),x_axis=ex,y_axis=ey,width=l-w,height=w,
                width_expression=ref+'_web_l',height_expression=ref+'_web_w')
            sequence[-1]['expressions']=[ref+'_web_l',ref+'_web_w']
            add('create_extrude',ref+'_web',sketch=ref+'_rect',height=z)
        else:
            add('create_block',ref+'_web',origin=start,size=[l-w,w,z])
        tool=ref+'_web'
        for j,sign in enumerate((-1,1)):
            cap=ref+'_cap'+str(j)
            center=[a+sign*(l-w)/2,b,h-z]
            if local:
                add('create_oriented_cylinder',cap,origin=world(*center),direction=ez,diameter=w,height=z)
            else:
                add('create_cylinder',cap,origin=center,diameter=w,height=z)
            add('boolean',cap+'_sum',target=tool,tool=cap,mode='unite')
            tool=cap+'_sum'
        add('boolean',ref,target=target,tool=tool,mode='subtract')
        target=ref
        volume-=((l-w)*w+math.pi*w*w/4)*z
    corners=set()
    for group in ('fillets','chamfers'):
        for item in s[group]:
            edge=item['edge']
            d=length(item['size'])
            check(edge not in corners and d<min(x,y,h),'边重复或尺寸越界')
            corners.add(edge)
            point=[x if edge.startswith('max') else 0,y if edge.endswith('max') else 0,h/2]
            if local:
                edges[edge]=(group,d)
                point=world(*point)
            add('create_'+group[:-1],item['ref'],target=target,midpoint=point,size=d)
            target=item['ref']
            volume-=h*d*d*(1-math.pi/4 if group=='fillets' else .5)
    if local and (cuts or ribs or edges):
        lo,hi=local_bounds(world,ex,ey,x,y,h,cuts,ribs,edges)
        check(max(map(abs,lo+hi))<=100000,'局部特征超出世界坐标范围')
    threaded=set()
    for thread in s['threads']:
        ref=thread['hole']
        bore=next((i for i in expected_holes if i['ref']==ref),None)
        check(bore and bore['kind']=='through' and bore['diameter']==5 and ref not in threaded,'要求独立 Ø5 通孔')
        depth=length(thread['depth'])
        check(length(thread['pitch'])==1 and 1<=depth<=h,'M6 x 1.0 螺纹尺寸')
        threaded.add(ref)
        add('create_internal_thread',thread['ref'],target=ref,size=thread['designation'],depth=depth)
    check(volume>0,'净体积应为正')
    adapter.validate_json(json.dumps(ops),strict=True)
    brep=stock_topology(s,expected_holes,None if plate else 2*r)
    return dict(ops=ops,sequence=sequence,expected=dict(min=lo,max=hi,volume_mm3=volume,holes=expected_holes,brep=brep),
                brep_source='spec' if brep else 'preview_required',
                mass_source='NX preview, current part density',datum_plane=s['datum_plane'],coordinate_system=s['coordinate_system'],
                part_name=s['part_name'],version=s['version'],dimensions=dims,assumptions_to_confirm=[],
                limits='Independent cuts only. Bolt-circle holes use separate editable diameter expressions.')


def stock_topology(spec,holes,diameter):
    # Unsplit circular rims have no UF vertices. Boolean intersections require a preview.
    if any(spec.get(k) for k in ('pockets','slots','steps','ribs','fillets','chamfers','shell_wall')):
        return {}
    plate=diameter is None
    surfaces={'Planar':6 if plate else 2}
    pairs={'Planar/Planar':12} if plate else {}
    diameters=[] if plate else [diameter]

    def add(table,key,count=1):
        table[key]=table.get(key,0)+count

    if not plate:add(pairs,'Cylindrical/Planar',2)
    for hole in holes:
        kind=hole['kind']
        diameters.append(hole['diameter'])
        if kind=='counterbore':
            diameters.append(hole['profile']['recess_diameter_mm'])
            add(surfaces,'Planar')
            add(pairs,'Cylindrical/Planar',4)
        elif kind=='countersink':
            add(surfaces,'Conical')
            for key in ('Conical/Planar','Conical/Cylindrical','Cylindrical/Planar'):add(pairs,key)
        elif kind=='blind' and hole['profile']['tip_angle_deg']<180:
            add(surfaces,'Conical')
            add(pairs,'Conical/Cylindrical')
            add(pairs,'Cylindrical/Planar')
        else:
            if kind=='blind':add(surfaces,'Planar')
            add(pairs,'Cylindrical/Planar',2)
    if diameters:surfaces['Cylindrical']=len(diameters)
    return dict(face_count=sum(surfaces.values()),edge_count=sum(pairs.values()),vertex_count=8 if plate else 0,
                surface_types=surfaces,adjacency_types=pairs,cylinder_diameters_mm=sorted(diameters))


def compare(plan,live):
    expected=plan['expected']
    errors=[]
    def verify(key,actual,target,tol=0):
        if (abs(actual-target)>tol if tol and actual is not None else actual!=target):
            errors.append(dict(field=key,actual=actual,expected=target,tolerance=tol))

    measures=live['measures']
    verify('healthy',measures['healthy'],True)
    props=measures['mass_props'] or {}
    verify('solid_count',props.get('solid_count'),1)
    for key in ('volume_mm3','mass_kg'):
        if key in expected:
            verify(key,props.get(key),expected[key],max(.01 if key=='volume_mm3' else 1e-9,expected[key]*1e-7))
    for key in ('min','max'):
        actual=(measures['bbox'] or {}).get(key,[None]*3)
        for axis,target,v in zip('xyz',expected[key],actual,strict=True):
            verify(key+'_'+axis,v,target,.001)
    verify('active_refs',[f['ref'] for f in live['features'] if f['ref'] and not f['suppressed']],
           [f['ref'] for f in plan['sequence']])
    for op in plan['ops']:
        if op['op']=='create_rectangle_sketch':
            p=op['params']
            profile=next((f.get('sketch') for f in live['features'] if f['ref']==p['ref']),None) or {}
            verify(p['ref']+'.status',profile.get('status'),'WellConstrained')
            verify(p['ref']+'.dof',profile.get('degrees_of_freedom'),0)
            for field,target in [('origin',p['origin']),('axes',p['x_axis']+p['y_axis'])]:
                for i,v in enumerate(target):verify(p['ref']+'.'+field+str(i),profile.get(field,[None]*6)[i],v,1e-6)
        if op['op']=='create_internal_thread':
            p=op['params']
            thread=next((f.get('thread') for f in live['features'] if f['ref']==p['ref']),None) or {}
            for key,target in [('attached',True),('creation_size',p['size']),('hole',p['target']),('creation_hand','RightHand'),('kind','SYMBOLIC_THREAD')]:
                verify(p['ref']+'.'+key,thread.get(key),target)
            verify(p['ref']+'.depth',thread.get('depth_mm'),p['depth'],.001)
    holes={item['legacy_ref']:item for item in live['holes']}
    verify('hole_count',len(live['holes']),len(expected['holes']))
    for target in expected['holes']:
        ref=target['ref']
        item=holes.get(ref,{})
        size=item.get('geometric_size',{})
        verify(ref+'.kind',size.get('drill') or 'through',target['kind'])
        verify(ref+'.diameter',size.get('diameter_mm'),target['diameter'],.001)
        for field,value in target.get('profile',{}).items():
            verify(ref+'.'+field,(size.get('profile') or {}).get(field),value,.001)
        if 'direction' in target:
            for axis,v,w in zip('xyz',item.get('direction',[None]*3),target['direction'],strict=True):
                verify(ref+'.axis_'+axis,v,w,1e-6)
        for axis,v,w in zip('xyz',item.get('world_point',[None]*3),target['center'],strict=True):
            verify(ref+'.'+axis,v,w,.001)
    target=expected['brep']
    actual=measures.get('brep') or {}
    for key,goal in target.items():
        value=actual.get(key)
        if key=='face_bounds_mm' and value is not None and len(value)==len(goal):
            for i,(box,other) in enumerate(zip(value,goal)):
                for axis,a,b in zip(('min_x','min_y','min_z','max_x','max_y','max_z'),box,other,strict=True):
                    verify(f'brep.face_bounds_mm[{i}].{axis}',a,b,.001)
        elif key=='cylinder_diameters_mm' and value is not None and len(value)==len(goal):
            for i,(a,b) in enumerate(zip(value,goal)):verify(f'brep.cylinder_diameters_mm[{i}]',a,b,.001)
        else:verify('brep.'+key,value,goal)
    if not target:verify('brep.baseline',None,'matching NX preview')
    return dict(matches=not errors,differences=errors,expected=expected,actual=measures,checkpoint=live['checkpoint'],
                brep_source=plan['brep_source'],scope='B-Rep fingerprint, active AI_REF sequence, bounds, mass if previewed, volume, holes and update health')


class ModelPlans:
    def __init__(self,client,adapter):
        self.client=client
        self.adapter=adapter

    @staticmethod
    def full_brep(data):
        required={'face_count','edge_count','vertex_count','surface_types','adjacency_types','adjacency',
                  'face_types','face_bounds_mm','cylinder_diameters_mm'}
        invalid=Stop('BAD_RESPONSE','NX 未返回完整、有效的 B-Rep 指纹')
        if not isinstance(data,dict) or set(data)!=required:raise invalid
        kinds,pairs,boxes,diameters=(data[k] for k in ('face_types','adjacency','face_bounds_mm','cylinder_diameters_mm'))
        def finite(v):return type(v) in (float,int) and math.isfinite(v)
        if not (all(isinstance(v,list) for v in (kinds,pairs,boxes,diameters)) and
                all(type(data[k]) is int for k in ('face_count','edge_count','vertex_count')) and
                0<data['face_count']==len(kinds)==len(boxes)<=512 and 0<=data['vertex_count']<=2*len(pairs) and
                data['edge_count']==len(pairs)<=1024 and all(isinstance(k,str) for k in kinds) and
                dict(Counter(kinds))==data['surface_types'] and
                all(isinstance(p,list) and len(p)==2 and all(type(i) is int for i in p) and
                    0<=p[0]<=p[1]<len(kinds) for p in pairs) and
                dict(Counter(kinds[a]+'/'+kinds[b] for a,b in pairs))==data['adjacency_types'] and
                all(isinstance(b,list) and len(b)==6 and all(map(finite,b)) for b in boxes) and
                len(diameters)==kinds.count('Cylindrical') and all(finite(d) and d>0 for d in diameters)):
            raise invalid
        return data

    def bind_brep(self,plan,live):
        # The stock's original AI_REQUEST survives Save As and reopen. Only accept a locally
        # authenticated preview of the same edit sequence, never the body currently being tested.
        solids=[b for b in live['bodies'] if b['geometric_type']=='solid']
        if len(solids)!=1:return
        origin=solids[0].get('created_by_request') or ''
        if len(origin)!=32 or any(c not in '0123456789abcdef' for c in origin):return
        record=Journal(origin,self.client).get('brep')
        if record and record['ops']==plan['ops']:
            plan['expected']['brep']=self.full_brep(record['brep'])
            plan['brep_source']='nx_preview'

    async def call(self,name,args):
        rid=uuid.uuid4().hex
        committed=False
        work=args.get('work')
        missing=None

        async def rpc(op,params,write=False):
            response=await self.client.call(op,params,timeout=TIMEOUTS['write' if write else 'read'],request_id=rid if write else None)
            if not response['ok'] and response['error']['code'] in UNCERTAIN:
                recovery=response.get('recovery',{})
                if recovery.get('state')=='completed':
                    response=recovery['result']
            if not response['ok']:
                issue=Stop('BAD_RESPONSE','NX 请求失败')
                issue.detail.update(response['error'],request_id=response['id'])
                if 'recovery' in response:
                    issue.detail['recovery']=response['recovery']
                    if write:
                        check_live=await self.client.call('collect_model_evidence',dict(work=work),timeout=TIMEOUTS['read'])
                        issue.detail['model_checkpoint']=check_live.get('data',{}).get('checkpoint')
                raise issue
            return response['data']

        async def read_brep(live):
            props=live['measures']['mass_props'] or {}
            if props.get('solid_count')==1:
                data=await rpc('get_brep_fingerprint',dict(work=work,expected_checkpoint=live['checkpoint']))
                live['measures']['brep']=self.full_brep(data)

        def success(**data):
            return dict(id=rid,ok=True,data=data)

        try:
            plan=compile_plan(args['spec'],self.adapter)
            if name=='validate_model_spec':
                return success(valid=True,feature_count=len(plan['ops']),pending=[],nx_verified=False)
            if name=='create_model_plan':
                return success(**plan)
            caps=await rpc('nx_capabilities',{})
            if caps.get('model_verification')!=1:
                raise Stop('CAPABILITY_UNAVAILABLE','Bridge 不支持提交前检查','加载新版 NX Bridge')
            if caps.get('brep_verification')!=1:
                raise Stop('CAPABILITY_UNAVAILABLE','Bridge 不支持 B-Rep 指纹检查','加载新版 NX Bridge')
            if any('profile' in h for h in plan['expected']['holes']) and caps.get('drill_profile_verification')!=1:
                raise Stop('CAPABILITY_UNAVAILABLE','Bridge 不支持逐孔深度和角度校验','加载新版 NX Bridge')
            live=await rpc('collect_model_evidence',dict(work=work))
            if name=='compare_model_to_spec':
                self.bind_brep(plan,live)
                await read_brep(live)
                return success(**compare(plan,live))
            if caps['batch_session']:
                raise Stop('CAPABILITY_UNAVAILABLE','缺少截图所需的 NX 图形会话')
            if any(live[k] for k in ('features','bodies','components','sheets','expressions')):
                raise Stop('MODEL_NOT_EMPTY','工作部件已有模型、图纸、表达式或装配','使用 new_part 新建独立毫米件')
            checkpoint=live['checkpoint']
            fingerprint=hashlib.sha256(json.dumps([args['spec'],plan,checkpoint,live['session']],sort_keys=True,
                                                 ensure_ascii=False,allow_nan=False).encode()).hexdigest()
            params=dict(work=work,expected_checkpoint=checkpoint,ops=plan['ops'],expected_model=plan['expected'])
            if name=='preview_model_plan':
                result=await rpc('preview_operation',params,True)
                if result.get('rollback')!='succeeded' or result.get('committed') is not False:
                    raise Stop('BAD_RESPONSE','NX 未确认预演已撤回')
                after=await rpc('collect_model_evidence',dict(work=work))
                if after['checkpoint']!=checkpoint:
                    raise Stop(CHANGED,'预演后检查点改变，停止提交')
                mass=result['projected']['mass_props']['mass_kg']
                brep=self.full_brep(result['projected'].get('brep'))
                plan['expected'].update(mass_kg=mass,brep=brep)
                plan['brep_source']='nx_preview'
                token = rid + uuid.uuid4().hex
                Journal(rid,self.client).put('preview',dict(token=token,fingerprint=fingerprint,mass=mass,brep=brep))
                return success(preview_id=token,checkpoint=checkpoint,plan=plan,**result)
            token=args['preview_id']
            journal=Journal(token[:32],self.client)
            record=journal.get('preview')
            if not record or record['token']!=token or record['fingerprint']!=fingerprint:
                raise Stop(CHANGED,'预演记录、规格或部件已变化','重新核对零件并试算')
            brep=self.full_brep(record.get('brep'))
            plan['expected'].update(mass_kg=record['mass'],brep=brep)
            plan['brep_source']='nx_preview'
            # Claim once before transmission, including when the reply subsequently disappears.
            journal.put('apply',dict(request_id=rid,checkpoint=checkpoint))
            Journal(rid,self.client).put('brep',dict(ops=plan['ops'],brep=brep))
            result=await rpc('batch',dict(params,atomic=True),True)
            committed=True
            guard=dict(work=work,expected_checkpoint=result['checkpoint'])
            for op in ('get_model_tree','get_expressions','list_bodies','bbox','mass_props','check_update_status'):
                await rpc(op,guard)
            try:
                image=await rpc('screenshot',dict(guard,filename='model_'+rid+'.png',view='iso'))
            except Stop as exc:
                if exc.detail['code']!='OUTPUT_MISSING':raise
                missing=exc.detail['request_id']
                status=await rpc('sys.request_status',dict(request_id=missing))
                original=status.get('result') or {}
                if (status.get('state')!='completed' or original.get('id')!=missing or original.get('ok') is not False
                        or original.get('error',{}).get('code')!='OUTPUT_MISSING'):raise
                verified=await rpc('collect_model_evidence',guard)
                if (verified['session']!=live['session'] or verified['work']!=work or verified['checkpoint']!=result['checkpoint']):
                    raise Stop(CHANGED,'补图前部件或检查点发生变化')
                # A separate evidence file, never a replay of the batch or the original path.
                image=await rpc('screenshot',dict(guard,filename='model_'+uuid.uuid4().hex+'.png',view='iso'))
                image['recovered_from']=dict(code='OUTPUT_MISSING',request_id=missing)
            live=await rpc('collect_model_evidence',guard)
            await read_brep(live)
            comparison=compare(plan,live)
            return success(committed=True,transaction=result,screenshot=image,model=live,comparison=comparison)
        except FileExistsError:
            detail=dict(code='MODEL_PLAN_USED',message='预演 ID 已提交',hint='核实原请求状态与当前模型，禁止重放')
        except ValidationError as exc:
            detail=dict(code='SPEC_INVALID',message=exc.errors(include_input=False)[0]['msg'],hint='检查生成特征的数值和参数')
        except Stop as exc:
            detail=exc.detail
        except (OSError,KeyError,TypeError,ValueError,RecursionError):
            detail=dict(code='MODEL_EVIDENCE_ERROR',message='无法验证预演、回读或保存证据',hint='复核部件和原始请求，禁止重放')
        if committed:
            detail.update(committed=True,model_request_id=rid,hint='模型已提交，检查当前零件并单独补取证据，禁止再次提交')
            if missing:detail['missing_screenshot_request_id']=missing
        return dict(id=rid,ok=False,error=detail)
