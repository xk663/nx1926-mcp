"""NX 1926 periodic loft, third guide, endpoint continuity and trimmed face intersections."""
import asyncio
import math
from pathlib import Path

from acceptance import Trial, session


def ring(radius, z):
    return [[radius*math.cos(i*math.pi/4), radius*math.sin(i*math.pi/4), z] for i in range(8)]


def volume(radius):
    # Independent three-point Gauss integral of x dy - y dx over one of eight equal spans.
    p = ring(20, 0)[:4]
    def area(t):
        basis = [(1-t)**3, 3*t**3-6*t*t+4, -3*t**3+3*t*t+3*t+1, t**3]
        deriv = [-3*(1-t)**2, 9*t*t-12*t, -9*t*t+6*t+3, 3*t*t]
        def dot(weights, axis):
            return sum(v[axis]*w/6 for v, w in zip(p, weights))
        return (dot(basis, 0)*dot(deriv, 1)-dot(basis, 1)*dot(deriv, 0))/2
    s = math.sqrt(.6)/2
    base = 8*(5*area(.5-s)+8*area(.5)+5*area(.5+s))/18
    return base*10*(1+radius/20+(radius/20)**2)


def healthy(report, solid):
    assert report['face_face_checked'] and not report['face_face_intersections']
    assert report['healthy'] and report['valid_solid'] is solid and not report['self_intersections']
    if solid:
        assert report['open_edges'] == 0


def verify_loft(data, radius):
    assert data['closed'] and data['ref'] == 'vase'
    assert abs(data['expected_volume_mm3']-volume(radius)) < 1e-6
    assert abs(data['volume_mm3']-volume(radius)) < .01


async def periodic(t):
    c = t.call
    bad = ring(20, 0)
    bad[-1][2] = 1
    assert (await c('create_spline_curve', ref='bad', poles=bad, closed=True,
                    failure='GEOMETRY_INVALID'))['rollback'] == 'succeeded'
    for name, radius, z in [('base',20,0), ('rim',10,30), ('flipped',10,30)]:
        points = ring(radius,z)
        if name == 'flipped':
            points.reverse()
        feature = (await c('create_spline_curve', ref=name, poles=points, closed=True))['feature']
        assert feature['spline']['closed'] and len(feature['spline']['poles']) == 8
    args = dict(ref='vase', sections=['base','rim'])
    err = await c('create_lofted_body', ref='bad', sections=['base','flipped'], failure='GEOMETRY_INVALID')
    assert err['rollback']=='succeeded' and not (await c('list_bodies'))['bodies']
    result = await c('create_lofted_body', **args)
    healthy(result['health'], True)
    verify_loft(result['profile_check'], 10)
    await c('undo', request_id=t.id)
    assert not (await c('list_bodies'))['bodies']
    plan = await c('preview_workflow', steps=[dict(op='create_lofted_body', params=args)])
    wid = dict(workflow_id=plan['workflow_id'])
    assert not plan['executed'] and (await c('execute_workflow', **wid))['stage']=='completed'
    output, = (await c('collect_workflow_evidence', **wid))['outputs']
    verify_loft(output['data']['profile_check'], 10)
    distorted = ring(10, 30)
    distorted[0][0] += 1
    err = await c('edit_spline_curve', ref='rim', poles=distorted, failure='GEOMETRY_INVALID')
    assert err['rollback']=='succeeded'
    await t.volume(volume(10))
    check, = (await c('edit_spline_curve', ref='rim', poles=ring(12,30)))['profile_checks']
    verify_loft(check, 12)
    healthy(check['health'], True)
    name = t.prefix+'_periodic.prt'
    await c('save_as', filename=name)
    await c('reopen_part', filename=name)
    await t.volume(volume(12))
    assert (await c('get_feature', ref='rim'))['spline']['closed']
    body, = (await c('query_geometry', kind='body'))['entities']
    healthy(await c('check_solid_validity', ref=body['ref']), True)
    step, imported = t.prefix+'_closed.stp', t.prefix+'_back.prt'
    await c('export_step', filename=step)
    await c('import_step', source=step, filename=imported)
    if Path((await c('nx_status'))['part']['path']).name != imported:
        await c('open_part', filename=imported)
    actual = await t.volume(volume(12), .1)
    body, = (await c('query_geometry', kind='body'))['entities']
    healthy(await c('check_solid_validity', ref=body['ref']), True)
    print('PASS periodic loft, rollback, undo, workflow, associative edit, reopen and STEP', actual, flush=True)


def verify_rails(data):
    assert data['samples_per_curve'] == 33 and data['tolerance_mm'] == .001
    assert [r['ref'] for r in data['curves']] == ['arch','left','right','middle']
    assert all(0 <= r['max_sampled_gap_mm'] <= .001 for r in data['curves'])
    return data['area_mm2']


