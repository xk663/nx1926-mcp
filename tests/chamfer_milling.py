import asyncio
import math
from acceptance import session, Trial, BLOCK

async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        assert 'HOLE_CHAMFER_MILLING' in (await c('cam_capabilities'))['toolpath_types']
        await c('create_block',**BLOCK)
        await c('create_drilled_hole',target='plate',ref='sink',center=[40,30],diameter=10,expression='bore_d',
                drill=dict(kind='countersink',recess_diameter=12,included_angle=90))
        await c('create_block',**dict(BLOCK,ref='blank'))
        await c('create_hole',target='blank',ref='pre',center=[40,30],diameter=9,expression='pilot_d')
        await c('cam_create_setup',template='mill_planar')
        tool=dict(ref='tip',diameter_mm=8,flute_length_mm=25,length_mm=75,chamfer_length_mm=3)
        assert (await c('cam_create_chamfer_tool',**dict(tool,chamfer_length_mm=4),failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        await c('cam_create_chamfer_tool',**tool);await c('undo',request_id=t.id)
        assert (await c('cam_create_chamfer_tool',**tool))['detail']['taper_deg']==45
        await c('cam_create_chamfer_tool',**dict(tool,ref='second',diameter_mm=9))
        await c('cam_create_chamfer_tool',**dict(tool,ref='wide',diameter_mm=11))
        async def refs():
            bodies=(await c('query_geometry',kind='body'))['entities'];assert len(bodies)==2
            target,stock=[next(b['ref'] for b in bodies if b['geometric_size']['faces']==n) for n in (8,7)]
            hole=next(h['ref'] for h in (await c('list_holes'))['entities'] if h['legacy_ref']=='sink')
            return dict(ref='bevel',tool='tip',target=target,stock=stock,hole=hole,rpm=1600,feed_mm_min=150,clearance_mm=12,tolerance_mm=.01)
        assert (await c('cam_create_chamfer_milling',**await refs(),failure='CAM_CHAMFER_MISMATCH'))['rollback']=='succeeded'
        await c('set_expression',name='pilot_d',value=10)
        args=await refs()
        for bad,error in [(dict(stock=args['target']),'GEOMETRY_INVALID'),(dict(tool='wide'),'CAM_REACH')]:
            assert (await c('cam_create_chamfer_milling',**dict(args,**bad),failure=error))['rollback']=='succeeded'
        await c('cam_create_chamfer_milling',**dict(args,tool='second'));request=t.id
        assert abs((await c('cam_query_toolpath',ref='bevel'))['chamfer']['cut_radius_mm']-1.5)<1e-5
        await c('undo',request_id=request);expected=2*(120000-500*math.pi)-math.pi*(5+1/3)
        await t.volume(expected);assert len((await c('list_bodies'))['bodies'])==2
        args=await refs();result=(await c('cam_create_chamfer_milling',**args))['detail'];cut=result['chamfer']
        assert result['events']==13 and abs(cut['cut_radius_mm']-2)<1e-5 and abs(cut['cut_z_mm']-17)<1e-5
        assert cut['stock_at_creation']==args['stock'] and cut['cut_arcs']==4 and abs(result['length_mm']-30-6*math.pi)<1e-5
        audit=(await c('cam_verify_toolpath',ref='bevel'))['detail']
        assert audit['gouges']==audit['holder_collisions']==0 and audit['nx_gouge_check_status'] and not audit['nc_output']
        await t.volume(expected);assert len((await c('list_bodies'))['bodies'])==2
        file=t.prefix+'_bevel.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
        await t.volume(expected);saved=await c('cam_query_toolpath',ref='bevel');assert saved['chamfer']==cut
        stock=(await c('cam_check_remaining_stock',ref='bevel',threshold_mm=.05))['detail']
        assert abs(stock['design_mm3']-(expected-120000+500*math.pi))<.01 and 15<stock['removed_mm3']<20
        assert stock['remaining_stock']['above_threshold']==0
        await c('resolve_entity',ref=saved['entity']['ref']);assert not (await c('nx_status'))['part']['modified']
        await c('cam_verify_toolpath',ref='bevel');await t.volume(expected)
        for expr in ['pilot_d','bore_d']:
            await c('set_expression',name=expr,value=9);request=t.id
            await c('cam_query_toolpath',ref='bevel',failure='CAM_STALE')
            await c('undo',request_id=request);await t.volume(expected)
        print('PASS CAM CHAMFER',cut,result['length_mm'],audit['gouges'],audit['holder_collisions'])

if __name__=='__main__':asyncio.run(run())
