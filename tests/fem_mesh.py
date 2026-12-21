"""Dedicated, initially empty NX session. FileNew/Close clears the NX undo list."""
import asyncio
import hashlib
import json
from pathlib import Path
from acceptance import session, Trial


async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True)
        assert not (await c('list_parts'))['parts'], 'FEM test requires a fresh NX session'
        status=await t.start()
        caps=await c('cae_capabilities')
        assert caps['fem_metric_template'] and {'pressure','gravity'}<=set(caps['mesh_loads'])
        assert 'cae_object' in (await c('nx_capabilities'))['reference_kinds']
        block=await c('create_block',ref='beam',origin=[0,0,0],size=[100,20,3])
        async def args():
            ref=(await c('query_geometry',kind='body'))['entities'][0]['ref']
            return dict(ref=ref,size_mm=3,max_elements=20000,undo_history='allow_reset')
        await c('cae_create_mesh',**await args(),failure='SAVE_FIRST')
        filename=t.prefix+'_beam.prt'
        await c('save_as',filename=filename)
        cp=(await c('collect_model_evidence'))['checkpoint'];work=t.work
        a=await args()
        for bad in (dict(size_mm=0),dict(undo_history=True),dict(max_elements='1'),dict(filename='test.fem')):
            await c('cae_create_mesh',**(a|bad),failure='BAD_REQUEST')
        await c('cae_create_mesh',**(a|dict(size_mm=.1)),failure='GEOMETRY_INVALID')
        err=await c('cae_create_mesh',**(a|dict(max_elements=10)),failure='CAE_MESH_LIMIT')
        assert err['display_restored'] and not err['file_exists'] and err['rollback']=='mesh_undone',err
        assert (await c('collect_model_evidence'))['checkpoint']==cp
        refs=[];counts=[]
        for size in (3,2):
            data=await c('cae_create_mesh',**(a|dict(size_mm=size)))
            entity=data['entity'];ref=entity['ref'];refs.append(ref)
            assert data['reopened'] and not data['solved'] and data['work']==work
            assert entity['created_by_request']==t.id and entity['parent_ref']==a['ref']
            assert (await c('resolve_entity',ref=ref))['match']=='verified_snapshot'
            assert (await c('measure_entity',ref=ref))['measurement']['geometric_size']==entity['geometric_size']
            assert (await c('get_entity_signature',ref=ref))['topology_signature']==entity['topology_signature']
            mesh=(await c('cae_query_mesh_quality',ref=ref))['mesh'];q=mesh['quality'];print('quality',q,flush=True)
            assert mesh==entity['geometric_size'] and q['nodes']>0 and q['min_signed_volume_mm3']>0
            assert abs(q['volume_mm3']-6000)<1e-5 and q['face_connected_groups']==1 and q['unused_nodes']==0
            counts.append(q['elements']);file=Path(data['path'])
            assert file.parent==Path(status['output']) and file.suffix=='.fem'
            assert hashlib.sha256(file.read_bytes()).hexdigest().upper()==mesh['sha256']
            assert (await c('collect_model_evidence'))['checkpoint']==cp
        assert counts[1]>counts[0]>0 and refs==[x['ref'] for x in (await c('query_geometry',kind='cae_object'))['entities']]
        name=block['feature']['expressions'][2]
        assert not any(x['stale'] for x in (await c('analyze_change_impact',expression=name))['fem_review'])
        await c('reopen_part',filename=filename)
        await c('resolve_entity',ref=refs[0],failure='REFERENCE_STALE')
        fresh=(await c('cae_create_mesh',**await args()))['entity']['ref']
        async def solve(ref,kind='force'):
            faces=(await c('list_faces'))['entities']
            left,right=[next(e['ref'] for e in faces if abs(e['normal'][0])>.999 and abs(e['world_point'][0]-x)<1e-6) for x in (0,100)]
            tip=next(e['ref'] for e in (await c('query_geometry',kind='vertex'))['entities'] if e['world_point']==[100,0,0])
            material=dict(name='test',e_mpa=210000,nu=.3,density_kg_m3=7850,yield_mpa=235,alpha_per_k=1.2e-5)
            top=next(e['ref'] for e in faces if e['normal'][2]>.999)
            load={'force':dict(kind='force',vertex=tip,force_z_n=-10),'displacement':dict(kind='displacement',face=right,z_mm=.1),
                  'pressure':dict(kind='pressure',face=top,pressure_z_mpa=.005),'gravity':dict(kind='gravity',acceleration_z_mm_s2=-9810)}[kind]
            args=dict(ref=ref,fixed_face=left,load=load,material=material)
            await c('cae_solve_mesh',**(args|dict(fixed_face=right)),failure='GEOMETRY_INVALID')
            await c('cae_solve_mesh',**(args|dict(load=dict(kind='displacement',face=left,z_mm=.1))),failure='GEOMETRY_INVALID')
            await c('cae_solve_mesh',**(args|dict(load=load|dict(path='test.dat'))),failure='BAD_REQUEST')
            if kind=='pressure':
                await c('cae_solve_mesh',**(args|dict(load=load|dict(face=right))),failure='GEOMETRY_INVALID')
                await c('cae_solve_mesh',**(args|dict(load=load|dict(pressure_z_mpa=0))),failure='GEOMETRY_INVALID')
            if kind=='gravity':await c('cae_solve_mesh',**(args|dict(load=load|dict(acceleration_z_mm_s2=0))),failure='GEOMETRY_INVALID')
            data=await c('cae_solve_mesh',**args)
            assert data==json.loads(Path(data['report']).read_text('utf8'))
            assert data==await c('cae_query_status',solution_id=data['solution_id'])
            r=data['result'];print('SOL 101',load,r,flush=True)
            assert r['warning_count']==0,r['warnings']
            assert r['force_balanced'] and r['max_von_mises_mpa']>0 and r['displacement_nodes']==data['mesh']['quality']['nodes']
            assert r['stress_elements']==data['mesh']['quality']['elements'] and data['mesh_ref']==ref
            if kind=='displacement':assert abs(r['load_point_z_mm']-.1)<1e-7 and r['reaction_z_n']<0
            elif kind in ('pressure','gravity'):
                expected=10 if kind=='pressure' else -9810*7850e-12*6000
                assert abs(r['reaction_z_n']+expected)<.0001 and r['load_point_z_mm']*expected>0
                assert data['displacement_sample_nodes']>=4 and data['loaded_nodes']>4
                if kind=='gravity':assert data['loaded_nodes']==r['displacement_nodes']
                print('PASS distributed CTETRA',kind,data['report'],flush=True)
            else:assert abs(r['reaction_z_n']-10)<.001 and r['load_point_z_mm']<0
            return data
        force=await solve(fresh);imposed=await solve(fresh,'displacement')
        pressure=await solve(fresh,'pressure');gravity=await solve(fresh,'gravity')
        await c('set_expression',name=name,value=4)
        await c('cae_query_mesh_quality',ref=fresh,failure='REFERENCE_STALE')
        for result in (force,imposed,pressure,gravity):await c('cae_query_status',solution_id=result['solution_id'],failure='CAE_STALE')
        assert not (await c('query_geometry',kind='cae_object'))['entities']
        review=(await c('analyze_change_impact',expression=name))['fem_review']
        assert len(review)==3 and all(x['stale'] for x in review)
        await t.volume(8000)
        await c('save_as',filename=t.prefix+'_thicker.prt')
        new=(await c('cae_create_mesh',**await args()))['entity']
        assert abs(new['geometric_size']['quality']['volume_mm3']-8000)<1e-5
        thick=await solve(new['ref'])
        assert thick['result']['max_abs_z_mm']<force['result']['max_abs_z_mm']
        await c('new_part',filename=t.prefix+'_extra.prt')
        await c('set_work',filename=t.prefix+'_thicker.prt')
        await c('cae_create_mesh',**await args(),failure='CAE_MESH_CONTEXT')

if __name__=='__main__':asyncio.run(run())
