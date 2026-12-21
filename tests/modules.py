import asyncio
import os
from acceptance import session, Trial, BLOCK


async def check_cold_setup(filename,reference):
    port=os.environ.get('NX_COLD_CAM_PORT')
    if not port:
        return
    async with session(int(port)) as second:
        trial=Trial(second);c=trial.call;print(trial.log,flush=True)
        assert not (await c('list_parts'))['parts']
        await c('nx_status');await c('open_part',filename=filename)
        body=(await c('query_geometry',kind='body'))['entities'][0]
        assert not (await c('cam_capabilities'))['session_initialized']
        await c('cae_create_mesh',ref=body['ref'],size_mm=10,max_elements=20000,
                undo_history='allow_reset',failure='CAE_MESH_CONTEXT')
        assert not (await c('cam_capabilities'))['session_initialized']
        hit=await c('resolve_entity',ref=reference)
        assert hit['entity']['legacy_ref']=='contour'
        objects=(await c('query_geometry',kind='cam_object'))['entities']
        first=await c('collect_model_evidence')
        assert first['cam_objects']==objects and first['checkpoint']==(await c('collect_model_evidence'))['checkpoint']
        assert not (await c('nx_status'))['part']['modified']
        print('PASS cold CAM reference, evidence and FEM guard',len(objects),hit['match'])


