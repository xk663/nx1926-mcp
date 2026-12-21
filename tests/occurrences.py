"""Occurrence-only assembly geometry with repeated prototype."""
import asyncio,math
from pathlib import Path
from acceptance import session,Trial,BLOCK

async def instance_holes(t):
    c=t.call
    file=lambda name:t.prefix+'_'+name+'.prt'
    await c('new_part',filename=file('holepart'))
    await c('create_block',**BLOCK)
    await c('create_drilled_hole',target='plate',ref='seat',center=[20,30],diameter=6,expression='pilot_d',
            drill=dict(kind='counterbore',recess_diameter=12,recess_depth=3))
    await c('save_as',filename=file('seat'))
    await c('new_part',filename=file('holeunit'))
    await c('add_component',ref='plate',filename=file('seat'),origin=[5,10,0])
    await c('save_as',filename=file('holechild'))
    await c('new_part',filename=file('holeassembly'))
    for name,x in [('one',0),('two',140)]:
        await c('add_component',ref=name,filename=file('holechild'),origin=[0,0,0])
        await c('transform_component',ref=name,axis=[1,0,0],angle_deg=90,translation=[x,100,0])
    await c('save_as',filename=file('holeparent'))
    before=(await c('collect_model_evidence'))['checkpoint']
    first=await c('query_geometry',kind='occurrence_hole',limit=1)
    second=await c('query_geometry',kind='occurrence_hole',offset=first['next_offset'],generation=first['generation'])
    a,b=sorted(first['entities']+second['entities'],key=lambda h:h['world_point'][0])
    assert a['parent_ref']!=b['parent_ref'] and a['occurrence_path']!=b['occurrence_path']
    for item,x in [(a,25),(b,165)]:
        assert math.dist(item['world_point'],[x,80,40])<1e-6 and math.dist(item['direction'],[0,1,0])<1e-6
        assert item['source_feature']=='seat' and item['legacy_ref']=='plate'
        size=(await c('measure_entity',ref=item['ref']))['measurement']['geometric_size']
        assert size['drill']=='counterbore' and [w['diameter_mm'] for w in size['sections']]==[6,12]
        assert size['profile']==dict(recess_diameter_mm=12,recess_depth_mm=3)
        assert math.dist(size['sections'][1]['bounds_mm'],[x-6,80,34,x+6,83,46])<1e-6
    assert before==(await c('collect_model_evidence'))['checkpoint']
    await c('transform_component',ref='two',translation=[10,0,0]);move=t.id
    await c('query_geometry',kind='occurrence_hole',generation=first['generation'],offset=1,failure='REFERENCE_STALE')
    await c('resolve_entity',ref=b['ref'],failure='REFERENCE_STALE')
    assert (await c('resolve_entity',ref=a['ref']))['match']=='signature'
    await c('undo',request_id=move)
    await c('reopen_part',filename=file('holeparent'))
    assert (await c('resolve_entity',ref=b['ref']))['match']=='signature'
    await c('set_work',filename=file('seat'));await c('set_expression',name='pilot_d',value=7)
    await c('set_work',filename=file('holeparent'))
    await c('resolve_entity',ref=a['ref'],failure='REFERENCE_STALE')
    changed=(await c('query_geometry',kind='occurrence_hole'))['entities']
    assert len(changed)==2 and all(e['geometric_size']['diameter_mm']==7 for e in changed)
    print('PASS rotated nested occurrence holes, paging, measurement, undo, reopen, prototype edit')

