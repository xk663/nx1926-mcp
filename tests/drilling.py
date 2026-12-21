import asyncio
import math
from pathlib import Path
from acceptance import session, Trial, BLOCK

async def blind_hole(t):
    c=t.call
    await c('new_part',filename=t.prefix+'_blindtmp.prt')
    await c('create_block',**BLOCK)
    await c('create_drilled_hole',ref='bore',target='plate',center=[40,30],diameter=8,expression='bore_d',
            drill=dict(kind='blind',depth=10,tip_angle=118))
    await c('cam_create_setup',template='mill_planar')
    for name,angle in [('bit',118),('wrong',135)]:
        await c('cam_create_drill_tool',ref=name,diameter_mm=8,flute_length_mm=18,length_mm=60,point_angle_deg=angle)
    hole,=(await c('list_holes'))['entities'];body,=(await c('query_geometry',kind='body'))['entities']
    args=dict(ref='bottom',tool='bit',target=body['ref'],hole=hole['ref'],rpm=1200,feed_mm_min=100,
              clearance_mm=15,approach_mm=3,breakthrough_mm=0,tolerance_mm=.01)
    for change,code in [(dict(tool='wrong'),'CAM_DRILL_MISMATCH'),(dict(breakthrough_mm=.1),'GEOMETRY_INVALID')]:
        assert (await c('cam_create_drilling',**(args|change),failure=code))['rollback']=='succeeded'
    tip=4/math.tan(math.radians(59));removed=math.pi*16*(10+tip/3)
    await c('cam_create_drilling',**args);await c('undo',request_id=t.id);await t.volume(120000-removed)
    result=(await c('cam_create_drilling',**args))['detail'];cycle=result['drilling']
    assert cycle['kind']=='blind' and cycle['through_depth_mm'] is None and cycle['straight_depth_mm']==10
    assert abs(cycle['nx_cut_travel_mm']-2*(13+tip))<1e-5 and abs(cycle['bottom_web_mm']-(10-tip))<1e-6
    check=(await c('cam_verify_toolpath',ref='bottom'))['detail']
    assert check['gouges']==check['holder_collisions']==0 and not check['nc_output']
    file=t.prefix+'_blind.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
    assert (await c('cam_query_toolpath',ref='bottom'))['drilling']==cycle
    ipw=(await c('cam_check_remaining_stock',ref='bottom',threshold_mm=.05))['detail']
    print('BLIND',cycle,ipw,flush=True)
    assert abs(ipw['removed_mm3']-removed)<2 and abs(ipw['design_mm3']-(120000-removed))<.01
    await c('set_expression',name='bore_d',value=9)
    await c('cam_query_toolpath',ref='bottom',failure='CAM_STALE')
    print('PASS blind drilling, reach, travel, remaining stock and model edit')