async def rails(t):
    c = t.call
    def middle(z):
        return [[15,0,6],[15,10,z],[15,20,z],[15,30,6]]
    for name, points in [('arch',[[0,0,0],[10,0,8],[20,0,8],[30,0,0]]),
                         ('left', [[0,y,0] for y in (0,10,20,30)]), ('right', [[30,y,0] for y in (0,10,20,30)]),
                         ('wrong', [[12,y,8] for y in (0,10,20,30)]), ('middle', middle(10))]:
        await c('create_spline_curve', ref=name, poles=points)
    args = dict(ref='sweep', profile='arch', guide='left', second_guide='right', third_guide='middle')
    for bad in (dict(third_guide='wrong'), dict(third_guide='right'), dict(second_guide=None)):
        err = await c('create_swept_surface', **(args|bad), failure='GEOMETRY_INVALID')
        assert err['rollback']=='succeeded' and not (await c('list_bodies'))['bodies']
    plan = await c('preview_workflow', steps=[dict(op='create_swept_surface', params=args)])
    wid = dict(workflow_id=plan['workflow_id'])
    assert not plan['executed'] and (await c('execute_workflow', **wid))['stage']=='completed'
    output, = (await c('collect_workflow_evidence', **wid))['outputs']
    result = output['data']
    healthy(result['health'], False)
    area = verify_rails(result['profile_check'])
    assert abs(area-1062.312)<.01
    updated, = (await c('edit_spline_curve', ref='middle', poles=middle(14)))['profile_checks']
    changed = verify_rails(updated)
    assert changed>area+1
    name = t.prefix+'_rails.prt'
    await c('save_as', filename=name)
    await c('reopen_part', filename=name)
    face, = (await c('list_faces'))['entities']
    sample = await c('analyze_surface', ref=face['ref'])
    assert abs(sample['measurement']['area_mm2']-changed)<.001
    assert math.dist(sample['point'],[15,15,12])<.001, sample['point']
    print('PASS three guides, wrong starts, workflow, middle rail edit and reopen', area, changed, flush=True)


def verify_samples(report, count):
    samples = report['samples']
    assert report['includes_endpoints'] and report['sample_count']==len(samples)==count
    assert [samples[0]['parameter'],samples[-1]['parameter']]==report['parameter_range']
    assert all(s['fraction']==i/(count-1) for i,s in enumerate(samples))
    assert all(a['parameter']<b['parameter'] for a,b in zip(samples,samples[1:]))
    assert report['max_gap_mm']==max(s['gap_mm'] for s in samples)
    assert report['max_angle_deg']==max(s['angle_deg'] for s in samples)
    assert report['sampled_g0'] and not report['sampled_g1'] and not report['sampled_g2']
    assert report['max_curvature_jump_per_mm'] is None


async def endpoints(t):
    c = t.call
    for name,y in [('below',-10),('joint',0),('above',10)]:
        await c('create_spline_curve', ref=name, poles=[[x,y,.2 if y>0 and x==0 else 0] for x in (0,10,20,30)])
    for name,pair in [('flat',['below','joint']),('ramp',['joint','above'])]:
        await c('create_through_curves_surface', ref=name, sections=pair)
    sewn = await c('sew_surfaces', ref='seam', sheets=['flat','ramp'], tolerance_mm=.001)
    healthy(sewn['health'], False)
    edges = (await c('query_geometry', kind='edge'))['entities']
    edge, = [e for e in edges if e['parent_ref']==sewn['health']['entity']['ref'] and len(e['geometric_size']['adjacent_faces'])==2]
    limits = dict(gap_mm=.001, angle_deg=1, curvature_per_mm=.001)
    before = (await c('collect_model_evidence'))['checkpoint']
    result = await c('analyze_continuity', edge=edge['ref'], **limits)
    verify_samples(result, 129)
    assert abs(result['max_angle_deg']-math.degrees(math.atan(.02)))<1e-5
    assert max(s['angle_deg'] for s in result['samples'][16:-1:16])<1
    assert abs(min(result['samples'],key=lambda s:s['point'][0])['angle_deg']-result['max_angle_deg'])<1e-6
    for count in (3,1025):
        verify_samples(await c('analyze_continuity', edge=edge['ref'], samples=count, **limits), count)
    free = next(e for e in edges if len(e['geometric_size']['adjacent_faces'])==1)
    await c('analyze_continuity', edge=free['ref'], **limits, failure='GEOMETRY_INVALID')
    assert (await c('collect_model_evidence'))['checkpoint']==before
    await c('save_as', filename=t.prefix+'_endpoint.prt')
    await c('new_part', filename=t.prefix+'_circle.prt')
    await c('create_cylinder', ref='round', origin=[0,0,0], diameter=20, height=10)
    circle = next(e for e in (await c('query_geometry', kind='edge'))['entities'] if e['geometric_size']['full_circle'])
    result = await c('analyze_continuity', edge=circle['ref'], samples=7, **limits)
    verify_samples(result, 7)
    assert math.dist(result['samples'][0]['point'],result['samples'][-1]['point'])<1e-6
    assert all(abs(s['angle_deg']-90)<1e-6 for s in result['samples'])
    await c('save_as', filename=t.prefix+'_round.prt')
    print('PASS endpoint-only threshold violation vs legacy seven points, 3/129/1025 samples, full circle and read-only check', flush=True)


