"""Graphical NX acceptance for read-only B-Rep inspection and model-plan guards."""
import asyncio
from collections import Counter
import json
import sys

from acceptance import ROOT, Trial, session
from p1 import sample

sys.path.insert(0, str(ROOT))
from mcp_server.nx_client import Client


def check_graph(fp):
    types = fp['face_types']
    assert len(types) == len(fp['face_bounds_mm']) == fp['face_count']
    assert Counter(types) == fp['surface_types']
    pairs = fp['adjacency']
    assert pairs == sorted(pairs) and len(pairs) == fp['edge_count']
    assert all(0 <= a < b < len(types) for a, b in pairs)
    assert Counter(types[a]+'/'+types[b] for a,b in pairs) == fp['adjacency_types']


async def make(t, spec):
    c = t.call
    preview = await c('preview_model_plan', spec=spec)
    assert preview['rollback'] == 'succeeded' and not (await c('list_bodies'))['bodies']
    fp = preview['projected']['brep']
    check_graph(fp)
    assert preview['plan']['expected']['brep'] == fp
    made = await c('apply_model_plan', spec=spec, preview_id=preview['preview_id'])
    assert made['comparison']['matches'] and made['comparison']['actual']['brep'] == fp
    return fp


async def run():
    async with session() as s:
        t = Trial(s)
        print(t.log, flush=True)
        c = t.call
        await t.start()
        assert (await c('nx_capabilities'))['brep_verification'] == 1
        await c('get_brep_fingerprint', failure='NO_SOLID')
        spec = sample(holes=[dict(kind='through',ref='bore',x='b',y='y',diameter='d')])
        plan = await c('create_model_plan', spec=spec)
        assert plan['expected']['brep']['surface_types'] == {'Planar':6, 'Cylindrical':1}
        # Exercise the transaction guard independently of the public, read-only tool.
        wrong = dict(plan['expected'], brep=dict(plan['expected']['brep'], vertex_count=9))
        client = Client()
        for op in ('preview_operation','batch'):
            params = dict(work=t.work, ops=plan['ops'], expected_model=wrong)
            if op=='batch':params['atomic']=True
            response = await client.call(op,params)
            print('guard',op,json.dumps(response),flush=True)
            issue = response['error']
            assert issue['code']=='MODEL_MISMATCH' and issue['field']=='brep.vertex_count' and issue['rollback']=='succeeded'
            empty = await c('collect_model_evidence')
            assert not any(empty[k] for k in ('bodies','features','expressions'))
        original = await make(t,spec)
        assert (original['face_count'],original['edge_count'],original['vertex_count']) == (7,14,8)
        assert original['cylinder_diameters_mm'] == [6]
        part = t.prefix+'_bore.prt'
        await c('save_as',filename=part)
        await c('reopen_part',filename=part)
        before = await c('collect_model_evidence')
        assert original == await c('get_brep_fingerprint') == await c('get_brep_fingerprint',ref='stock')
        comparison = await c('compare_model_to_spec',spec=spec)
        assert comparison['matches'] and comparison['brep_source']=='nx_preview'
        assert before['checkpoint'] == (await c('collect_model_evidence'))['checkpoint']
        await c('set_expression',name='bore_d',value=8)
        edit = t.id
        changed = await c('get_brep_fingerprint')
        assert changed['adjacency']==original['adjacency'] and changed['cylinder_diameters_mm']==[8]
        diff = await c('compare_model_to_spec',spec=spec)
        assert not diff['matches'] and diff['expected']['brep']==original
        assert {'bore.diameter','brep.cylinder_diameters_mm[0]'} <= {d['field'] for d in diff['differences']}
        await c('undo',request_id=edit)
        assert (await c('compare_model_to_spec',spec=spec))['matches']
        print('PASS unchanged adjacency, diameter 6 to 8, undo, read-only checkpoint',flush=True)

        await c('new_part',filename=t.prefix+'_pocket.prt')
        spec = sample(pockets=[dict(ref='cut',x='x',y='x',length='x',width='head',depth='cb')])
        spec.update(datum_plane='local_XY',coordinate_system=dict(origin=['zero']*3,x_axis=['pitch','zero','zero'],y_axis=['zero','pitch','zero']))
        pocket = await make(t,spec)
        name = t.prefix+'_done.prt'
        await c('save_as',filename=name)
        await c('reopen_part',filename=name)
        match = await c('compare_model_to_spec',spec=spec)
        assert match['matches'] and match['brep_source']=='nx_preview'
        await c('batch',ops=[dict(op='set_expression',params=dict(name='cut_length',value=12)),
                             dict(op='set_expression',params=dict(name='cut_width',value=20))])
        diff = await c('compare_model_to_spec',spec=spec)
        assert not diff['matches'] and diff['expected']['brep']==pocket
        assert all(d['field'].startswith('brep.') for d in diff['differences']),diff['differences']
        assert any(d['field'].startswith('brep.face_bounds_mm') for d in diff['differences'])
        print('PASS same volume and overall box, changed pocket',diff['differences'],flush=True)
        await c('create_cylinder',ref='second',origin=[200,0,0],diameter=10,height=20)
        await c('get_brep_fingerprint',failure='BODY_AMBIGUOUS')
        cylinder = await c('get_brep_fingerprint',ref='second')
        check_graph(cylinder)
        assert cylinder['vertex_count']==0 and cylinder['edge_count']==2 and cylinder['face_count']==3
        await c('save_as',filename=t.prefix+'_multi.prt')
        print('PASS multiple bodies and vertex-free circular rims',flush=True)

        for label in ('flat','tilted'):
            await c('new_part',filename=t.prefix+'_'+label+'.prt')
            spec=sample(holes=[dict(kind='blind',ref='flat',x='b',y='y',diameter='d',depth='depth',tip_angle='tip')])
            spec['dimensions']['tip']['value']=180
            if label=='tilted':
                for key,value in [('cos',.8),('sin',.6)]:
                    spec['dimensions'][key]=dict(value=value,source='explicit',evidence=key,confidence=1)
                spec.update(datum_plane='local_XY',coordinate_system=dict(origin=['zero']*3,
                            x_axis=['pitch','zero','zero'],y_axis=['zero','cos','sin']))
            fp=await make(t,spec)
            assert fp['surface_types']=={'Planar':7,'Cylindrical':1} and fp['cylinder_diameters_mm']==[6]
            saved=t.prefix+'_'+label+'_done.prt'
            await c('save_as',filename=saved)
            await c('reopen_part',filename=saved)
            assert (await c('compare_model_to_spec',spec=spec))['matches']
            profile=(await c('list_holes'))['entities'][0]['geometric_size']['profile']
            assert abs(profile['depth_mm']-8)<.001 and profile['tip_angle_deg']==180
            print('PASS flat bottom',label,profile,flush=True)


if __name__=='__main__':
    asyncio.run(run())
