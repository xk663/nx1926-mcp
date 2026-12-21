"""Native datum references, driven rectangle and oblique extrusion on NX 1926."""
import asyncio
import math
from acceptance import Trial,session
from p0 import step
from p1 import sample


async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        pt=[13,7,9];normal=[0,-.6,.8]
        plane=step('create_datum_plane',ref='mount',origin=pt,normal=normal)
        axis=step('create_datum_axis',ref='shaft',origin=pt,direction=normal)
        rectangle=step('create_rectangle_sketch',ref='outline',origin=pt,x_axis=[1,0,0],y_axis=[0,.8,.6],
                       width=20,height=10,width_expression='panel_w',height_expression='panel_h')
        bad=step('create_datum_axis',ref='wrong',origin=pt,direction=[0,0,0])
        assert (await c('batch',atomic=True,ops=[plane,bad],failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        assert not (await c('list_datum_planes'))['entities']
        plan=await c('preview_workflow',steps=[plane,axis])
        done=await c('execute_workflow',workflow_id=plan['workflow_id'])
        assert {'datum_plane','axis'}<={d['kind'] for d in done['created']}
        for q,key in [('list_datum_planes','normal'),('list_axes','direction')]:
            item,=(await c(q))['entities']
            assert math.dist(item['world_point'],pt)<1e-6 and math.dist(item[key],normal)<1e-6
        solid=step('create_extrude',ref='blank',sketch='outline',height=5)
        assert (await c('preview_operation',ops=[rectangle,solid]))['rollback']=='succeeded'
        await c(rectangle['op'],**rectangle['params'])
        await c(solid['op'],**solid['params']);await t.volume(1000)
        await c('set_expression',name='panel_w',value=30);await t.volume(1500)
        name=t.prefix+'_governed.prt';await c('save_as',filename=name)
        refs=[(await c(q))['entities'][0]['ref'] for q in ('list_datum_planes','list_axes')]
        await c('reopen_part',filename=name)
        for ref in refs:assert (await c('resolve_entity',ref=ref))['match']=='signature'
        await c('set_expression',name='panel_h',value=12);await t.volume(1800)
        sk=(await c('get_feature',ref='outline'))['sketch']
        assert sk['degrees_of_freedom']==0 and sk['status']=='WellConstrained'
        assert {d['expression']['name'] for d in sk['dimensions'] if d['state']=='Driving'}=={'panel_w','panel_h'}
        await c('collect_model_evidence');await c('screenshot',filename=t.prefix+'_governed.png',view='iso')
        print('PASS oblique datums and driven rectangle')
        await c('new_part',filename=t.prefix+'_oblique.prt')
        spec=sample(holes=[dict(kind='bolt_circle',ref='stud',x='b',y='y',diameter='d',pitch_diameter='x',count='n',start_angle='zero')])
        spec.update(datum_plane='local_XY',coordinate_system=dict(origin=['x','y','x'],x_axis=['pitch','zero','zero'],y_axis=['zero','cos','sin']))
        for k,v in [('cos',.8),('sin',.6)]:spec['dimensions'][k]=dict(value=v,source='explicit',evidence='安装坐标',confidence=1)
        preview=await c('preview_model_plan',spec=spec)
        actual=await c('apply_model_plan',spec=spec,preview_id=preview['preview_id'])
        assert actual['comparison']['matches'] and len(actual['model']['holes'])==4
        await t.volume(120000-4*math.pi*9*20)
        issue=await c('create_oriented_hole',ref='bad',target='stock',entry=[21,42,54],direction=[0,.6,-.8],depth=20,diameter=6,expression='bad_d',failure='GEOMETRY_INVALID')
        assert issue['rollback']=='succeeded'
        await c('save_as',filename=t.prefix+'_tilted.prt');await c('reopen_part',filename=t.prefix+'_tilted.prt')
        assert (await c('compare_model_to_spec',spec=spec))['matches']
        limits=dict(min_edge_mm=16,min_web_mm=8,max_depth_diameter=3.4)
        through=await c('check_manufacturability',**limits)
        assert not through['findings'] and len(through['samples'])==4
        assert all(abs(h['depth_mm']-20)<1e-6 and abs(h['plate_mm']-20)<1e-6 for h in through['samples'])
        assert sorted(round(h['min_outer_web_mm'],6) for h in through['samples'])==[17,17,27,27]
        await c('set_expression',name='stud_1_d',value=8)
        assert not (await c('compare_model_to_spec',spec=spec))['matches']
        changed=await c('check_manufacturability',**limits)
        assert len(changed['findings'])==2 and all(f['threshold_source']=='user.min_web_mm' and
            abs(f['measured']-(math.sqrt(200)-7))<1e-6 for f in changed['findings'])
        assert abs(next(s for s in changed['samples'] if s['legacy_ref']=='stud_1')['depth_diameter']-2.5)<1e-6
        print('PASS local plane plate, bolt circle, preview, readback and changed diameter')
        await c('new_part',filename=t.prefix+'_angled.prt')
        spec['holes']=[dict(kind='blind',ref='blind',x='x',y='y',diameter='d',depth='depth',tip_angle='tip'),
                       dict(kind='counterbore',ref='bore',x='b',y='y',diameter='d',recess_diameter='head',recess_depth='cb'),
                       dict(kind='countersink',ref='sink',x='c',y='y',diameter='d',recess_diameter='head',included_angle='angle')]
        preview=await c('preview_model_plan',spec=spec)
        actual=await c('apply_model_plan',spec=spec,preview_id=preview['preview_id'])
        assert actual['comparison']['matches']
        holes=(await c('list_holes'))['entities']
        assert len(holes)==3 and all(math.dist(h['direction'],[0,.6,-.8])<1e-6 for h in holes)
        for h,expected in zip(holes,preview['plan']['expected']['holes'],strict=True):
            profile=h['geometric_size']['profile']
            assert h['legacy_ref']==expected['ref'] and all(abs(profile[k]-v)<1e-6 for k,v in expected['profile'].items())
        await t.volume(120000-math.pi*(9*(48+1/math.tan(math.radians(59)))+27*3+36))
        bad=dict(ref='fail',target='stock',entry=[40,26,42],direction=[0,.6,-.8],thickness=20,diameter=6,expression='fail_d',drill=dict(kind='blind',depth=19,tip_angle=118))
        await c('create_oriented_drilled_hole',**(bad|dict(arbitrary=True)),failure='BAD_REQUEST')
        err=await c('create_oriented_drilled_hole',**bad,failure='GEOMETRY_INVALID')
        assert err['rollback']=='succeeded' and 'tip clearance' in err['message']
        name=t.prefix+'_angled_done.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
        assert (await c('compare_model_to_spec',spec=spec))['matches']
        cp=(await c('collect_model_evidence'))['checkpoint']
        result=await c('check_manufacturability',min_edge_mm=15,min_web_mm=19,min_bottom_mm=11,max_depth_diameter=3)
        assert sorted(f['threshold_source'] for f in result['findings'])==['user.max_depth_diameter','user.min_bottom_mm','user.min_edge_mm','user.min_web_mm']
        samples={h['legacy_ref']:h for h in result['samples']}
        for ref,depth,edge,rim in [('blind',8,17,6),('bore',20,24,12),('sink',17,14,12)]:
            h=samples[ref]
            assert math.dist(h['direction'],[0,.6,-.8])<1e-6 and abs(h['plate_mm']-20)<1e-6
            assert math.dist([h['depth_mm'],h['min_outer_web_mm'],h['rim_diameter_mm']],[depth,edge,rim])<1e-6
        assert abs(samples['blind']['bottom_web_mm']-(12-3/math.tan(math.radians(59))))<.001
        assert not (await c('check_manufacturability',min_edge_mm=14,min_web_mm=18,min_bottom_mm=10,max_depth_diameter=20/6))['findings']
        above=await c('check_manufacturability',min_edge_mm=14.00001,min_web_mm=18,max_depth_diameter=20/6)
        assert len(above['findings'])==1 and above['findings'][0]['threshold_source']=='user.min_edge_mm'
        assert cp==(await c('collect_model_evidence'))['checkpoint']
        print('PASS tilted blind, counterbore, countersink, tip breakthrough rollback, reopen')

        for key,features,volume in [
            ('box',dict(shell_wall='cb'),120000-94*54*17),
            ('mill',dict(pockets=[dict(ref='pocket',x='x',y='x',length='x',width='head',depth='cb')],
                         steps=[dict(ref='shelf',x='zero',y='zero',length='head',width='w',depth='n')],
                         ribs=[dict(ref='rib',x='b',y='zero',length='x',width='n',depth='depth')]),120000-20*12*3-12*60*4+20*4*8)]:
            await c('new_part',filename=t.prefix+'_'+key+'.prt')
            spec2=dict(spec,holes=[],**features)
            preview=await c('preview_model_plan',spec=spec2)
            assert preview['rollback']=='succeeded' and not (await c('list_bodies'))['bodies']
            data=await c('apply_model_plan',spec=spec2,preview_id=preview['preview_id'])
            assert data['comparison']['matches']
            await t.volume(volume)
            name=t.prefix+'_'+key+'_done.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
            assert (await c('compare_model_to_spec',spec=spec2))['matches']
            await c('check_manufacturability',**limits,failure='API_UNVERIFIED')
            if key=='mill':
                await c('set_expression',name='rib_width',value=5);await t.volume(volume+20*8)
                assert not (await c('compare_model_to_spec',spec=spec2))['matches']
            print('PASS tilted',key,volume,flush=True)

        def tilt(part):
            for k,v in [('a1',.8),('a2',.6),('b1',-.48),('b2',.64)]:
                part['dimensions'][k]=dict(value=v,source='explicit',confidence=1,evidence='local axes')
            part.update(datum_plane='local_XY',coordinate_system=dict(origin=['x','y','x'],x_axis=['a1','a2','zero'],y_axis=['b1','b2','a2']))
            return part

        for key,features in [
            ('draft',dict(draft_angle='small')),
            ('box_edge',dict(shell_wall='cb',chamfers=[dict(ref='corner',edge='max_min',size='small')])),
            ('mill_edges',dict(pockets=[dict(ref='well',x='x',y='x',length='x',width='head',depth='cb')],
                               steps=[dict(ref='ledge',x='c',y='zero',length='x',width='w',depth='n')],
                               ribs=[dict(ref='rib',x='b',y='zero',length='x',width='n',depth='depth')],
                               chamfers=[dict(ref='cut',edge='min_min',size='small')],
                               fillets=[dict(ref='blend',edge='min_max',size='n')])),
            ('thread',dict(holes=[dict(kind='through',ref='tap',x='b',y='y',diameter='tap')],
                           threads=[dict(ref='thread',hole='tap',designation='M6 x 1.0',pitch='pitch',depth='depth')])),
            ('endcut',dict(steps=[dict(ref='ledge',x='c',y='zero',length='x',width='w',depth='n')])),
            ('edges',dict(chamfers=[dict(ref='cut',edge='min_min',size='small')],
                          fillets=[dict(ref='blend',edge='max_max',size='n')]))]:
            await c('new_part',filename=t.prefix+'_'+key+'.prt')
            angled=tilt(sample(**features))
            if key=='box_edge':
                bad=dict(angled,shell_wall='small')
                await c('preview_model_plan',spec=bad,failure='API_UNVERIFIED')
                assert not (await c('list_bodies'))['bodies']
            if key=='mill_edges':
                bad=dict(angled,fillets=[dict(ref='blend',edge='max_max',size='n')])
                await c('preview_model_plan',spec=bad,failure='API_UNVERIFIED')
                assert not (await c('list_bodies'))['bodies']
            preview=await c('preview_model_plan',spec=angled)
            assert preview['rollback']=='succeeded' and not (await c('list_bodies'))['bodies']
            actual=await c('apply_model_plan',spec=angled,preview_id=preview['preview_id'])
            assert actual['comparison']['matches']
            name=t.prefix+'_'+key+'_done.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
            assert (await c('compare_model_to_spec',spec=angled))['matches']
            if key=='draft':
                body,=(await c('query_geometry',kind='body'))['entities']
                walls=await c('check_planar_walls',ref=body['ref'],pull_direction=[.36,-.48,.8],min_draft_deg=2,tool_radius_mm=3)
                assert len(walls['walls'])==4 and not walls['findings'] and all(abs(w['draft_deg']-2)<1e-6 for w in walls['walls'])
            if key=='endcut':assert abs((await c('bbox'))['max'][0]-105.76)<1e-5
            if key=='box_edge':await t.volume(120000-94*54*17-40)
            if key=='mill_edges':
                volume=120000-20*12*3-20*60*4+20*4*8-40-320*(1-math.pi/4)
                await t.volume(volume)
                assert abs((await c('bbox'))['max'][0]-105.76)<1e-5
                await c('set_expression',name='rib_width',value=5);await t.volume(volume+160)
                assert not (await c('compare_model_to_spec',spec=angled))['matches']
                await c('set_expression',name='rib_width',value=4)
                assert (await c('compare_model_to_spec',spec=angled))['matches']
            if key=='thread':
                thread=(await c('get_feature',ref='thread'))['thread']
                assert thread['attached'] and thread['depth_mm']==8
            print('PASS compound rotation',key,await c('bbox'),flush=True)

        for key,part in [('shaft',sample('shaft')),('flange',sample('flange',holes=[dict(kind='bolt_circle',ref='bolt',x='zero',y='zero',pitch_diameter='w',diameter='d',count='n',start_angle='zero')])),
                         ('slot',sample(slots=[dict(ref='slot',x='b',y='y',length='y',width='depth',depth='h')]))]:
            await c('new_part',filename=t.prefix+'_'+key+'.prt')
            tilt(part)
            preview=await c('preview_model_plan',spec=part)
            assert preview['rollback']=='succeeded' and not (await c('list_bodies'))['bodies']
            applied=await c('apply_model_plan',spec=part,preview_id=preview['preview_id'])
            assert applied['comparison']['matches']
            name=t.prefix+'_'+key+'_done.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
            assert (await c('compare_model_to_spec',spec=part))['matches']
            if key=='flange':
                check=await c('check_manufacturability',min_edge_mm=18,min_web_mm=37,max_depth_diameter=4)
                assert len(check['samples'])==4 and all(abs(h['min_outer_web_mm']-17)<1e-6 and
                    abs(h['plate_mm']-20)<1e-6 and math.dist(h['direction'],[-.36,.48,-.8])<1e-6 for h in check['samples'])
                assert len(check['findings'])==8
                assert all(abs(f['measured']-(17 if f['threshold_source']=='user.min_edge_mm' else math.sqrt(1800)-6))<1e-6 for f in check['findings'])
            elif key=='slot':await c('check_manufacturability',**limits,failure='API_UNVERIFIED')
            print('PASS rotated',key,await c('mass_props'),flush=True)
        bad=dict(ref='bad_axis',origin=[0,0,0],direction=[0,2,0],diameter=8,height=20)
        assert (await c('create_oriented_cylinder',**bad,failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        await c('create_oriented_cylinder',**(bad|dict(direction=[1,0])),failure='BAD_REQUEST')
        await c('new_part',filename=t.prefix+'_round.prt')
        await c('create_oriented_cylinder',ref='hub',origin=pt,direction=normal,diameter=30,height=20)
        await t.volume(math.pi*225*20)
        await c('create_oriented_drilled_hole',ref='pilot',target='hub',entry=[13,-5,25],direction=[0,.6,-.8],
                thickness=20,diameter=6,expression='pilot_d',drill=dict(kind='blind',depth=8,tip_angle=118))
        hole,=(await c('list_holes'))['entities']
        assert math.dist(hole['world_point'],[13,-5,25])<1e-6
        expected=math.pi*(225*20-9*(8+1/math.tan(math.radians(59))))
        await t.volume(expected)
        name=t.prefix+'_hub.prt';await c('save_as',filename=name)
        saved,=(await c('list_holes'))['entities']
        await c('reopen_part',filename=name)
        measured=(await c('resolve_entity',ref=saved['ref']))['entity']['geometric_size']['profile']
        assert math.dist([measured['depth_mm'],measured['tip_angle_deg']],[8,118])<1e-6
        await t.volume(expected)
        print('PASS direct oriented cylinder and blind hole, volume, reopen and profile',t.log)


if __name__=='__main__':asyncio.run(run())
