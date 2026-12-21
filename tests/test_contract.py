"""Check the published contract and real request evidence without running NX."""
import asyncio
from collections import Counter
import csv
import hashlib
import json
from time import monotonic
import zipfile

import pytest

from acceptance import BLOCK, ROOT, session
from brep import check_graph
from deep_assembly import positions, read_paths, verify_distance
from design_checks import check_levels, check_mixed
from leader_layout import verify_clear, verify_symbols, verify_text
from library_tool import check_tool
from native_static import check_study
from mcp_server.model_spec import ModelPlans
from round_features import CASES, check_geometry
from surface_checks import healthy, verify_cut, verify_loft, verify_rails, verify_samples, volume
from test_mock import FakeBridge
from mcp_server.nx_client import DEADLINE, TIMEOUTS, SOLVES
from mcp_server.server import MODELS, ROUTES, Route, STRICT_TOOLS, MODEL_TOOLS, WORKFLOW_TOOLS
from scripts.catalog import check_handlers


def test_bridge_rejects_missing_implementation():
    check_handlers(ROUTES.values())
    with pytest.raises(ValueError, match='No explicit'):
        check_handlers([Route('no_such_edit', 'edit', True)])


def test_targeted_evidence():
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        checks = json.loads(bundle.read('sha256.json'))
        assert len(bundle.namelist()) == len(checks)+1
        assert set(checks) == set(bundle.namelist()) - {'sha256.json'}
        for name, digest in checks.items():
            assert hashlib.sha256(bundle.read(name)).hexdigest() == digest, name
        trials = bundle.read('targeted.txt').decode().splitlines()
        assert len(trials) == 10 and all(x.startswith('PASS ') and x[5:]+'.log' in checks for x in trials)
        assert bundle.read('faults.log').count(b'PASS ') == 8
        assert 'PASS compact host' in bundle.read('compact-host.log').decode()
        counts = Counter()
        for name in checks:
            if name.endswith('.jsonl') and '/' not in name:
                for line in bundle.read(name).splitlines():
                    record = json.loads(line)
                    if record['reply']['ok']:
                        counts[record['tool']] += 1
        assert len(counts) == 106 and sum(counts.values()) == 764
        cases = json.loads(bundle.read('phase1/summary.json'))['cases']
        assert set(cases) == {case.__name__ for case in CASES}
        traces = {item['trace'] for item in cases.values()}
        assert len(traces) == 3 and traces == {n for n in checks if n.startswith('phase1/') and n.endswith('.jsonl')}


@pytest.mark.parametrize('case', CASES, ids=lambda case: case.__name__)
def test_round_feature_evidence(case):
    spec, expected = case()
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        item = json.loads(bundle.read('phase1/summary.json'))['cases'][case.__name__]
        rows = [json.loads(line) for line in bundle.read(item['trace']).splitlines()]
        png = bundle.read(item['screenshot'])
    tools = ('nx_status new_part validate_model_spec create_model_plan preview_model_plan list_bodies '
             'apply_model_plan save_as reopen_part compare_model_to_spec check_update_status bbox mass_props '
             'export_step import_step nx_status open_part nx_status check_update_status bbox mass_props').split()
    assert [row['tool'] for row in rows] == tools
    assert len({row['reply']['id'] for row in rows}) == len(rows)
    assert all(row['reply']['ok'] for row in rows)
    for row in rows:
        if row['tool'] in MODEL_TOOLS:
            assert row['args']['spec'] == spec
            MODELS[row['tool']].model_validate_json(json.dumps(row['args']), strict=True)
    data = [row['reply']['data'] for row in rows]
    start, preview, applied = data[0], data[4], data[6]
    assert start['release'] == 1926 and start['ui_thread'] == start['dispatch_thread']
    assert data[2]['valid'] and preview['plan']['ops'] == data[3]['ops']
    assert preview['rollback'] == 'succeeded' and preview['committed'] is False and not data[5]['bodies']
    assert rows[6]['args']['preview_id'] == preview['preview_id']
    assert rows[6]['args']['work'] == rows[4]['args']['work'] == data[1]['work']
    assert applied['committed'] and applied['comparison']['matches'] and data[9]['matches']
    assert applied['model']['checkpoint'] == applied['transaction']['checkpoint']
    assert png.startswith(b'\x89PNG\r\n\x1a\n') and len(png) == applied['screenshot']['bytes']
    check_geometry(preview['projected'], expected)
    check_geometry(applied['model']['measures'], expected)
    assert rows[7]['args']['filename'] == rows[8]['args']['filename'] == data[8]['part']['name']+'.prt'
    assert rows[13]['args']['filename'] == rows[14]['args']['source']
    assert rows[14]['args']['filename'] == rows[16]['args']['filename'] == data[17]['part']['name']+'.prt'
    assert data[8]['work'] != data[17]['work']

    def readings(index, work):
        assert all(row['args']['work'] == work for row in rows[index:index+3])
        return dict(data[index], bbox=data[index+1], mass_props=data[index+2])

    native = check_geometry(readings(10, data[8]['work']), expected)
    returned = readings(18, data[17]['work'])
    check_geometry(returned, expected, step=True)
    check_geometry(returned, native, step=True)


