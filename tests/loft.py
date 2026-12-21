"""Associative loft and two-sided boundary gap checks."""
import asyncio
from pathlib import Path
from acceptance import session,Trial

async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        for ref,z,size in [('lower',0,40),('upper',30,20)]:
            await c('create_rectangle_sketch',ref=ref,origin=[-size/2,-size/2,z],x_axis=[1,0,0],y_axis=[0,1,0],
                    width=size,height=size,width_expression=ref+'_w',height_expression=ref+'_h')
        assert (await c('create_lofted_body',ref='bad',sections=['upper','upper'],failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        loft=await c('create_lofted_body',ref='taper',sections=['lower','upper'])
        assert loft['health']['valid_solid'];await t.volume(28000)
        await c('set_expression',name='upper_w',value=30);await t.volume(32000)
        file=t.prefix+'_taper.prt';await c('save_as',filename=file);await c('reopen_part',filename=file);await t.volume(32000)
        body,=(await c('query_geometry',kind='body'))['entities']
        assert (await c('check_solid_validity',ref=body['ref']))['valid_solid']
        await c('new_part',filename=t.prefix+'_triple.prt')
        for ref,z,width,height in [('bottom',0,40,30),('waist',15,20,10),('cap',45,30,20)]:
            await c('create_rectangle_sketch',ref=ref,origin=[-width/2,-height/2,z],x_axis=[1,0,0],y_axis=[0,1,0],
                    width=width,height=height,width_expression=ref+'_w',height_expression=ref+'_h')
        assert (await c('create_lofted_body',ref='wrong',sections=['bottom','cap','waist'],failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        assert not (await c('list_bodies'))['bodies']
        def volume(w):
            return 15*(40*30+4*(40+w)/2*20+w*10)/6+30*(w*10+4*(30+w)/2*15+30*20)/6
        profiles=dict(ref='blend',sections=['bottom','waist','cap'])
        triple=await c('create_lofted_body',**profiles)
        request=t.id
        assert triple['health']['valid_solid'];await t.volume(volume(20))
        await c('undo',request_id=request)
        assert not (await c('list_bodies'))['bodies']
        plan=await c('preview_workflow',steps=[dict(op='create_lofted_body',params=profiles)])
        assert (await c('execute_workflow',workflow_id=plan['workflow_id']))['stage']=='completed'
        await t.volume(volume(20))
        await c('set_expression',name='waist_w',value=24);await t.volume(volume(24))
        file=t.prefix+'_blend.prt';await c('save_as',filename=file);await c('reopen_part',filename=file);await t.volume(volume(24))
        body,=(await c('query_geometry',kind='body'))['entities']
        assert (await c('check_solid_validity',ref=body['ref']))['valid_solid']
        await c('screenshot',filename=t.prefix+'_blend.png')
        step=t.prefix+'_blend.stp';imported=t.prefix+'_import.prt'
        await c('export_step',filename=step);await c('import_step',source=step,filename=imported)
        if Path((await c('nx_status'))['part']['path']).name!=imported:await c('open_part',filename=imported)
        await t.volume(volume(24),.1)
        body,=(await c('query_geometry',kind='body'))['entities']
        assert (await c('check_solid_validity',ref=body['ref']))['valid_solid']
        print('PASS three-section loft, undo, workflow, ordered planes, waist edit, volume, reopen and STEP')
        await c('new_part',filename=t.prefix+'_gap.prt')
        for ref,y in [('one',0),('two',10),('three',10.25),('four',20)]:
            await c('create_spline_curve',ref=ref,poles=[[x,y,0] for x in (0,15,30,45)])
        for ref,pair in [('below',['one','two']),('above',['three','four'])]:await c('create_through_curves_surface',ref=ref,sections=pair)
        edges=(await c('query_geometry',kind='edge'))['entities']
        a,b=[next(e['ref'] for e in edges if abs(e['world_point'][1]-y)<.0001) for y in [10,10.25]]
        for limit in (.2,.3):
            m=await c('analyze_surface_gap',first=a,second=b,gap_mm=limit)
            assert len(m['samples'])==18 and m['within_sampled_limit']==(limit>.25)
            assert all(abs(p['distance_mm']-.25)<.00001 for p in m['samples'])
        print('PASS loft and bidirectional boundary gap')

if __name__=='__main__':asyncio.run(run())
