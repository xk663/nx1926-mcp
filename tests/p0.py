"""P0 real-session acceptance with independent parts, workflow journals and evidence."""
import asyncio
import math
from pathlib import Path
from acceptance import Trial, session, BLOCK, HOLE


def step(op, **params):
    return dict(op=op, params=params)


async def run():
    async with session() as s:
        t = Trial(s)
        c = t.call
        await t.start()
        created=t.id
        late=await c('cancel_request',request_id=created)
        assert late['state']=='completed' and not late['cancel_requested']
        assert late['result']['id']==created and late['result']['ok'] and late['result']['data']['work']==t.work
        assert (await c('request_status',request_id=created))==late
        print('PASS late cancellation retains the completed new_part result',t.log)
        caps = await c('nx_capabilities')
        assert caps['uf']=='1926.1700.0.0' and {'create_hole','create_plane_sketch','create_drilled_hole'}<=set(caps['atomic_batch'])
        ops=[step('create_block', **BLOCK), step('create_hole', **HOLE)]
        before=await c('collect_model_evidence')
        preview=await c('preview_operation', ops=ops)
        assert preview['rollback']=='succeeded' and not preview['committed']
        assert abs(preview['projected']['mass_props']['volume_mm3']-(120000-2000*math.pi))<.001
        assert before['checkpoint']==(await c('collect_model_evidence'))['checkpoint']
        plan=await c('preview_workflow', steps=[step('batch', ops=ops),step('measure_entity', ref='plate'),step('screenshot'),step('collect_model_evidence')])
        wid=dict(workflow_id=plan['workflow_id'])
        paused=await c('execute_workflow', **wid, max_steps=1)
        assert paused['next_step']==1 and paused['stage']=='paused'
        assert {r['kind'] for r in paused['created']}=={'feature','body','hole'}
        await c('execute_workflow', **wid, failure='WORKFLOW_STATE')
    async with session() as s:
        t.session=s
        done=await c('resume_workflow', **wid)
        assert done['stage']=='completed' and len(set(done['request_ids']))==4
        ev=await c('collect_workflow_evidence', **wid)
        assert Path(ev['outputs'][2]['data']['path']).read_bytes().startswith(b'\x89PNG')
        assert ev['model']['measures']['healthy'] and ev['model']['measures']['bbox']['size']==BLOCK['size']
        assert (await c('get_workflow_status',**wid))['stage']=='completed'
        assert (await c('resolve_entity',ref='plate'))['match']=='AI_REF'
        faces=await c('list_faces',limit=3)
        f2=await c('list_faces',offset=faces['next_offset'],generation=faces['generation'])
        assert len(f2['entities'])==4
        top=next(f for f in faces['entities']+f2['entities'] if f['normal']==[0,0,1])
        assert abs((await c('measure_entity',ref=top['ref']))['measurement']['area_mm2']-(6000-100*math.pi))<.001
        edges=await c('list_edges',target='plate')
        assert len(edges['edges'])==12
        assert (await c('get_entity_signature',ref=edges['edges'][0]['entity_ref']))['match']=='native'
        for kind,n in [('feature',2),('body',1),('edge',14),('circle',2),('vertex',8)]:
            assert len((await c('query_geometry',kind=kind))['entities'])==n
        hole=(await c('list_holes'))['entities'][0]
        assert hole['world_point']==[50,30,20] and hole['created_by_request']==done['request_ids'][0]
        assert (await c('list_axes'))['entities'][0]['direction']==[0,0,-1]
        assert any(x['geometric_type']=='WCS' for x in (await c('list_coordinate_systems'))['entities'])
        await c('list_datum_planes')
        assert not (await c('query_geometry',kind='cam_object'))['entities']
        for kind in ('cae_object',):
            await c('query_geometry',kind=kind,failure='API_UNVERIFIED')
        await c('set_expression',name='bore_d',value=24)
        await c('resolve_entity',ref=hole['ref'],failure='REFERENCE_STALE')
        await c('list_faces',generation=faces['generation'],failure='REFERENCE_STALE')
        assert (await c('list_holes'))['entities'][0]['geometric_size']['diameter_mm']==24
        await c('suppress_ref',ref='hole',suppressed=True)
        assert not (await c('list_holes'))['entities']
        await c('resolve_entity',ref='hole',failure='REFERENCE_STALE')
        await c('suppress_ref',ref='hole',suppressed=False)
        filename=t.prefix+'_plate.prt'
        await c('save_as',filename=filename)
        old=(await c('list_holes'))['entities'][0]
        await c('reopen_part',filename=filename)
        restored=await c('resolve_entity',ref=old['ref'])
        assert restored['possibly_stale'] and restored['entity']['created_by_request']==hole['created_by_request']
        print('PASS preview, restart, geometry, stale after update, reopen',t.log)
        change=step('set_expression',name='bore_d',value=22)
        bad=step('create_hole',**dict(HOLE,center=[1,1],ref='bad',expression='bad_d'))
        plan=await c('preview_workflow',steps=[step('batch',ops=[change,bad])])
        err=await c('execute_workflow',workflow_id=plan['workflow_id'],failure='GEOMETRY_INVALID')
        assert err['failed_step']==0 and err['rollback']=='succeeded'
        await t.volume(120000-2880*math.pi)
        plan=await c('preview_workflow',steps=[change])
        assert (await c('cancel_workflow',workflow_id=plan['workflow_id']))['stage']=='cancelled'
        await c('execute_workflow',workflow_id=plan['workflow_id'],failure='WORKFLOW_STATE')
        plan=await c('preview_workflow',steps=[step('measure_entity',ref='plate'),change])
        wid=dict(workflow_id=plan['workflow_id'])
        await c('execute_workflow',**wid,max_steps=1)
        await c('set_expression',name='bore_d',value=18)
        await c('resume_workflow',**wid,failure='WORKFLOW_CONTEXT_CHANGED')
        await t.volume(120000-1620*math.pi)
        print('PASS failure rollback, cancellation and changed context',t.log)
        drawing=[step('create_sheet',sheet='Plate',template='gb_a3'),
                 step('add_base_view',sheet='Plate',direction='Top',ref='top',position=[68,167],scale=1),
                 step('update_drawing',sheet='Plate'),step('export_pdf',sheet='Plate')]
        plan=await c('preview_workflow',steps=drawing)
        wid=dict(workflow_id=plan['workflow_id'])
        await c('execute_workflow',**wid)
        ev=await c('collect_workflow_evidence',**wid)
        assert Path(ev['outputs'][-1]['data']['path']).read_bytes().startswith(b'%PDF-')
        view=ev['model']['views'][0]
        assert (await c('resolve_entity',ref=view['ref']))['entity']['legacy_ref']=='top'
        pts=(await c('get_dimension_candidates',sheet='Plate',view='top'))['candidates']
        key=next(p for p in pts if p['kind']=='center' and p['point'][2]==20)
        assert (await c('resolve_entity',ref=key['entity_ref']))['entity']['kind']=='edge'
        plan=await c('preview_workflow',steps=[step('add_dimension',ref='d',sheet='Plate',view='top',first=key['key'],direction='diameter',position=[148,217],expected=18),
            step('add_datum_symbol',ref='da',sheet='Plate',view='top',edge=key['key'],letter='A',position=[165,198])])
        done=await c('execute_workflow',workflow_id=plan['workflow_id'])
        assert {e['kind'] for e in done['created']}=={'dimension','drafting_symbol'}
        for e in done['created']:
            await c('resolve_entity',ref=e['ref'])
        plan=await c('preview_workflow',steps=[change])
        await c('set_title_block',sheet='Plate',label='DB_PART_NAME',value='复核')
        await c('execute_workflow',workflow_id=plan['workflow_id'],failure='WORKFLOW_CONTEXT_CHANGED')
        plan=await c('preview_workflow',steps=[change])
        await c('new_part',filename=t.prefix+'_asm.prt')
        await c('execute_workflow',workflow_id=plan['workflow_id'],failure='WORKFLOW_CONTEXT_CHANGED')
        plan=await c('preview_workflow',steps=[step('add_component',filename=filename,origin=[0,0,0],ref='base'),step('add_constraint',ref='base',kind='fix')])
        await c('execute_workflow',workflow_id=plan['workflow_id'])
        for kind in ('component','component_occurrence'):
            item=(await c('query_geometry',kind=kind))['entities'][0]
            assert (await c('resolve_entity',ref=item['ref']))['entity']['geometric_size']['component']['is_fixed']
        plan=await c('preview_workflow',steps=[step('collect_model_evidence')])
        await c('add_component',filename=filename,origin=[200,0,0],ref='extra')
        await c('execute_workflow',workflow_id=plan['workflow_id'],failure='WORKFLOW_CONTEXT_CHANGED')
        print('PASS drafting, PDF, dimension, symbol, work switch, assembly',t.log)
        await c('new_part',filename=t.prefix+'_duplicate.prt')
        await c('create_block',**BLOCK)
        ref=(await c('list_edges',target='plate'))['edges'][0]['entity_ref']
        await c('create_block',**dict(BLOCK,ref='other'))
        await c('resolve_entity',ref=ref,failure='REFERENCE_AMBIGUOUS')
        print('PASS coincident edge ambiguity',t.log)


if __name__=='__main__':
    asyncio.run(run())