def test_brep_evidence():
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        info=json.loads(bundle.read('phase2/summary.json'))
        rows=[json.loads(line) for line in bundle.read(info['brep_trace']).splitlines()]
        origin=[json.loads(line) for line in bundle.read(info['origin_trace']).splitlines()]
        restart=[json.loads(line) for line in bundle.read(info['restart_trace']).splitlines()]
        guards=[json.loads(line.split(b' ',2)[2])['error'] for line in bundle.read('phase2/run3/brep.log').splitlines()
                if line.startswith(b'guard ')]
    assert len(guards)==2 and all(f['field']=='brep.vertex_count' and f['rollback']=='succeeded' for f in guards)
    assert origin[0]['reply']['data']['session']!=restart[0]['reply']['data']['session']
    saved=[r['reply']['data']['comparison']['expected']['brep'] for r in origin if r['tool']=='apply_model_plan']
    assert [r['args']['filename'] for r in origin if r['tool']=='save_as'][:2]==[
        r['args']['filename'] for r in restart if r['tool']=='open_part']
    queries=[r for r in rows if r['tool']=='get_brep_fingerprint']
    for row in queries:
        MODELS[row['tool']].model_validate_json(json.dumps(row['args']),strict=True)
    assert [r['reply']['error']['code'] for r in queries if not r['reply']['ok']]==['NO_SOLID','BODY_AMBIGUOUS']
    initial,by_ref,changed,cylinder=[ModelPlans.full_brep(r['reply']['data']) for r in queries if r['reply']['ok']]
    for fp in (initial,changed,cylinder):check_graph(fp)
    assert initial==by_ref and initial['adjacency']==changed['adjacency']
    assert initial['cylinder_diameters_mm']==[6] and changed['cylinder_diameters_mm']==[8]
    assert cylinder['vertex_count']==0
    comparisons=[r['reply']['data'] for r in rows if r['tool']=='compare_model_to_spec']
    assert [d['matches'] for d in comparisons]==[True,False,True,True,False,True,True]
    assert comparisons[1]['expected']['brep']==initial and comparisons[1]['actual']['brep']==changed
    assert any(d['field']=='brep.cylinder_diameters_mm[0]' for d in comparisons[1]['differences'])
    assert all(d['field'].startswith('brep.face_bounds_mm') for d in comparisons[4]['differences'])
    assert all(d['actual']['brep']['surface_types']=={'Cylindrical':1,'Planar':7} for d in comparisons[-2:])
    checks=[r['reply']['data'] for r in restart if r['tool']=='compare_model_to_spec']
    assert [d['expected']['brep'] for d in checks[:2]]==saved
    assert all(d['matches'] and d['brep_source']=='nx_preview' for d in checks[:2])
    assert not checks[2]['matches'] and checks[2]['differences'][0]['field']=='brep.baseline'


def drawing_trace(case):
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        info=json.loads(bundle.read('phase3/summary.json'))
        rows=[json.loads(line) for line in bundle.read(info['cases'][case]).splitlines()]
    assert rows[0]['tool']=='nx_status' and rows[0]['reply']['data']['session']==info['runs']['run4']['session']
    assert len({r['reply']['id'] for r in rows})==len(rows)
    for row in rows:
        if row['reply']['ok'] and row['tool'] in ('add_note','check_drawing_completeness','rearrange_drawing_leaders','preview_workflow'):
            MODELS[row['tool']].model_validate_json(json.dumps(row['args']),strict=True)
    return rows