async def nested(t,levels=1,floating=False):
    c=t.call
    prefix=t.prefix+('_float' if floating else '_level'+str(levels))
    file=lambda name:prefix+'_'+name+'.prt'
    await c('new_part',filename=file('subtmp'))
    await c('add_component',ref='leaf',filename=t.prefix+'_base.prt',origin=[10,20,3])
    await c('add_constraint',ref='leaf',kind='fix')
    sub=Path((await c('save_as',filename=file('sub')))['path']);originals={sub:sub.read_bytes()}
    for i in range(1,levels):
        await c('new_part',filename=file('carrier_tmp'+str(i)))
        await c('add_component',ref='carrier',filename=sub.name,origin=[2,5,1])
        if not floating or i!=1:await c('add_constraint',ref='carrier',kind='fix')
        sub=Path((await c('save_as',filename=file('carrier'+str(i))))['path']);originals[sub]=sub.read_bytes()
    await c('new_part',filename=file('parenttmp'))
    for ref,y in [('unitA',0),('unitB',150)]:
        await c('add_component',ref=ref,filename=sub.name,origin=[0,0,0])
        await c('transform_component',ref=ref,angle_deg=90,translation=[100,200+y,0])
    await c('add_constraint',ref='unitA',kind='fix')
    async def pair(gap):
        items=(await c('query_geometry',kind='component_occurrence'))['entities']
        roots={e['legacy_ref']:e for e in items if not e['parent_ref']}
        leaves=[roots[key] for key in ('unitA','unitB')]
        for _ in range(levels):leaves=[next(e for e in items if e['parent_ref']==parent['ref']) for parent in leaves]
        assert all(e['legacy_ref']=='leaf' and e['geometric_size']['component']['is_fixed'] for e in leaves)
        assert leaves[0]['occurrence_path']!=leaves[1]['occurrence_path']
        for leaf,y in zip(leaves,[210,310+gap]):
            assert math.dist(leaf['world_point'],[80-5*(levels-1),y+2*(levels-1),3+levels-1])<1e-5
        args=dict(first=leaves[0]['ref'],second=leaves[1]['ref'])
        result=await c('check_clearance',**args)
        assert abs(result['distance_mm']-max(gap,0))<1e-5 and result['uf_interference']==(2 if gap>0 else 1),result
        assert (await c('check_interference',**args))['overlap']==(gap<0)
        faces=(await c('query_geometry',kind='occurrence_face'))['entities']
        refs=[next(f['ref'] for f in faces if f['parent_ref']==leaf['ref'] and f['normal'][1]*sign>.999)
              for leaf,sign in zip(leaves,[1,-1])]
        return args,dict(component_a='unitA',component_b='unitB',entity_a=refs[0],entity_b=refs[1],kind='distance',
                         offset_mm=12,angle_deg=0,direction='opposite',reference_coordinate_system='assembly')
    original_pair,params=await pair(50)
    if floating:
        before=await c('list_components')
        assert (await c('add_assembly_constraint',ref='nonrigid',**params,failure='API_UNVERIFIED'))['rollback']=='succeeded'
        assert before==await c('list_components')
        await pair(50)
        print('PASS floating intermediate rejected',levels,flush=True)
        return
    await c('transform_component',ref='unitB',translation=[0,-60,0])
    move=t.id
    await c('check_clearance',**original_pair,failure='REFERENCE_STALE')
    await pair(-10);await c('undo',request_id=move)
    original_pair,params=await pair(50)
    assert (await c('add_assembly_constraint',ref='wrong',**dict(params,entity_b=params['entity_a']),failure='REFERENCE_STALE'))['rollback']=='succeeded'
    assert (await c('add_assembly_constraint',ref='unsupported',**dict(params,direction='same'),failure='API_UNVERIFIED'))['rollback']=='succeeded'
    report=(await c('add_assembly_constraint',ref='spacing',**params))['detail']
    request=t.id
    assert abs(report['nested_distances'][0]['plane_distance_mm']-12)<1e-5
    await pair(12)
    await c('undo',request_id=request)
    _,params=await pair(50)
    await c('add_assembly_constraint',ref='spacing',**params)
    _,params=await pair(12)
    assert (await c('add_assembly_constraint',ref='conflict',**dict(params,offset_mm=20),failure='CONSTRAINT_CONFLICT'))['rollback']=='succeeded'
    await pair(12)
    await c('save_as',filename=file('parent'));saved,_=await pair(12)
    await c('reopen_part',filename=file('parent'))
    report=(await c('solve_assembly'))['detail']
    assert report['nested_distances'][0]['fixed_depths']==[levels,levels]
    assert abs(report['nested_distances'][0]['plane_distance_mm']-12)<1e-5
    assert abs((await c('check_clearance',**saved))['distance_mm']-12)<1e-5
    await pair(12)
    assert not (await c('analyze_constraint_conflicts'))['conflicts']
    assert (await c('create_bom'))['rows'][0]['quantity']==2
    assert all(path.read_bytes()==content for path,content in originals.items())
    print('PASS nested fixed leaves, world points, clearance, overlap, distance, conflict rollback, undo, reopen and BOM',levels,flush=True)

