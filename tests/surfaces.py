"""Associative splines, sheet topology and STEP solid round trip."""
import asyncio
import math
from pathlib import Path
from acceptance import session,Trial,BLOCK

async def continuity_test(t):
    c=t.call
    await c('new_part',filename=t.prefix+'_continuity.prt');await c('create_block',**BLOCK)
    limits=dict(gap_mm=.001,angle_deg=.01,curvature_per_mm=.001)
    edges=(await c('query_geometry',kind='edge'))['entities']
    corner=await c('analyze_continuity',edge=edges[0]['ref'],**limits)
    assert corner['sampled_g0'] and not corner['sampled_g1'] and not corner['sampled_g2']
    assert all(abs(s['angle_deg']-90)<1e-6 for s in corner['samples'])
    await c('create_fillet',ref='radius',target='plate',midpoint=[100,60,10],size=4)
    edges=(await c('query_geometry',kind='edge'))['entities']
    join=next(e for e in edges if abs(e['world_point'][0]-96)<.001 and abs(e['world_point'][2]-10)<.001)
    tangent=await c('analyze_continuity',edge=join['ref'],**limits)
    assert tangent['sampled_g0'] and tangent['sampled_g1'] and not tangent['sampled_g2']
    assert all(abs(s['curvature_jump_per_mm']-.25)<1e-5 for s in tangent['samples'])
    await c('new_part',filename=t.prefix+'_flat.prt')
    for name,y in [('low',0),('mid',10),('high',20)]:
        await c('create_spline_curve',ref=name,poles=[[x,y,0] for x in (0,15,30,45)])
    for ref,sections in [('one',['low','mid']),('two',['mid','high'])]:
        await c('create_through_curves_surface',ref=ref,sections=sections)
    sewn=await c('sew_surfaces',ref='sewn',sheets=['one','two'],tolerance_mm=.01)
    edges=(await c('query_geometry',kind='edge'))['entities']
    seam=next(e for e in edges if e['parent_ref']==sewn['health']['entity']['ref'] and len(e['geometric_size']['adjacent_faces'])==2)
    continuous=await c('analyze_continuity',edge=seam['ref'],**limits)
    assert continuous['sampled_g2']

async def mesh_test(t):
    c=t.call
    for name,y in [('low',0),('high',30)]:
        await c('create_spline_curve',ref=name,poles=[[x,y,12] for x in (0,15,30,45)])
    for name,x in [('left',0),('right',45),('cut',15)]:
        await c('create_spline_curve',ref=name,poles=[[x,y,15 if x==15 else 12] for y in ((-2,10,20,32) if x==15 else (0,10,20,30))])
    res=await c('create_mesh_surface',ref='grid',primary=['low','high'],cross=['left','right'])
    assert res['health']['healthy'] and not res['health']['is_solid']
    def bounds(res):return res['health']['entity']['geometric_size']['bounds_mm']
    displacements=[]
    for distance in (2,-2):
        offset=await c('offset_surface',ref='offset',target='grid',offset_mm=distance)
        undo=t.id
        assert abs(abs(bounds(offset)[2]-12)-2)<.001,bounds(offset)
        displacements.append(bounds(offset)[2]-12)
        await c('undo',request_id=undo)
    assert abs(sum(displacements))<.001
    edge=next(e for e in (await c('query_geometry',kind='edge'))['entities'] if abs(e['world_point'][0]-45)<.001)
    extended=await c('extend_surface',ref='extension',edge=edge['ref'],distance_mm=5)
    assert abs(bounds(extended)[3]-50)<.001,bounds(extended)
    await c('undo',request_id=t.id)
    trimmed=await c('trim_surface',ref='trim',target='grid',boundary='cut',keep_point=[8,12,12],direction=[0,0,-1])
    assert abs(bounds(trimmed)[3]-15)<.001,bounds(trimmed)
    await c('undo',request_id=t.id)
    await c('create_block',ref='plate',origin=[5,5,0],size=[35,20,10])
    faces=(await c('list_faces'))['entities']
    top=next(f for f in faces if abs(f['geometric_size']['bounds_mm'][2]-10)<.001)
    grid=next(f for f in faces if abs(f['geometric_size']['bounds_mm'][2]-12)<.001)
    args=dict(ref='swap',target=top['ref'],replacement=grid['ref'])
    err=await c('replace_face',ref='bad',target=grid['ref'],replacement=top['ref'],failure='GEOMETRY_INVALID')
    assert err['rollback']=='succeeded'
    swap=await c('replace_face',**args)
    assert swap['health']['valid_solid']
    await t.volume(8400)
    await c('save_as',filename=t.prefix+'_mesh.prt');await c('reopen_part',filename=t.prefix+'_mesh.prt')
    await t.volume(8400)