def test_native_text_evidence():
    rows=drawing_trace('leader_layout')
    notes=[r['reply']['data']['detail'] for r in rows if r['tool']=='add_note' and r['reply']['ok']]
    audits=[r['reply']['data'] for r in rows if r['tool']=='check_drawing_completeness' and r['args']['sheet']=='Layout']
    for angle,note in zip((30,-45),notes):
        for audit in (audits[0],audits[-1]):verify_text(audit,note['ref'],angle)
    assert not audits[1]['text_overlaps'] and len(audits[2]['text_overlaps'])==1
    assert audits[2]['text_overlaps'][0]['method']=='oriented_rectangles'
    gb=[r['reply']['data'] for r in rows if r['tool']=='check_drawing_completeness' and r['args']['sheet']=='GB']
    assert gb[0]['excluded_template_notes']>0 and gb[0]['text_components']==gb[1]['text_components']
    workflow=drawing_trace('note_workflow')
    before,after=[r['reply']['data'] for r in workflow if r['tool']=='check_drawing_completeness']
    assert not before['text_regions']
    ref,=after['text_regions'];verify_text(after,ref,60)
    dims=next(r['reply']['data'] for r in drawing_trace('annotations') if r['tool']=='check_drawing_completeness')
    assert len(dims['text_components'])==9 and not dims['issues'] and dims['symbol_bounds']['rough'][3]>240
    assert {p['type'] for p in dims['text_components']['holeD']}=={'Text','Tolerance','DiameterRadius'}


def test_native_leader_evidence():
    rows=drawing_trace('leader_layout')
    edits=[r['reply'] for r in rows if r['tool']=='rearrange_drawing_leaders']
    assert [r['ok'] for r in edits]==[False,False,True,True,True,True]
    assert all(r['error']['code']=='LAYOUT_CONFLICT' and r['error']['rollback']=='succeeded' for r in edits[:2])
    assert any(r['tool']=='undo' and r['args']['request_id']==edits[2]['id'] and r['reply']['ok'] for r in rows)
    for r in edits[2:4]:
        detail=r['data']['detail'];verify_clear(detail['after'])
        assert len(detail['before']['crossings'])==3 and len(detail['moves'])==2
        assert all(m['association_checked'] for m in detail['moves'])
    assert edits[4]['data']['detail']['moves']==[]
    syms=[{s['ref']:s for s in r['reply']['data']['symbols']} for r in rows if r['tool']=='list_drafting_symbols']
    assert syms[0]==syms[1] and syms[2]==syms[3]
    verify_symbols(syms[0],syms[-1])
    pair=next(r['reply']['data']['detail'] for r in drawing_trace('welds') if r['tool']=='rearrange_drawing_leaders')
    assert len(pair['moves'])==2 and all(not pair['after'][k] for k in ('crossings','overlaps','contacts','truncated'))
    for m in pair['moves']:
        assert sum((x-y)**2 for x,y in zip(m['from_mm'],m['to_mm']))<=100**2+1e-6


def assembly_trace(case):
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        info = json.loads(bundle.read('phase4/summary.json'))
        name = info['cases'][case]
        rows = [json.loads(line) for line in bundle.read(name).splitlines()]
    run = info['runs'][name.split('/')[1]]
    assert rows[0]['tool'] == 'nx_status' and rows[0]['reply']['data']['session'] == run['session']
    assert run['dll_sha256'] == info['dll_sha256']
    assert len({r['reply']['id'] for r in rows}) == len(rows)
    for row in rows:
        if row['reply']['ok'] and row['tool'] in ('add_constraint', 'transform_component', 'add_assembly_constraint',
                                                 'check_clearance', 'check_interference', 'preview_workflow'):
            MODELS[row['tool']].model_validate_json(json.dumps(row['args']), strict=True)
    return rows


