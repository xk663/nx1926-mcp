"""NX 1926, dedicated empty session. FEM/SIM creation resets the undo history."""
import asyncio
import hashlib
import json
import math
from pathlib import Path

from acceptance import session, Trial


def check_study(data):
    levels=data['levels']
    assert len(levels)==3 and len(data['changes'])==2 and data['input_source']=='SimPart / FemPart'
    assert data['state']=='solved' and '签发' in data['disclaimer'] and data['criterion']
    for i,level in enumerate(levels):
        m=level['material']
        assert m['name']=='AISI_Steel_1008-HR' and m['e_mpa']==207000 and m['yield_mpa']==234
        assert m['nu']==.25 and abs(m['density_kg_m3']-7872)<1e-6
        r=level['result']
        assert r['warning_count']==0 and r['force_balanced'] and abs(r['reaction_z_n']-10)<.001
        assert r['stress_elements']==level['elements'] and r['displacement_nodes']==level['nodes']
        assert r['load_point_z_mm']<0 and 0<r['max_von_mises_mpa']<500 and level['reopened']
        assert math.isclose(level['von_mises_to_yield'],r['max_von_mises_mpa']/m['yield_mpa'])
        if i:
            delta=data['changes'][i-1]
            assert levels[i-1]['elements']<level['elements'] and levels[i-1]['size_mm']>level['size_mm']
            for key,field in [('displacement_relative_change','load_point_z_mm'),('peak_stress_relative_change','max_von_mises_mpa')]:
                assert math.isclose(delta[key],abs(1-levels[i-1]['result'][field]/r[field]))
            assert delta['within_tolerance']==(max(delta['displacement_relative_change'],delta['peak_stress_relative_change'])<=data['relative_tolerance'])
    assert data['comparison']==('last_two_within_tolerance' if all(d['within_tolerance'] for d in data['changes']) else 'refine_or_review')


async def run():
    async with session() as s:
        t=Trial(s); c=t.call; print(t.log,flush=True)
        assert not (await c('list_parts'))['parts']
        await t.start()
        block=await c('create_block',ref='beam',origin=[0,0,0],size=[100,20,3])
        await c('save_as',filename=t.prefix+'_beam.prt')
        body=(await c('query_geometry',kind='body'))['entities'][0]['ref']
        meshes=[]
        for size in (3,2.5,2):
            mesh=await c('cae_create_mesh',ref=body,size_mm=size,max_elements=20000,undo_history='allow_reset')
            meshes.append(mesh['entity'])
        cp=(await c('collect_model_evidence'))['checkpoint']
        faces=(await c('list_faces'))['entities']
        left,right,top=(next(x['ref'] for x in faces if x['normal']==normal) for normal in ([-1,0,0],[1,0,0],[0,0,1]))
        tip=next(x['ref'] for x in (await c('query_geometry',kind='vertex'))['entities'] if x['world_point']==[100,0,0])
        refs=[m['ref'] for m in meshes]
        args=dict(mesh_refs=refs,material_name='AISI_Steel_1008-HR',fixed_face=left,relative_tolerance=.05,
                  undo_history='allow_reset',load=dict(kind='force',vertex=tip,force_z_n=-10))
        for bad in (refs[::-1],refs[:1]*2):
            await c('cae_solve_native',**dict(args,mesh_refs=bad),failure='GEOMETRY_INVALID')
        data=await c('cae_solve_native',**args)
        check_study(data)
        assert json.loads(Path(data['report']).read_text('utf8'))==data
        for level in data['levels']:
            assert set(level['sha256'])=={'sim','fem','dat','f06'}
            for key,digest in level['sha256'].items():
                assert hashlib.sha256(Path(level[key]).read_bytes()).hexdigest().upper()==digest
            raw=Path(level['dat']).read_bytes()
            assert b'Simcenter v1926' in raw and b'MN-MM' in raw and b'SOL 101' in raw
            assert b'END OF JOB' in Path(level['f06']).read_bytes()
        assert data==await c('cae_query_status',solution_id=data['solution_id'])
        await c('cae_solve_native',**dict(args,load=dict(kind='pressure',face=right,pressure_z_mpa=.005)),failure='GEOMETRY_INVALID')
        for load in (dict(kind='pressure',face=top,pressure_z_mpa=.005),dict(kind='gravity',acceleration_z_mm_s2=-9810),
                     dict(kind='displacement',face=right,z_mm=.1)):
            single=await c('cae_solve_native',**dict(args,mesh_refs=refs[:1],load=load))
            assert single['comparison']=='insufficient_levels' and not single['changes']
            level,=single['levels'];r=level['result']
            assert r['force_balanced'] and r['warning_count']==0 and level['reopened']
            if load['kind']=='pressure':assert abs(r['reaction_z_n']+10)<.001 and level['load_cards']>100
            elif load['kind']=='gravity':assert abs(r['reaction_z_n']-9810*7872e-12*6000)<1e-5
            else:assert abs(r['load_point_z_mm']-.1)<1e-7 and r['reaction_z_n']<0
            print('PASS native',load['kind'],level['load_cards'],r['reaction_z_n'],r['load_point_z_mm'],flush=True)
        assert (await c('collect_model_evidence'))['checkpoint']==cp
        assert len((await c('list_parts'))['parts'])==1
        for m in meshes:assert (await c('cae_query_mesh_quality',ref=m['ref']))['mesh']==m['geometric_size']
        await c('set_expression',name=block['feature']['expressions'][2],value=4)
        await c('cae_query_status',solution_id=data['solution_id'],failure='CAE_STALE')
        await c('save_as',filename=t.prefix+'_changed.prt')
        print('PASS native SOL 101',data['changes'],data['comparison'],data['report'])


if __name__=='__main__':asyncio.run(run())