async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        await instance_holes(t)
        await c('new_part',filename=t.prefix+'_datumtmp.prt')
        await c('create_block',**BLOCK)
        await c('create_datum_plane',ref='baseplane',origin=[0,0,0],normal=[0,0,1])
        await c('create_datum_axis',ref='shaft',origin=[0,0,0],direction=[0,0,1])
        await c('create_datum_plane',ref='px',origin=[0,0,0],normal=[1,0,0])
        await c('create_datum_plane',ref='py',origin=[0,0,0],normal=[0,1,0])
        await c('create_datum_plane',ref='seat',origin=[0,0,30],normal=[0,0,1])
        file=t.prefix+'_base.prt';await c('save_as',filename=file)
        await c('new_part',filename=t.prefix+'_tmp2.prt')
        for name,pos in [('base',[0,0,0]),('copy',[150,30,40])]:await c('add_component',ref=name,filename=file,origin=pos)
        await c('add_constraint',ref='base',kind='fix')
        async def pair(geometry):
            hits=(await c('query_geometry',kind='occurrence_'+geometry))['entities']
            if geometry=='datum_plane':hits=[e for e in hits if e['source_feature']=='baseplane']
            if geometry=='edge':hits=[e for e in hits if abs(e['direction'][0])>.999]
            a,b=[next(e for e in hits if e['legacy_ref']==name) for name in ('base','copy')]
            assert a['occurrence_path']!=b['occurrence_path'] and a['parent_ref']!=b['parent_ref']
            assert (await c('measure_entity',ref=b['ref']))['entity']['legacy_ref']=='copy'
            return dict(entity_a=a['ref'],entity_b=b['ref'])
        def relation(ref,kind,keys,distance=0,failure=None):
            return c('add_assembly_constraint',ref=ref,kind=kind,component_a='base',component_b='copy',**keys,offset_mm=distance,angle_deg=0,direction='infer',reference_coordinate_system='assembly',failure=failure)
        keys=await pair('datum_plane')
        assert (await relation('bad','align',dict(keys,entity_b=keys['entity_a']),failure='REFERENCE_STALE'))['rollback']=='succeeded'
        await relation('match','align',keys)
        await c('delete_assembly_constraint',ref='match')
        await relation('spacing','distance',await pair('datum_plane'),30)
        await relation('coax','concentric',await pair('axis'))
        await relation('guide','parallel',await pair('edge'))
        assert abs((await c('check_clearance',first='base',second='copy'))['distance_mm']-10)<.001
        assert all(x['status']=='fully_constrained' for x in (await c('analyze_degrees_of_freedom'))['components'])
        file=t.prefix+'_pair.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
        await c('solve_assembly');assert not (await c('analyze_constraint_conflicts'))['conflicts']
        await c('new_part',filename=t.prefix+'_frames.prt')
        for name,pos in [('base',[0,0,0]),('copy',[130,20,60])]:
            await c('add_component',ref=name,filename=t.prefix+'_base.prt',origin=pos)
        await c('add_constraint',ref='base',kind='fix')
        await c('transform_component',ref='copy',translation=[0,0,0],angle_deg=30)
        planes=(await c('query_geometry',kind='occurrence_datum_plane'))['entities']
        def frame(name,z):
            return [next(e['ref'] for e in planes if e['legacy_ref']==name and e['source_feature']==axis) for axis in ('px','py',z)]
        args=dict(ref='seat',component_a='base',component_b='copy',planes_a=frame('base','seat'),planes_b=frame('copy','baseplane'))
        before=await c('list_components')
        bad=dict(args,planes_b=args['planes_b'][::-1])
        assert (await c('align_component_frames',**bad,failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        assert before==await c('list_components')
        result=(await c('align_component_frames',**args))['detail']
        assert len(result['alignment'])==3 and all(m['gap_mm']<1e-5 for m in result['alignment'])
        assert abs((await c('check_clearance',first='base',second='copy'))['distance_mm']-10)<.001
        assert all(x['status']=='fully_constrained' for x in (await c('analyze_degrees_of_freedom'))['components'])
        file=t.prefix+'_aligned.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
        await c('solve_assembly')
        verified=await c('analyze_constraint_conflicts')
        assert not verified['conflicts'] and {x['ref'] for x in verified['constraints']} >= {'seat_x','seat_y','seat_z'}
        planes=(await c('query_geometry',kind='occurrence_datum_plane'))['entities']
        conflict=dict(args,ref='wrong',planes_a=frame('base','baseplane'),planes_b=frame('copy','baseplane'))
        before=await c('list_components')
        failed=await c('align_component_frames',**conflict,failure='CONSTRAINT_CONFLICT')
        assert failed['rollback']=='succeeded' and before==await c('list_components')
        assert verified==await c('analyze_constraint_conflicts')
        print('PASS frame alignment, DOF, clearance and reopen')
        print('PASS repeated prototype and datum/edge constraints')
        await nested(t)
        await nested(t,3)
        await nested(t,3,True)

if __name__=='__main__':asyncio.run(run())
