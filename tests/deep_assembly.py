"""NX 1926 positioning overrides. Only change new test assemblies."""
import asyncio
import math
from pathlib import Path

from acceptance import BLOCK, Trial, session


def read_paths(items, depth):
    roots={e['legacy_ref']:e for e in items if not e['parent_ref']}
    assert set(roots)=={'anchor','slide','control'}
    paths={}
    for name,root in roots.items():
        chain=[root]
        for _ in range(depth):
            child,=[e for e in items if e['parent_ref']==chain[-1]['ref']]
            assert child['occurrence_path'].startswith(chain[-1]['occurrence_path']+'/')
            chain.append(child)
        assert chain[-1]['legacy_ref']=='leaf'
        paths[name]=chain
    assert len({e['occurrence_path'] for e in items})==len(items)==3*(depth+1)
    return paths


def positions(paths):
    return {k:[e['world_point'] for e in chain] for k,chain in paths.items()}


def verify_distance(report, depth, gap, fixed):
    assert not report['conflicts']
    value,=report['nested_distances']
    assert value['normal_error']<1e-7 and abs(value['plane_distance_mm']-gap)<1e-5
    assert value['expected_mm']==gap and value['fixed_depths']==[1,1]
    assert all(len(path.split('/'))==depth+2 for path in value['occurrence_paths'])
    assert all(path.rsplit('/',1)[0]==driver for path,driver in zip(value['occurrence_paths'],value['driver_paths']))
    assert len(set(value['driver_paths']))==2
    relations={r['ref']:r for r in report['constraints']}
    assert relations[fixed]['kind']=='fix' and relations[fixed]['status']=='solved'
    assert relations[fixed]['occurrence_paths']==value['driver_paths'][:1]
    assert relations[value['ref']]['occurrence_paths']==value['driver_paths']