async def curved_trim(t):
    c=t.call
    await c('new_part',filename=t.prefix+'_arc.prt')
    for name,y in [('low',0),('middle',20),('high',40)]:
        await c('create_spline_curve',ref=name,poles=[[0,y,0],[15,y,6],[30,y,6],[45,y,0]])
    def cutter(x):return [[x,y,12] for y in (-5,10,30,45)]
    await c('create_spline_curve',ref='knife',poles=cutter(22.5))
    await c('create_through_curves_surface',ref='skin',sections=['low','middle','high'])
    async def measure():
        face,=(await c('list_faces'))['entities']
        return await c('analyze_surface',ref=face['ref'])
    original=await measure();full=original['measurement']['area_mm2']
    assert abs(abs(original['principal_radii_mm'][0])-56.25)<.001
    args=dict(ref='slice',target='skin',boundary='knife',keep_point=[11.25,20,3.375],direction=[0,0,-1])
    err=await c('trim_surface',**dict(args,keep_point=[11.25,20,4]),failure='NX_EXCEPTION')
    assert err['nx_code']==671232 and err['rollback']=='succeeded' and abs((await measure())['measurement']['area_mm2']-full)<.001
    cut=await c('trim_surface',**args);detail=cut['trim']
    assert abs(detail['area_mm2']-full/2)<.001 and detail['keep_distance_mm']<.001 and not cut['health']['valid_solid']
    await c('undo',request_id=t.id)
    assert abs((await measure())['measurement']['area_mm2']-full)<.001
    plan=await c('preview_workflow',steps=[dict(op='trim_surface',params=args),dict(op='collect_model_evidence',params={})])
    wid=dict(workflow_id=plan['workflow_id'])
    assert (await c('execute_workflow',**wid,max_steps=1))['stage']=='paused'
    assert (await c('resume_workflow',**wid))['stage']=='completed'
    first=await measure();assert math.dist(first['point'],args['keep_point'])<.001
    await c('edit_spline_curve',ref='knife',poles=cutter(30))
    await c('resolve_entity',ref=first['entity']['ref'],failure='REFERENCE_STALE')
    after=await measure();area=after['measurement']['area_mm2']
    # z=18t(1-t), x=45t. Integrate the resulting surface to x=30.
    def primitive(u):return (u*math.hypot(1,u)+math.asinh(u))/2
    assert abs(area-40*45/.8*(primitive(.4)-primitive(-.4/3)))<.002
    thick=await c('thicken_surface',ref='thick',target='slice',thickness_mm=1)
    assert thick['health']['valid_solid'];volume=thick['health']['mass_props']['volume_mm3']
    assert abs(volume-area-20*(math.atan(.4)+math.atan(.4/3)))<.03
    file=t.prefix+'_slice.prt';await c('save_as',filename=file);await c('reopen_part',filename=file);await t.volume(volume)
    await c('screenshot',filename=t.prefix+'_slice.png')
    step=t.prefix+'_slice.stp';imported=t.prefix+'_slice_back.prt'
    await c('export_step',filename=step);await c('import_step',source=step,filename=imported)
    if Path((await c('nx_status'))['part']['path']).name!=imported:await c('open_part',filename=imported)
    await t.volume(volume,.1)
    print('PASS curved trim, keep point, undo, workflow, cutter edit, thicken and STEP',detail,area,volume,flush=True)