@pytest.mark.parametrize('depth', [2, 5])
def test_deep_assembly_evidence(depth):
    rows = assembly_trace(f'depth{depth}')
    restart = assembly_trace(f'restart{depth}')
    assert all(r['reply']['ok'] for r in restart)
    for key in ('session', 'pid'):
        assert rows[0]['reply']['data'][key] != restart[0]['reply']['data'][key]

    def results(trace, tool):
        return [r['reply']['data'] for r in trace if r['tool'] == tool and r['reply']['ok']]

    def trees(trace):
        return [positions(read_paths(r['reply']['data']['entities'], depth)) for r in trace
                if r['tool'] == 'query_geometry' and r['args']['kind'] == 'component_occurrence']

    snapshots = trees(rows) + trees(restart)
    start, end = snapshots[0], snapshots[-1]
    for tree in snapshots:
        assert all(tree[name] == start[name] for name in ('anchor', 'control'))
        assert tree['slide'][:-2] == start['slide'][:-2]
    for i in (-1, -2):
        x, y, z = start['slide'][i]
        assert end['slide'][i] == pytest.approx([x, y-38, z], abs=1e-5)
    edits = [r for r in rows if r['tool'] == 'add_assembly_constraint' and r['reply']['ok']]
    assert [r['args']['kind'] for r in edits] == ['mate', 'align', 'distance']
    undone = {r['args']['request_id'] for r in rows if r['tool'] == 'undo' and r['reply']['ok']}
    move, = [r for r in rows if r['tool'] == 'transform_component' and r['reply']['ok'] and r['args']['ref'].startswith('/')]
    x, y, z = start['slide'][-2]
    assert move['reply']['id'] in undone
    assert move['reply']['data']['detail']['component']['position'] == pytest.approx([1-y, x+2, z+3], abs=1e-6)
    for edit, gap in zip(edits, (0, 0, 12)):
        report = edit['reply']['data']['detail']
        fixed = report['reference_fix']
        assert fixed['created'] and fixed['is_fixed'] and edit['reply']['id'] in undone
        verify_distance(report, depth, gap, fixed['ref'])

    preview, = results(rows, 'preview_workflow')
    execute, = results(rows, 'execute_workflow')
    assert not preview['executed'] and preview['stage'] == 'planned'
    assert execute['stage'] == 'completed' and execute['workflow_id'] == preview['workflow_id']
    evidence, = results(rows, 'collect_workflow_evidence')
    report = evidence['outputs'][0]['data']['detail']
    ref = report['reference_fix']['ref']
    verify_distance(report, depth, 12, ref)
    errors = [(r['tool'], r['reply']['error']) for r in rows if not r['reply']['ok']]
    assert [tool for tool, e in errors if e['code'] == 'HAS_DEPENDENTS'][-3:] == [
        'transform_component', 'replace_component', 'remove_component']
    assert all(e['rollback'] == 'succeeded' for tool, e in errors if tool != 'resolve_entity')
    conflict, = [e for _, e in errors if e['code'] == 'CONSTRAINT_CONFLICT']
    assert {item['value'] for item in conflict['conflicts'] if item['native_status'] == 'OverConstrained'} == {12, 20}
    checks = results(rows, 'analyze_constraint_conflicts')
    before, guarded, rolled_back = [data for data in checks if len(data['constraints']) == 2]
    assert before == guarded == rolled_back
    assert [r['ref'] for r in checks[-2]['constraints']] == [ref] and not checks[-1]['constraints']
    assert results(rows, 'create_bom')[0]['rows'][0]['quantity'] == 3
    saved, = [r['args']['filename'] for r in rows if r['tool'] == 'reopen_part']
    assert [r['args']['filename'] for r in restart if r['tool'] == 'open_part'] == [saved]
    assert results(rows, 'check_clearance')[0]['distance_mm'] == pytest.approx(50)
    for trace in (rows, restart):
        solved, = results(trace, 'solve_assembly')
        verify_distance(solved['detail'], depth, 12, ref)
        assert results(trace, 'check_clearance')[-1]['distance_mm'] == pytest.approx(12)
        assert not results(trace, 'check_interference')[-1]['overlap']


def test_mixed_assembly_evidence():
    rows = assembly_trace('mixed')
    assert all(r['reply']['ok'] for r in rows)
    reports = [r['reply']['data']['detail'] for r in rows if r['tool'] in ('add_assembly_constraint', 'solve_assembly')]
    first, reopened = reports
    assert not first['reference_fix']['created'] and first['reference_fix']['is_fixed']
    # NX can restore the alignment enum as InferAlign. Check the solved geometry and references.
    assert len(first['constraints']) == len(reopened['constraints']) == 2
    for report in reports:
        assert not report['conflicts'] and all(c['status'] == 'solved' for c in report['constraints'])
        assert report['nested_distances'][0]['normal_error'] < 1e-7
    assert {c['ref']: c['occurrence_paths'] for c in first['constraints']} == {
        c['ref']: c['occurrence_paths'] for c in reopened['constraints']}
    gap, = reopened['nested_distances']
    assert gap['fixed_depths'] == [0, 0] and gap['plane_distance_mm'] == pytest.approx(12)
    tree, = [r['reply']['data']['entities'] for r in rows if r['tool'] == 'query_geometry'
             and r['args']['kind'] == 'component_occurrence']
    coords = {e['legacy_ref']: e['world_point'] for e in tree}
    assert coords['anchor'] == [0, 0, 0] and coords['other'] == [350, 0, 0] and coords['box'] == [150, 0, 0]
    assert coords['leaf'] == pytest.approx([112, 0, 0])


def surface_trace(case):
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        info = json.loads(bundle.read('phase5/summary.json'))
        rows = [json.loads(line) for line in bundle.read(info['cases'][case]).splitlines()]
    assert rows[0]['tool']=='nx_status' and rows[0]['reply']['data']['session']==info['session']
    assert len({r['reply']['id'] for r in rows})==len(rows)
    results = {}
    for row in rows:
        name, reply = row['tool'], row['reply']
        if name in ('create_spline_curve','edit_spline_curve','create_swept_surface','create_lofted_body',
                    'preview_workflow','analyze_continuity','check_solid_validity','analyze_face_intersections'):
            MODELS[name].model_validate_json(json.dumps(row['args']),strict=True)
        if reply['ok']:
            results.setdefault(name,[]).append(reply['data'])
        elif name in ('create_spline_curve','edit_spline_curve','create_swept_surface','create_lofted_body','sew_surfaces'):
            assert reply['error']['rollback']=='succeeded'
    return rows, results