async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        assert 'DRILLING' in (await c('cam_capabilities'))['toolpath_types']
        await c('create_block',**BLOCK)
        await c('create_hole',ref='bore',target='plate',center=[40,30],diameter=8,expression='bore_d')
        await c('cam_create_setup',template='mill_planar')
        tool=dict(ref='bit',diameter_mm=8,flute_length_mm=35,length_mm=75,point_angle_deg=118)
        await c('cam_create_drill_tool',**tool);await c('undo',request_id=t.id)
        size=(await c('cam_create_drill_tool',**tool))['detail']
        assert abs(size['tip_mm']-4/math.tan(math.radians(59)))<1e-6
        await c('cam_create_drill_tool',**dict(tool,ref='small',diameter_mm=6))
        await c('cam_create_drill_tool',**dict(tool,ref='shortBit',flute_length_mm=21))
        await c('cam_create_drill_tool',**dict(tool,ref='second',point_angle_deg=135))
        await c('cam_create_tool',ref='mill',diameter_mm=8,length_mm=75,flute_length_mm=30)
        hole=(await c('list_holes'))['entities'][0]['ref']
        body=(await c('query_geometry',kind='body'))['entities'][0]['ref']
        args=dict(ref='opDrill',tool='bit',target=body,hole=hole,rpm=1200,feed_mm_min=100,
                  clearance_mm=15,approach_mm=3,breakthrough_mm=1,tolerance_mm=.01)
        for name,error in [('small','CAM_DRILL_MISMATCH'),('shortBit','CAM_REACH'),('mill','GEOMETRY_INVALID')]:
            assert (await c('cam_create_drilling',**dict(args,tool=name),failure=error))['rollback']=='succeeded'
        bad=dict(ref='rough',tool='bit',target=body,stock_top_mm=1,depth_mm=1,rpm=2500,feed_mm_min=200,allowance_mm=.2,tolerance_mm=.01,clearance_mm=10)
        assert (await c('cam_create_pocket_milling',**bad,failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        await c('cam_create_drilling',**dict(args,tool='second',approach_mm=5,breakthrough_mm=2,clearance_mm=12,feed_mm_min=175,rpm=1800))
        request=t.id;cycle=(await c('cam_query_toolpath',ref='opDrill'))['drilling']
        assert abs(cycle['calculated_tip_depth_mm']-22-4/math.tan(math.radians(67.5)))<1e-6
        await c('undo',request_id=request)
        expected=120000-math.pi*16*20
        await t.volume(expected)
        assert len((await c('list_bodies'))['bodies'])==1
        result=(await c('cam_create_drilling',**args))['detail'];cycle=result['drilling']
        assert cycle['entry_mm']==[40,30,20] and cycle['rapid_mm']==[40,30,35] and cycle['flute_reach_ok']
        assert abs(cycle['nx_cut_travel_mm']-2*(24+size['tip_mm']))<1e-6 and result['events']==3
        assert (await c('cam_create_drilling',**args,failure='CAM_SETUP_OCCUPIED'))['rollback']=='succeeded'
        audit=(await c('cam_verify_toolpath',ref='opDrill'))['detail']
        assert audit['gouges']==audit['holder_collisions']==0 and audit['nx_gouge_check_status'] and not audit['nc_output']
        await t.volume(expected);assert len((await c('query_geometry',kind='body'))['entities'])==1
        file=t.prefix+'_drill.prt';await c('save_as',filename=file)
        stp=t.prefix+'_drill.stp';await c('export_step',filename=stp)
        reopened=await c('reopen_part',filename=file)
        await t.volume(expected);assert len((await c('list_bodies'))['bodies'])==1
        assert not (await c('nx_status'))['part']['modified']
        saved=await c('cam_query_toolpath',ref='opDrill');assert saved['drilling']==cycle
        assert not (await c('nx_status'))['part']['modified']
        stock=(await c('cam_check_remaining_stock',ref='opDrill',threshold_mm=.05))['detail']
        assert abs(stock['design_mm3']-expected)<.01 and abs(stock['removed_mm3']-320*math.pi)<2
        assert stock['remaining_stock']['above_threshold']==0
        await c('resolve_entity',ref=saved['entity']['ref'])
        assert (await c('nx_status'))['part']['modified']==reopened['part']['modified']
        await c('cam_verify_toolpath',ref='opDrill');await t.volume(expected)
        await c('set_expression',name='bore_d',value=10)
        await c('cam_query_toolpath',ref='opDrill',failure='CAM_STALE')
        assert (await c('cam_verify_toolpath',ref='opDrill',failure='CAM_STALE'))['rollback']=='succeeded'
        await t.volume(120000-math.pi*25*20)
        imported=t.prefix+'_drill_back.prt';await c('import_step',source=stp,filename=imported)
        if Path((await c('nx_status'))['part']['path']).name!=imported:await c('open_part',filename=imported)
        await t.volume(expected,.1);assert len((await c('list_bodies'))['bodies'])==1
        print('PASS CAM DRILLING',cycle,audit['gouges'],audit['holder_collisions'])
        await blind_hole(t)

if __name__=='__main__':asyncio.run(run())