async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        await continuity_test(t)
        await curved_trim(t)
        await c('new_part',filename=t.prefix+'_sheet.prt')
        await mesh_test(t)
        await c('new_part',filename=t.prefix+'_curved.prt')
        def poles(y,h):return [[0,y,0],[15,y,h],[30,y,h],[45,y,0]]
        async def curves():
            for name,y,h in [('pA',0,4),('pB',20,7),('pC',40,3)]:
                res=await c('create_spline_curve',ref=name,poles=poles(y,h))
                assert res['feature']['spline']['poles']==poles(y,h)
        await curves()
        loft=await c('create_through_curves_surface',ref='skin',sections=['pA','pB','pC'])
        sheet=loft['health']['entity']['ref']
        assert not (await c('check_solid_validity',ref=sheet))['valid_solid']
        face=(await c('list_faces'))['entities'][0]['ref']
        sample=await c('analyze_surface',ref=face)
        assert sample['measurement']['area_mm2']>1800
        res=await c('thicken_surface',ref='shell',target=sheet,thickness_mm=1.2)
        assert res['health']['valid_solid']
        volume=res['health']['mass_props']['volume_mm3']
        res=await c('edit_spline_curve',ref='pB',poles=poles(20,9))
        assert res['feature']['spline']['poles']==poles(20,9)
        await c('resolve_entity',ref=face,failure='REFERENCE_STALE')
        new=(await c('mass_props'))['volume_mm3'];assert abs(new-volume)>1
        bodies=(await c('query_geometry',kind='body'))['entities']
        entity=next(e for e in bodies if e['geometric_type']=='solid')
        skin=next(e for e in bodies if e['geometric_type']=='sheet')
        modified=next(e for e in (await c('list_faces'))['entities'] if e['parent_ref']==skin['ref'])
        after=await c('analyze_surface',ref=modified['ref'])
        assert after['measurement']['area_mm2']>sample['measurement']['area_mm2']
        assert any(abs(a-b)>1e-3 for a,b in zip(sample['principal_radii_mm'],after['principal_radii_mm']))
        assert (await c('check_solid_validity',ref=entity['ref']))['valid_solid']
        error=await c('edit_spline_curve',ref='pB',poles=poles(20,8)+[[50,20,0]],failure='GEOMETRY_INVALID')
        assert error['rollback']=='succeeded';await t.volume(new)
        await c('save_as',filename=t.prefix+'.prt');await c('reopen_part',filename=t.prefix+'.prt')
        await t.volume(new);await c('screenshot',filename=t.prefix+'.png')
        await c('export_step',filename=t.prefix+'.stp')
        imported=t.prefix+'_back.prt';await c('import_step',source=t.prefix+'.stp',filename=imported)
        if Path((await c('nx_status'))['part']['path']).name!=imported:await c('open_part',filename=imported)
        await t.volume(new,1)
        await c('new_part',filename=t.prefix+'_sew.prt');await curves()
        for ref,pair in [('one',['pA','pB']),('two',['pB','pC'])]:await c('create_through_curves_surface',ref=ref,sections=pair)
        await c('sew_surfaces',ref='sewn',sheets=['one','two'],tolerance_mm=.01)
        await c('new_part',filename=t.prefix+'_sweep.prt')
        await c('create_spline_curve',ref='profile',poles=poles(0,3))
        await c('create_spline_curve',ref='rail',poles=[[0,0,0],[0,10,0],[0,20,2],[0,30,5]])
        await c('create_swept_surface',ref='sweep',profile='profile',guide='rail')
        await c('new_part',filename=t.prefix+'_rails.prt')
        await c('create_spline_curve',ref='profile',poles=[[x,0,0] for x in (0,10,20,30)])
        for ref,x in [('left',0),('right',30)]:
            await c('create_spline_curve',ref=ref,poles=[[x,y,0] for y in (0,10,20,30)])
        args=dict(ref='twoRails',profile='profile',guide='left',second_guide='right')
        err=await c('create_swept_surface',**dict(args,guide='right',second_guide='left'),failure='GEOMETRY_INVALID')
        assert err['rollback']=='succeeded' and not (await c('query_geometry',kind='body'))['entities']
        result=await c('create_swept_surface',**args)
        assert result['health']['entity']['geometric_type']=='sheet'
        async def area():
            face,=(await c('list_faces'))['entities']
            return (await c('analyze_surface',ref=face['ref']))['measurement']['area_mm2']
        assert abs(await area()-900)<.001
        await c('edit_spline_curve',ref='right',poles=[[30,0,0],[30,10,6],[30,20,6],[30,30,0]])
        modified=await area();assert modified>900
        name=t.prefix+'_two_rails.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
        assert abs(await area()-modified)<.001
        print('PASS associative two-guide sweep',modified)

if __name__=='__main__':asyncio.run(run())