def test_third_guide_evidence():
    rows, results = surface_trace('rails')
    rejected = [r for r in rows if not r['reply']['ok']]
    assert len(rejected)==3 and all(r['reply']['error']['code']=='GEOMETRY_INVALID' for r in rejected)
    assert all(not r['bodies'] for r in results['list_bodies'])
    assert not results['preview_workflow'][0]['executed'] and results['execute_workflow'][0]['stage']=='completed'
    sweep = results['collect_workflow_evidence'][0]['outputs'][0]['data']
    healthy(sweep['health'], False)
    assert verify_rails(sweep['profile_check'])==pytest.approx(1062.312,abs=.01)
    edited, = results['edit_spline_curve'][0]['profile_checks']
    healthy(edited['health'], False)
    area = verify_rails(edited)
    assert area==pytest.approx(1168.963,abs=.01)
    assert results['analyze_surface'][0]['measurement']['area_mm2']==pytest.approx(area,abs=.001)
    assert results['analyze_surface'][0]['point']==pytest.approx([15,15,12],abs=.001)


def test_periodic_loft_evidence():
    rows, results = surface_trace('periodic')
    assert [r['tool'] for r in rows if not r['reply']['ok']]==['create_spline_curve','create_lofted_body','edit_spline_curve']
    assert all(r['feature']['spline']['closed'] for r in results['create_spline_curve'])
    initial, = results['create_lofted_body']
    verify_loft(initial['profile_check'],10)
    verify_loft(results['collect_workflow_evidence'][0]['outputs'][0]['data']['profile_check'],10)
    verify_loft(results['edit_spline_curve'][0]['profile_checks'][0],12)
    assert results['undo'] and not results['list_bodies'][-1]['bodies']
    assert results['get_feature'][0]['spline']['closed']
    native, returned = results['check_solid_validity']
    for report in (native,returned):
        healthy(report, True)
    assert native['entity']['model_path']!=returned['entity']['model_path']
    assert next(r['args']['filename'] for r in rows if r['tool']=='export_step')==next(
        r['args']['source'] for r in rows if r['tool']=='import_step')
    original, modified, imported = results['mass_props']
    assert original['volume_mm3']==pytest.approx(volume(10),abs=.01)
    assert modified['volume_mm3']==pytest.approx(volume(12),abs=.01)
    assert imported['volume_mm3']==pytest.approx(volume(12),abs=.1)


def test_continuity_evidence():
    _, results = surface_trace('endpoints')
    dense, short, maximum, circle = results['analyze_continuity']
    for report,count in ((dense,129),(short,3),(maximum,1025),(circle,7)):
        verify_samples(report,count)
    assert max(s['angle_deg'] for s in dense['samples'][16:-1:16])<1<dense['max_angle_deg']
    assert max(dense['samples'][i]['angle_deg'] for i in (0,-1))==pytest.approx(1.14576284)
    assert circle['samples'][0]['point']==pytest.approx(circle['samples'][-1]['point'],abs=1e-6)
    before,after = results['collect_model_evidence']
    assert before['checkpoint']==after['checkpoint']
    _, old = surface_trace('surfaces')
    corner, fillet, flat = old['analyze_continuity']
    assert all(len(x['samples'])==129 for x in (corner,fillet,flat))
    assert corner['sampled_g0'] and not corner['sampled_g1']
    assert fillet['sampled_g1'] and not fillet['sampled_g2'] and fillet['max_curvature_jump_per_mm']==pytest.approx(.25)
    assert flat['sampled_g2'] and flat['max_curvature_jump_per_mm']==pytest.approx(0)


def test_face_traversal_evidence():
    rows, results = surface_trace('intersections')
    assert rows[-1]['reply']['data']['part']['modified'] is False
    before,after = results['collect_model_evidence']
    assert before['checkpoint']==after['checkpoint'] and results['undo']
    _,a,b,near,clear,overlap,touch,post,sphere,far = results['analyze_face_intersections']
    verify_cut(a)
    verify_cut(b)
    assert a['first']==b['second'] and a['second']==b['first']
    assert near['near_pairs']==1 and near['minimum_distance_mm']==pytest.approx(.0001) and not clear['pairs']
    assert all(d['contact_or_overlap_pairs']==1 and not d['crossing_pairs'] for d in (overlap,touch))
    assert post['tested_pairs']==6 and post['crossing_pairs']==4
    assert sphere['crossing_pairs']==1 and not sphere['pairs'][0]['boundary_points']
    assert far['minimum_distance_mm']>3 and not far['pairs']