async def example(s,depth):
    t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
    file=lambda key:t.prefix+'_'+key+'.prt'
    originals={}
    async def save(key):
        path=Path((await c('save_as',filename=file(key)))['path'])
        originals[path]=path.read_bytes()
        return path.name
    await c('create_block',**BLOCK);base=await save('plate')
    await c('new_part',filename=file('tmp0'))
    await c('add_component',ref='leaf',filename=base,origin=[10,20,3])
    await c('add_constraint',ref='leaf',kind='fix');sub=await save('unit')
    for i in range(1,depth):
        await c('new_part',filename=file('tmp'+str(i)))
        await c('add_component',ref='carrier',filename=sub,origin=[2,5,1])
        if i>1:await c('add_constraint',ref='carrier',kind='fix')
        sub=await save('box'+str(i))
    await c('new_part',filename=file('parent'))
    for name,x in [('anchor',0),('slide',150),('control',350)]:
        await c('add_component',ref=name,filename=sub,origin=[0,0,0])
        await c('transform_component',ref=name,translation=[100,200+x,0],angle_deg=90)
    await c('save_as',filename=file('start'))

    async def tree():
        return read_paths((await c('query_geometry',kind='component_occurrence'))['entities'],depth)
    async def check(gap):
        paths=await tree()
        coords=positions(paths)
        assert coords['control']==original['control'] and coords['anchor']==original['anchor']
        assert coords['slide'][:-2]==original['slide'][:-2]
        for j in (-1,-2):
            expected=original['slide'][j].copy();expected[1]+=gap-50
            assert math.dist(coords['slide'][j],expected)<1e-5,(coords,expected)
        args=dict(first=paths['anchor'][-1]['occurrence_path'],second=paths['slide'][-1]['ref'])
        assert abs((await c('check_clearance',**args))['distance_mm']-gap)<1e-5
        if gap>0:assert not (await c('check_interference',**args))['overlap']
        return paths
    async def pair(kind='distance',gap=12):
        paths=await tree();left,right=paths['anchor'][-1],paths['slide'][-1]
        faces=(await c('query_geometry',kind='occurrence_face'))['entities']
        def face(owner,sign):
            item,=[x for x in faces if x['occurrence_path']==owner['occurrence_path'] and x['normal'][1]*sign>.999]
            return item['ref']
        return dict(component_a=left['occurrence_path'],component_b=right['ref'],entity_a=face(left,1),
                    entity_b=face(right,1 if kind=='align' else -1),kind=kind,offset_mm=gap,angle_deg=0,
                    direction='same' if kind=='align' else 'opposite',reference_coordinate_system='assembly',fix_reference=True)
    async def pristine():
        assert not (await c('analyze_constraint_conflicts'))['constraints']
        assert positions(await check(50))==original
    async def protected():
        parts=(await c('list_parts'))['parts']
        assert not any(p['modified'] for p in parts if Path(p['path']) in originals)
        assert all(p.read_bytes()==value for p,value in originals.items())
        print('PASS unchanged shared prototypes on disk and in NX',depth,len(originals),flush=True)

    paths=await tree();original=positions(paths);await check(50)
    moving=paths['slide'][-2];target=moving['occurrence_path']
    for bad,code in [(target+'/Bad','REFERENCE_STALE'),(paths['slide'][-1]['ref'],'HAS_DEPENDENTS')]:
        assert (await c('transform_component',ref=bad,translation=[1,0,0],failure=code))['rollback']=='succeeded'
    move=(await c('transform_component',ref=target,translation=[1,2,3],angle_deg=90))['detail'];rid=t.id
    x,y,z=moving['world_point'];assert math.dist(move['component']['position'],[1-y,x+2,z+3])<1e-6
    await c('resolve_entity',ref=moving['ref'],failure='REFERENCE_STALE')
    assert positions(await tree())['control']==original['control']
    await c('undo',request_id=rid);await pristine()
    fix=(await c('add_constraint',ref=target,kind='fix'))['detail'];rid=t.id
    assert fix['occurrence_path']==target and (await tree())['slide'][-2]['geometric_size']['component']['is_fixed']
    await c('undo',request_id=rid);await pristine()
    params=await pair()
    for args,code in [(dict(params,entity_b=params['entity_a']),'REFERENCE_STALE'),
                      (dict(params,fix_reference=False),'API_UNVERIFIED'),(dict(params,angle_deg=1),'GEOMETRY_INVALID')]:
        err=await c('add_assembly_constraint',ref='bad',**args,failure=code)
        assert err['rollback']=='succeeded';await pristine()
    print('PASS deep transform, fix, wrong branch and guarded rollback',depth,flush=True)
    for kind in ('mate','align'):
        report=(await c('add_assembly_constraint',ref='zero',**await pair(kind,0)))['detail'];rid=t.id
        verify_distance(report,depth,0,report['reference_fix']['ref'])
        if kind=='mate':await check(0)
        await c('undo',request_id=rid);await pristine()
    print('PASS nested mate and align, reference fixed before solve, undo',depth,flush=True)
    params=await pair()
    report=(await c('add_assembly_constraint',ref='spacing',**params))['detail'];rid=t.id
    fix=report['reference_fix'];assert fix['created'] and fix['is_fixed']
    verify_distance(report,depth,12,fix['ref']);await check(12);await protected()
    await c('undo',request_id=rid);await pristine()
    plan=await c('preview_workflow',steps=[dict(op='add_assembly_constraint',params=dict(ref='spacing',**await pair()))])
    await pristine()
    wid=dict(workflow_id=plan['workflow_id']);assert (await c('execute_workflow',**wid))['stage']=='completed'
    output,=(await c('collect_workflow_evidence',**wid))['outputs'];report=output['data']['detail']
    fixed=report['reference_fix']['ref'];verify_distance(report,depth,12,fixed);await check(12)
    before=await c('analyze_constraint_conflicts')
    for op,options in [('transform_component',dict(translation=[1,0,0])),('replace_component',dict(filename=base)),('remove_component',{})]:
        assert (await c(op,ref='slide',**options,failure='HAS_DEPENDENTS'))['rollback']=='succeeded'
    assert before==await c('analyze_constraint_conflicts')
    err=await c('add_assembly_constraint',ref='conflict',**await pair(gap=20),failure='CONSTRAINT_CONFLICT')
    assert err['rollback']=='succeeded' and before==await c('analyze_constraint_conflicts')
    await check(12);await protected()
    name=file('solved');await c('save_as',filename=name);await c('reopen_part',filename=name)
    report=(await c('solve_assembly'))['detail'];verify_distance(report,depth,12,fixed)
    await check(12);await protected()
    assert (await c('create_bom'))['rows'][0]['quantity']==3
    hidden=(await c('suppress_assembly_constraint',ref='spacing',suppressed=True))['detail']
    assert next(r for r in hidden['constraints'] if r['ref']=='spacing')['status']=='suppressed'
    restored=(await c('suppress_assembly_constraint',ref='spacing',suppressed=False))['detail']
    verify_distance(restored,depth,12,fixed)
    await c('delete_assembly_constraint',ref='spacing')
    assert [r['ref'] for r in (await c('analyze_constraint_conflicts'))['constraints']]==[fixed]
    await c('delete_assembly_constraint',ref=fixed)
    assert not (await c('analyze_constraint_conflicts'))['constraints']
    await protected()
    print('PASS parent dependency guards, suppression, restore and separate deletion',depth,flush=True)
    await c('save_as',filename=file('checked'))
    print('PASS independent floating branches, 50 to 12 mm, 20 mm conflict, workflow and reopen',depth,flush=True)