def verify_cut(report):
    assert report['tested_pairs']==1 and report['crossing_pairs']==1
    cut, = report['pairs']
    assert cut['kind']=='crossing' and cut['distance_mm']<1e-7
    assert abs(cut['crossing_point'][0]-15)<1e-6 and 5<cut['crossing_point'][1]<25
    ends = sorted(cut['boundary_points'],key=lambda p:p[1])
    assert len(ends)==2 and all(math.dist(x,y)<1e-6 for x,y in zip(ends,[[15,5,0],[15,25,0]]))


async def intersections(t):
    c = t.call
    async def sheet(name, make):
        pair = [name+'A',name+'B']
        for i,ref in enumerate(pair):
            await c('create_spline_curve',ref=ref,poles=[make(i,j) for j in range(4)])
        await c('create_through_curves_surface', ref=name, sections=pair)
    await sheet('floorSheet', lambda i,j:[10*j,30*i,0])
    await sheet('upright', lambda i,j:[15,5+20*i,10*j-15])
    await sheet('offset', lambda i,j:[10*j,30*i,.0001])
    await sheet('overlap', lambda i,j:[15+10*j,30*i,0])
    await sheet('touch', lambda i,j:[30+10*j,30*i,0])
    await c('create_block',ref='post',origin=[5,5,-5],size=[10,10,10])
    await c('create_sphere',ref='removeMe',center=[20,20,0],diameter=6)
    request = t.id
    current = {e['source_feature']:e['ref'] for e in (await c('query_geometry',kind='body'))['entities']}
    await c('analyze_face_intersections',first=current['floorSheet'],second=current['overlap'])
    await c('undo',request_id=request)
    assert len((await c('list_bodies'))['bodies'])==6
    await c('create_sphere',ref='ball',center=[20,20,0],diameter=8)
    await c('save_as',filename=t.prefix+'_pairs.prt')
    await c('reopen_part',filename=t.prefix+'_pairs.prt')
    before = await c('collect_model_evidence')
    names = {e['source_feature']:e['ref'] for e in before['bodies']}
    faces = {e['ref']:e['parent_ref'] for e in (await c('list_faces'))['entities']}
    async def compare(name, reverse=False, **kwargs):
        first,second = names['floorSheet'],names[name]
        if reverse:
            first,second = second,first
        data = await c('analyze_face_intersections', first=first, second=second, **kwargs)
        assert data['tested_pairs']==math.prod(data['face_counts'])
        assert all(faces[p['first']]==first and faces[p['second']]==second for p in data['pairs'])
        return data
    verify_cut(await compare('upright'))
    verify_cut(await compare('upright',True))
    near = await compare('offset')
    assert near['near_pairs']==1 and abs(near['minimum_distance_mm']-.0001)<1e-8
    assert not (await compare('offset',tolerance_mm=.00001))['pairs']
    for name in ('overlap','touch'):
        report = await compare(name)
        assert report['contact_or_overlap_pairs']==1 and not report['crossing_pairs']
    post = await compare('post')
    assert post['tested_pairs']==6 and post['crossing_pairs']==4 and len(post['pairs'])==4
    sphere = await compare('ball')
    assert sphere['crossing_pairs'] and not sphere['pairs'][0]['boundary_points']
    disjoint = await c('analyze_face_intersections', first=names['ball'], second=names['post'])
    assert disjoint['minimum_distance_mm']>3 and not disjoint['pairs']
    await c('analyze_face_intersections', first=names['ball'], second=names['ball'], failure='GEOMETRY_INVALID')
    assert before['checkpoint']==(await c('collect_model_evidence'))['checkpoint']
    assert not (await c('nx_status'))['part']['modified']
    print('PASS trimmed surface crossings, contacts, near miss, closed intersection and six-pair traversal', flush=True)


async def folded(t):
    c = t.call
    for i,(x,z) in enumerate(((0,0),(30,30),(0,30),(30,0))):
        await c('create_spline_curve',ref=f'line{i}',poles=[[x,y,z] for y in (0,10,20,30)])
    sheets = ['sideA','bridge','sideB']
    for i,ref in enumerate(sheets):
        sheet = await c('create_through_curves_surface',ref=ref,sections=[f'line{i}',f'line{i+1}'])
        healthy(sheet['health'], False)
    before = await c('collect_model_evidence')
    failed = await c('sew_surfaces',ref='fold',sheets=sheets,tolerance_mm=.001,failure='SURFACE_INVALID')
    assert failed['rollback']=='succeeded' and failed['face_face_checked'] and failed['intersecting_face_count']==2
    assert failed['consistency_fault_count']==failed['self_intersection_count']==0
    after = await c('collect_model_evidence')
    assert after['checkpoint']==before['checkpoint'] and len(after['bodies'])==3
    await c('save_as',filename=t.prefix+'_fold.prt')
    print('PASS same-body face-face fault, two crossing faces, clean consistency and self checks, rollback', flush=True)


async def run():
    async with session() as s:
        for case in (endpoints, intersections, folded, rails, periodic):
            trial = Trial(s)
            print(case.__name__, trial.log, flush=True)
            await trial.start()
            await case(trial)


if __name__=='__main__':
    asyncio.run(run())