def test_folded_sheet_evidence():
    rows, results = surface_trace('folded')
    error, = [r['reply']['error'] for r in rows if not r['reply']['ok']]
    assert error['code']=='SURFACE_INVALID' and error['face_face_checked'] and error['intersecting_face_count']==2
    assert error['consistency_fault_count']==error['self_intersection_count']==0
    before,after = results['collect_model_evidence']
    assert before['checkpoint']==after['checkpoint'] and len(after['bodies'])==3
    _, read = surface_trace('fault_faces')
    report, = read['check_solid_validity']
    assert not report['healthy'] and report['face_face_checked'] and not report['self_intersections']
    assert len(set(report['face_face_intersections']))==2
    assert report['face_face_intersections']==[r['entity']['ref'] for r in read['measure_entity']]
    assert all(r['measurement']['area_mm2']==pytest.approx(1272.792206,abs=.001) for r in read['measure_entity'])
    before,after = read['collect_model_evidence']
    assert before['checkpoint']==after['checkpoint'] and not after['part']['modified']


def phase6_calls(case):
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        info=json.loads(bundle.read('phase6/summary.json'))
        rows=[json.loads(line) for line in bundle.read(info['cases'][case]).splitlines()]
    assert len({r['reply']['id'] for r in rows})==len(rows)
    status=next(r['reply']['data'] for r in rows if r['tool']=='nx_status')
    assert status['release']==1926 and status['ui_thread']==status['dispatch_thread']
    for r in rows:
        if r['tool'] in ('cae_solve_native','cae_query_status','cam_load_library_tool','cam_verify_toolpath'):
            MODELS[r['tool']].model_validate_json(json.dumps(r['args']),strict=True)
    return rows


def test_native_study_evidence():
    rows=phase6_calls('native_static')
    assert 'cae_solve_native' in SOLVES and ROUTES['cae_solve_native'].group=='direct'
    assert [r['reply']['error']['code'] for r in rows if not r['reply']['ok']]==['GEOMETRY_INVALID']*3+['CAE_STALE']
    cases={r['args']['load']['kind']:r['reply']['data'] for r in rows if r['tool']=='cae_solve_native' and r['reply']['ok']}
    check_study(cases['force'])
    assert cases['force']['comparison']=='refine_or_review'
    assert cases['force']==next(r['reply']['data'] for r in rows if r['tool']=='cae_query_status')
    for kind,expected,cards in [('pressure',-10,534),('gravity',9810*7872e-12*6000,1),('displacement',-11.321235,16)]:
        assert cases[kind]['comparison']=='insufficient_levels'
        level,=cases[kind]['levels']
        assert level['load_cards']==cards and level['reopened'] and level['result']['force_balanced']
        assert level['result']['reaction_z_n']==pytest.approx(expected,abs=.0001)
    checkpoints=[r['reply']['data']['checkpoint'] for r in rows if r['tool']=='collect_model_evidence']
    assert len(checkpoints)==2 and checkpoints[0]==checkpoints[1]


def test_library_fixture_evidence():
    rows=phase6_calls('library_tool')
    assert ROUTES['cam_load_library_tool'].group==ROUTES['cam_verify_toolpath'].group=='cam'
    failures=[r['reply']['error'] for r in rows if not r['reply']['ok']]
    assert [f['code'] for f in failures]==['CAM_TOOL_MISMATCH','CAM_STALE'] and all(f['rollback']=='succeeded' for f in failures)
    audits=[r['reply']['data']['detail'] for r in rows if r['tool']=='cam_verify_toolpath' and r['reply']['ok']]
    for audit in audits:check_tool(audit)
    far,hits,table,reopened=[a['fixture_screen'] for a in audits]
    assert not far['possible_contact'] and hits==reopened and hits['motions']==102
    holder,cutter=hits['fixtures']
    assert holder['holder_candidates']==30 and holder['cutter_candidates']==0
    assert cutter['cutter_candidates']==18 and cutter['holder_candidates']==0
    fixture,=table['fixtures']
    assert fixture['filename'].endswith('_sim08_table_fixture.prt') and fixture['body_count']==1
    for key in ('holder_overlap_sample','cutter_overlap_sample'):
        p=fixture[key]
        assert [x+d for x,d in zip(p['fixture_point_mm'],fixture['translation_mm'])]==pytest.approx(p['point_mm'])
        assert (p['axial_mm']>83)==key.startswith('holder')