async def mixed(s):
    t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
    file=lambda key:t.prefix+'_'+key+'.prt'
    await c('create_block',**BLOCK);await c('save_as',filename=file('base'))
    await c('new_part',filename=file('tmp1'))
    for name,x in [('leaf',0),('other',200)]:
        await c('add_component',ref=name,filename=file('base'),origin=[x,0,0])
    await c('save_as',filename=file('sub'))
    await c('new_part',filename=file('tmp2'))
    await c('add_component',ref='anchor',filename=file('base'),origin=[0,0,0])
    await c('add_constraint',ref='anchor',kind='fix')
    await c('add_component',ref='box',filename=file('sub'),origin=[150,0,0])
    await c('save_as',filename=file('parent'))
    faces=(await c('query_geometry',kind='occurrence_face'))['entities']
    def face(name,sign):return next(e for e in faces if e['legacy_ref']==name and e['normal'][0]*sign>.999)
    a,b=face('anchor',1),face('leaf',-1)
    args=dict(component_a='anchor',component_b=b['occurrence_path'],entity_a=a['ref'],entity_b=b['ref'],
              kind='distance',offset_mm=12,angle_deg=0,direction='opposite',reference_coordinate_system='assembly',fix_reference=True)
    data=(await c('add_assembly_constraint',ref='seat',**args))['detail']
    assert not data['reference_fix']['created'] and data['reference_fix']['is_fixed'] and len(data['constraints'])==2
    assert data['nested_distances'][0]['fixed_depths']==[0,0]
    await c('save_as',filename=file('mixed'));await c('reopen_part',filename=file('mixed'))
    solved=(await c('solve_assembly'))['detail']
    assert not solved['conflicts'] and abs(solved['nested_distances'][0]['plane_distance_mm']-12)<1e-5
    nodes={e['legacy_ref']:e for e in (await c('query_geometry',kind='component_occurrence'))['entities']}
    assert nodes['other']['world_point']==[350,0,0] and nodes['box']['world_point']==[150,0,0]
    assert abs((await c('check_clearance',first='anchor',second=nodes['leaf']['occurrence_path']))['distance_mm']-12)<1e-5
    await c('save_as',filename=file('checked'))
    print('PASS mixed depths, reused fixed anchor, floating leaf and unaffected sibling',flush=True)


async def run():
    async with session() as s:
        for depth in (2,5):await example(s,depth)
        await mixed(s)


if __name__=='__main__':asyncio.run(run())