async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        initial=(await c('cam_capabilities'))['session_initialized'];await c('cae_capabilities')
        assert not (await c('collect_model_evidence'))['cam_objects']
        assert (await c('cam_capabilities'))['session_initialized']==initial
        await c('create_block',**BLOCK);await c('cam_create_setup',template='mill_planar')
        await c('cam_create_tool',ref='mill',diameter_mm=8,length_mm=75,flute_length_mm=30)
        target=(await c('query_geometry',kind='body'))['entities'][0]['ref']
        faces=(await c('list_faces'))['entities']
        walls=[f['ref'] for f in faces if f['normal'][2]==0]
        args=dict(ref='contour',tool='mill',target=target,stock_top_mm=1,stock_side_mm=2,depth_mm=2,rpm=2500,feed_mm_min=200,
                  allowance_mm=.2,tolerance_mm=.01,clearance_mm=10,faces=walls)
        top=next(f['ref'] for f in faces if f['normal'][2]==1)
        bad=await c('cam_create_contour_milling',**dict(args,faces=walls[:3]+[top]),failure='GEOMETRY_INVALID')
        assert bad['rollback']=='succeeded'
        bad=await c('cam_create_contour_milling',**dict(args,depth_mm=3),failure='GEOMETRY_INVALID')
        assert bad['rollback']=='succeeded'
        await c('cam_create_tool',ref='mill2',diameter_mm=10,length_mm=75,flute_length_mm=30)
        await c('cam_create_contour_milling',**dict(args,tool='mill2',depth_mm=4))
        request=t.id
        other=await c('cam_query_toolpath',ref='contour')
        assert other['contour']['levels_mm']==[0,4,8,12,16] and other['contour']['offset_mm']==5.2
        await c('undo',request_id=request);await t.volume(120000)
        await c('cam_create_contour_milling',**args)
        path=await c('cam_query_toolpath',ref='contour');print('CUTS',path['contour'],path['events'],path['length_mm'])
        assert path['contour']['levels_mm']==list(range(0,20,2)) and path['contour']['wall_refs_at_creation']==walls
        audit=(await c('cam_verify_toolpath',ref='contour'))['detail']
        assert audit['nx_gouge_check_status'] and not audit['nc_output'] and audit['gouges']==audit['holder_collisions']==0
        file=t.prefix+'_contour.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
        reopened=await c('cam_query_toolpath',ref='contour')
        assert reopened['contour']==path['contour']
        await check_cold_setup(file,reopened['entity']['ref'])
        stock=(await c('cam_check_remaining_stock',ref='contour',threshold_mm=.25))['detail']
        assert abs(stock['input_ipw_mm3']-139776)<.1 and stock['net_vs_design_mm3']>6000
        assert stock['remaining_stock']['above_threshold']>0 and not (await c('nx_status'))['part']['modified']
        await t.volume(120000)
        await c('new_part',filename=t.prefix+'_rough.prt')
        block=await c('create_block',**BLOCK)
        await c('create_block',ref='pocket',origin=[20,15,12],size=[60,30,10])
        await c('boolean',ref='cut',target='plate',tool='pocket',mode='subtract')
        await c('cam_create_setup',template='mill_planar')
        await c('undo',request_id=t.id)
        assert not (await c('query_geometry',kind='cam_object'))['entities']
        await c('cam_create_setup',template='mill_planar')
        tool=dict(ref='cutter',diameter_mm=8,length_mm=75,flute_length_mm=30)
        res=await c('cam_create_tool',**tool)
        assert res['detail']['diameter_mm']==8
        assert (await c('cam_create_tool',**tool,failure='REF_EXISTS'))['rollback']=='succeeded'
        target=next(e['ref'] for e in (await c('query_geometry',kind='body'))['entities'] if e['geometric_type']=='solid')
        milling=dict(ref='rough',tool='cutter',target=target,stock_top_mm=2,depth_mm=1,rpm=2500,feed_mm_min=200,allowance_mm=.2,tolerance_mm=.01,clearance_mm=10)
        await c('cam_create_pocket_milling',**milling)
        await c('undo',request_id=t.id)
        remaining=(await c('query_geometry',kind='cam_object'))['entities']
        assert [o['legacy_ref'] for o in remaining if o['legacy_ref']]==['cutter']
        milling['target']=next(e['ref'] for e in (await c('query_geometry',kind='body'))['entities'] if e['geometric_type']=='solid')
        await c('cam_create_pocket_milling',**milling)
        path=await c('cam_query_toolpath',ref='rough')
        assert path['events']>0 and path['length_mm']>0 and path['collision']=='not_checked'
        checked=(await c('cam_verify_toolpath',ref='rough'))['detail']
        assert checked['option']=='GougeAndHolderCollisions' and checked['gouges']==checked['holder_collisions']==0
        assert checked['nx_gouge_check_status'] and not checked['nc_output']
        await c('save_as',filename=t.prefix+'.prt');await c('reopen_part',filename=t.prefix+'.prt')
        objects=(await c('query_geometry',kind='cam_object'))['entities']
        hit=next(obj for obj in objects if obj['legacy_ref']=='cutter')
        await c('resolve_entity',ref=hit['ref'])
        await c('cam_query_toolpath',ref='rough')
        pocket=(await c('cam_check_remaining_stock',ref='rough',threshold_mm=.3))['detail']
        assert abs(pocket['design_mm3']-105600)<.01 and pocket['remaining_stock']['max_sampled_mm']>1
        assert pocket['remaining_stock']['status']=='possible_undercut' and not pocket['nc_output']
        await c('resolve_entity',ref=pocket['target_ref'])
        await c('set_expression',name=block['feature']['expressions'][0],value=105)
        await c('cam_query_toolpath',ref='rough',failure='CAM_STALE')
        await c('cam_check_remaining_stock',ref='rough',threshold_mm=.1,failure='CAM_STALE')
        assert (await c('cam_verify_toolpath',ref='rough',failure='CAM_STALE'))['rollback']=='succeeded'
        await c('new_part',filename=t.prefix+'_face.prt')
        await c('create_block',**BLOCK);await c('cam_create_setup',template='mill_planar');await c('cam_create_tool',**tool)
        milling['target']=(await c('query_geometry',kind='body'))['entities'][0]['ref']
        faces=(await c('list_faces'))['entities']
        top,bottom=[next(f['ref'] for f in faces if f['normal']==[0,0,z]) for z in (1,-1)]
        assert (await c('cam_create_face_milling',face=bottom,**milling,failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        await c('cam_create_face_milling',face=top,**dict(milling,allowance_mm=0))
        request=t.id
        flush=await c('cam_check_remaining_stock',ref='rough',threshold_mm=.05)
        assert flush['rollback']=='succeeded' and not flush['committed'] and abs(flush['detail']['net_vs_design_mm3'])<.1
        await c('undo',request_id=request);await t.volume(120000)
        assert len((await c('list_bodies'))['bodies'])==1
        await c('cam_create_face_milling',face=top,**milling)
        await t.volume(120000)
        path=await c('cam_query_toolpath',ref='rough')
        assert path['cut_face_at_creation']==top and path['length_mm']>0 and path['events']>0
        audit=(await c('cam_verify_toolpath',ref='rough'))['detail']
        assert audit['nx_gouge_check_status'] and not audit['nc_output'] and audit['gouges']==audit['holder_collisions']==0
        await t.volume(120000)
        file=t.prefix+'_faced.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
        assert (await c('cam_query_toolpath',ref='rough'))['events']==path['events']
        await t.volume(120000)
        for threshold,hits in [(.1,2),(.25,0)]:
            result=await c('cam_check_remaining_stock',ref='rough',threshold_mm=threshold)
            face=result['detail'];samples=face['remaining_stock']
            assert abs(face['input_ipw_mm3']-132000)<.1 and abs(face['output_ipw_mm3']-121200)<.1
            assert abs(samples['max_sampled_mm']-.2)<.0001 and samples['above_threshold']==hits
            assert not (await c('nx_status'))['part']['modified']
        print('PASS IPW',face,pocket,stock)
        await c('cam_verify_toolpath',ref='rough');await t.volume(120000)
        await c('create_block',ref='second',origin=[130,0,0],size=[100,60,20]);await t.volume(240000)
        await c('cam_query_toolpath',ref='rough',failure='CAM_STALE')
        print('PASS CAM facing',path['length_mm'],path['events'],audit['gouges'],audit['holder_collisions'])
        await c('new_part',filename=t.prefix+'_swapped.prt')
        await c('create_block',**BLOCK)
        for ref,x,d in [('a',25,16),('b',75,24)]:
            await c('create_hole',ref=ref,target='plate',center=[x,30],diameter=d,expression=ref+'_d')
        await c('cam_create_setup',template='mill_planar');await c('cam_create_tool',**tool)
        milling['target']=(await c('query_geometry',kind='body'))['entities'][0]['ref']
        await c('cam_create_pocket_milling',**milling)
        await c('cam_query_toolpath',ref='rough')
        old=(await c('mass_props'))['volume_mm3'];box=await c('bbox')
        await c('batch',atomic=True,ops=[dict(op='set_expression',params=dict(name=k,value=v)) for k,v in [('a_d',24),('b_d',16)]])
        await t.volume(old);assert box==await c('bbox')
        await c('cam_query_toolpath',ref='rough',failure='CAM_STALE')
        assert (await c('cam_verify_toolpath',ref='rough',failure='CAM_STALE'))['rollback']=='succeeded'
        print('PASS CAM stale on swapped bores with unchanged volume and box',old)

if __name__=='__main__':asyncio.run(run())