def test_fixture_open_recovery():
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        trace=list(map(json.loads,bundle.read('phase6/run4/nx9bc6c4a141.jsonl').splitlines()))
        result=json.loads(bundle.read('phase6/run4/recovery2.json'))['data']
    request,=[row for row in trace if row['tool']=='open_part']
    assert request['reply']['error']['code']=='TIMEOUT' and result['state']=='completed'
    assert result['result']['ok'] and result['result']['id']==request['reply']['id']
    assert request['args']['filename']==result['result']['data']['part']['name']+'.prt'


def design_trace(tool):
    assert ROUTES[tool]==Route(tool,'design',False)
    with zipfile.ZipFile(ROOT/'docs/evidence-20261220.zip') as bundle:
        info=json.loads(bundle.read('phase7/summary.json'))
        rows=list(map(json.loads,bundle.read(info['cases']['design_checks']).splitlines()))
    status=rows[0]['reply']['data']
    assert status['release']==1926 and status['ui_thread']==status['dispatch_thread']
    assert status['session']==info['session'] and len({r['reply']['id'] for r in rows})==len(rows)
    checkpoints=[r['reply']['data'] for r in rows if r['tool']=='collect_model_evidence']
    assert len(checkpoints)==10
    for before,after in zip(checkpoints[::2],checkpoints[1::2]):
        assert before['work']==after['work'] and before['checkpoint']==after['checkpoint']
    for row in rows:
        if row['tool']==tool:
            MODELS[tool].model_validate_json(json.dumps(row['args']),strict=True)
            yield row
        elif row['tool'] in ('analyze_change_impact','compare_parts','compare_drawings','compare_assemblies','check_planar_walls'):
            if row['reply']['ok']:
                assert 'levels' not in row['reply']['data']


def test_design_intent_evidence():
    empty,normal,duplicate,suppressed=[r['reply']['data'] for r in design_trace('check_design_intent')]
    check_levels(empty,manual=['no_bodies'])
    check_levels(normal)
    assert normal['dependencies'] and normal['bodies']==1
    check_levels(duplicate,manual=['matching_body_signatures'])
    finding,=duplicate['findings']
    assert finding['measured']==duplicate['bodies']==len(set(finding['evidence']))==2
    assert len({ref.split('.')[-1] for ref in finding['evidence']})==1
    check_levels(suppressed,advice=['suppressed_feature'])
    assert [f['ref'] for f in suppressed['feature_sequence'] if f['suppressed']]==['copy']
    assert suppressed['levels']['建议'][0]['object_ref']=='copy' and suppressed['bodies']==1


def test_manufacturability_evidence():
    rows=list(design_trace('check_manufacturability'))
    rejected,=[r for r in rows if not r['reply']['ok']]
    assert rejected['reply']['error']['code']=='API_UNVERIFIED'
    blank,edge,exceeded,strict,mixed,clear=[r['reply']['data'] for r in rows if r['reply']['ok']]
    check_levels(blank,manual=['no_bores'])
    assert not blank['samples']
    check_levels(edge,advice=['min_edge_mm','max_depth_diameter'])
    assert all(row['measured']==row['threshold'] for row in edge['levels']['建议'])
    check_levels(exceeded,risk=['min_edge_mm','max_depth_diameter'])
    check_levels(strict,risk=['min_edge_mm','min_web_mm','min_bottom_mm'])
    for data in (exceeded,strict):
        for row in data['levels']['风险']:
            if row['rule']=='max_depth_diameter':assert row['measured']>row['threshold']
            else:assert row['measured']<row['threshold']
    check_mixed(mixed)
    assert 'min_bottom_mm' not in rows[-2]['args'] and rows[-3]['args']['min_bottom_mm']==4
    check_levels(clear)
    assert strict['samples']==mixed['samples']==clear['samples'] and mixed['comparison_epsilon']==1e-9


def test_strict_preview_and_legacy_coercion(monkeypatch):
    from mcp_server.server import app, client

    assert set(MODEL_TOOLS + WORKFLOW_TOOLS) <= STRICT_TOOLS
    assert {'create_drilled_hole', 'create_plane_sketch', 'preview_operation'} <= STRICT_TOOLS
    calls = []

    async def record(op, params):
        calls.append((op, params))
        return {'ok': True, 'data': {}}

    async def run():
        monkeypatch.setattr(client, 'call', record)
        work = '1' * 32
        params = dict(ref='block', suppressed='true')
        assert not (await app.call_tool('suppress_ref', dict(work=work, **params))).isError
        assert calls == [('suppress_ref', dict(work=work, ref='block', suppressed=True))]
        preview = dict(work=work, ops=[dict(op='suppress_ref', params=params)])
        error = await app.call_tool('preview_operation', preview)
        assert error.structuredContent['error']['code'] == 'BAD_REQUEST' and len(calls) == 1
        params['suppressed'] = True
        assert not (await app.call_tool('preview_operation', preview)).isError
        assert calls[1:] == [('preview_operation', preview)]

    asyncio.run(run())


def test_reference_evidence():
    counts = Counter()
    indexed = {}
    with zipfile.ZipFile(ROOT/'docs/evidence-20261219.zip') as bundle:
        checks = json.loads(bundle.read('sha256.json'))
        assert set(checks) == set(bundle.namelist()) - {'sha256.json'}
        for name, digest in checks.items():
            content = bundle.read(name)
            assert hashlib.sha256(content).hexdigest() == digest, name
            if name.endswith('.csv'):
                rows = list(csv.reader(content.decode('utf-8-sig').splitlines()))[1:]
            if not name.endswith('.jsonl'):
                continue
            for number, line in enumerate(content.splitlines(), 1):
                record = json.loads(line)
                tool, reply = record['tool'], record['reply']
                counts[tool, reply['ok']] += 1
                if reply['ok']:
                    indexed[name, number] = tool, reply['id']
                    if tool in STRICT_TOOLS:
                        MODELS[tool].model_validate_json(json.dumps(record['args']), strict=True)
                    else:
                        MODELS[tool].model_validate(record['args'])
    assert len(rows) == len({row[0] for row in rows}) == 180
    assert len(indexed) == 2218 and sum(counts.values()) == 2443
    for tool, _, successes, errors, log, trace, number, rid in rows:
        assert log in checks and indexed[trace, int(number)] == (tool, rid)
        assert counts[tool, True] == int(successes) > 0 and counts[tool, False] == int(errors)


def test_compact_stdio(tmp_path, monkeypatch):
    async def run():
        async with FakeBridge() as bridge:
            monkeypatch.setenv('APPDATA', str(tmp_path))
            folder = tmp_path/'nx-ai-bridge'
            folder.mkdir()
            (folder/'token').write_text(bridge.token)
            async with session(bridge.port, mode='compact') as s:
                tools = (await s.list_tools()).tools
                table = {t.name: t.inputSchema for t in tools}
                assert set(table) == {'nx_find', 'nx_call', 'nx_status', 'request_status', 'cancel_request'}
                assert set(table['nx_call']['properties']['name']['enum']) == set(MODELS)
                full = json.loads((ROOT/'docs/tools.json').read_text('utf8'))
                compact = [t.model_dump(mode='json', exclude_none=True) for t in tools]
                def size(data):
                    return len(json.dumps(data, separators=(',', ':'), ensure_ascii=False).encode())
                assert size(compact) < .05 * size(full)
                find = await s.call_tool('nx_find', {'query':'钻孔'})
                assert find.structuredContent['matches']
                spec = await s.call_tool('nx_find', {'query':'create_block'})
                assert spec.structuredContent == next(t for t in full if t['name']=='create_block')
                for name, args in [('nx_call', {}), ('sys.status', {}), ('create_block', dict(BLOCK, extra=1, work='1'*32)),
                                   ('batch', dict(work='1'*32,ops=[dict(op='save_as', params={})]))]:
                    assert (await s.call_tool('nx_call', dict(name=name, arguments=args))).isError
                assert not bridge.requests
                call = await s.call_tool('nx_call', dict(name='create_block', arguments=dict(BLOCK,work='1'*32)))
                assert call.structuredContent['error']['code'] == 'REF_EXISTS' and bridge.requests == ['create_block']
    asyncio.run(run())


def test_pending_local_call_times_out_before_sending():
    async def run():
        async with FakeBridge() as bridge:
            async with bridge.client.lock:
                response = await bridge.client.call('create_block', timeout=.02)
                assert response['error']['code'] == 'BRIDGE_BUSY' and not bridge.requests
                assert (await bridge.client.call('sys.ping'))['ok']
            scope = DEADLINE.set(monotonic() - 1)
            try:
                assert (await bridge.client.call('save_as'))['error']['code']=='BRIDGE_BUSY'
                assert bridge.requests == ['sys.ping']
            finally:
                DEADLINE.reset(scope)
    asyncio.run(run())


def test_solver_budget(monkeypatch):
    async def run():
        async with FakeBridge() as bridge:
            async def inspect(rid, envelope, deadline):
                assert TIMEOUTS['solver'] < deadline-monotonic() <= TIMEOUTS['solve'] < TIMEOUTS['host']
                return {'id':rid, 'ok':True, 'data':{}}
            monkeypatch.setattr(bridge.client, '_send', inspect)
            for op in SOLVES:
                await bridge.client.call(op)
    asyncio.run(run())
