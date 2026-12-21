"""Model-plan acceptance. Uses only independent controlled output parts."""
import asyncio
from pathlib import Path
from acceptance import Trial, session


def sample(kind='plate',**features):
    numbers=dict(l=100,w=60,h=20,zero=0,d=6,head=12,x=20,y=30,b=50,c=80,depth=8,cb=3,tip=118,angle=90,n=4,small=2,tap=5,pitch=1)
    stock=dict(kind=kind,length='l',width='w',height='h') if kind=='plate' else dict(kind=kind,diameter='l',height='h')
    return dict(units='mm',scale='unknown',part_name='测试件',version='A',views=[dict(direction='Top',visible_contours=['外轮廓'])],
                coordinate_system='absolute',datum_plane='XY',stock=stock,unknown_dimensions=[],assumptions_to_confirm=[],
                dimensions={k:dict(value=v,source='explicit',confidence=1,evidence='验收件 '+k) for k,v in numbers.items()},**features)


async def run():
    async with session() as s:
        t=Trial(s)
        c=t.call
        await t.start()
        print(t.log)
        plane=dict(ref='sk',origin=[0,0,40],x_axis=[1,0,0],y_axis=[0,.8,.6],constrain_axes=True,
                   points=[[0,0],[20,0],[20,10],[0,10],[0,0]])
        issue=await c('create_plane_sketch',**dict(plane,y_axis=[1,0,0]),failure='GEOMETRY_INVALID')
        assert issue['rollback']=='succeeded'
        state=(await c('create_plane_sketch',**plane))['feature']['sketch']
        assert [state[k] for k in ('horizontal','vertical','coincident','degrees_of_freedom')]==[2,2,4,4]
        await c('create_extrude',sketch='sk',height=5,ref='ex')
        await t.volume(1000)
        assert all(abs(a-b)<1e-5 for a,b in zip((await c('bbox'))['size'],[20,11,10]))
        print('PASS plane sketch')
        await c('new_part',filename=t.prefix+'_drill.prt')
        holes=[dict(kind='blind',ref='blind',x='x',y='y',diameter='d',depth='depth',tip_angle='tip'),
               dict(kind='counterbore',ref='cbore',x='b',y='y',diameter='d',recess_diameter='head',recess_depth='cb'),
               dict(kind='countersink',ref='csink',x='c',y='y',diameter='d',recess_diameter='head',included_angle='angle')]
        bad=sample(pockets=[dict(ref='cut',x='x',y='y',length='x',width='head',depth='cb'),
                            dict(ref='cut2',x='y',y='y',length='x',width='head',depth='cb')])
        issue=await c('preview_model_plan',spec=bad,failure='MODEL_MISMATCH')
        assert issue['rollback']=='succeeded' and not (await c('get_expressions'))['expressions']
        spec=sample(holes=holes)
        assert (await c('validate_model_spec',spec=spec))['valid']
        assert len((await c('create_model_plan',spec=spec))['sequence'])==4
        await c('preview_model_plan',spec=dict(spec,unknown_dimensions=['一个尺寸']),failure='SPEC_UNCONFIRMED')
        async def make(spec):
            preview=await c('preview_model_plan',spec=spec)
            assert preview['rollback']=='succeeded' and preview['plan']['expected']['mass_kg']>0
            assert not (await c('list_bodies'))['bodies']
            args=dict(preview_id=preview['preview_id'])
            await c('apply_model_plan',spec=dict(spec,version='B'),**args,failure='WORKFLOW_CONTEXT_CHANGED')
            made=await c('apply_model_plan',spec=spec,**args)
            assert made['comparison']['matches'],made['comparison']
            assert Path(made['screenshot']['path']).read_bytes().startswith(b'\x89PNG')
            assert (await c('request_status',request_id=t.id))['state']=='completed'
            return made
        drilled=await make(spec)
        assert len(drilled['model']['holes'])==3
        await t.volume(118258.27669942)
        part=t.prefix+'_drilled.prt'
        await c('save_as',filename=part)
        await c('reopen_part',filename=part)
        assert (await c('compare_model_to_spec',spec=spec))['matches']
        await c('set_expression',name='blind_d',value=7)
        assert not (await c('compare_model_to_spec',spec=spec))['matches']
        print('PASS drilled plate, preview rollback, comparison and reopen')
        await c('new_part',filename=t.prefix+'_paired.prt')
        pair=sample(holes=[dict(holes[0],ref='left'),dict(holes[0],ref='right',x='c',depth='n')])
        original=await make(pair)
        saved=t.prefix+'_paired_done.prt';await c('save_as',filename=saved);await c('reopen_part',filename=saved)
        assert (await c('compare_model_to_spec',spec=pair))['matches']
        swap=dict(pair,holes=[dict(pair['holes'][0],depth='n'),dict(pair['holes'][1],depth='depth')])
        diff=await c('compare_model_to_spec',spec=swap)
        assert not diff['matches'] and {d['field'] for d in diff['differences']}=={'left.depth_mm','right.depth_mm'}
        await t.volume(original['comparison']['expected']['volume_mm3'])
        print('PASS swapped blind depths, identical volume and bounds',diff['differences'])
        for key,item in [
            ('draft',sample(draft_angle='small')),
            ('thread',sample(holes=[dict(kind='through',ref='tap',x='b',y='y',diameter='tap')],
                             threads=[dict(ref='thread',hole='tap',designation='M6 x 1.0',pitch='pitch',depth='depth')])),
            ('flange',sample('flange',holes=[dict(kind='bolt_circle',ref='bolt',x='zero',y='zero',pitch_diameter='w',diameter='d',count='n',start_angle='zero')])),
            ('shaft',sample('shaft')),
            ('slot',sample(slots=[dict(ref='slot',x='b',y='y',length='y',width='depth',depth='h')])),
            ('shell',sample(shell_wall='cb')),
            ('corners',sample(chamfers=[dict(ref='ch',edge='min_min',size='small')],fillets=[dict(ref='rounding',edge='max_max',size='n')])),
            ('machined',sample(pockets=[dict(ref='pocket',x='x',y='x',length='x',width='head',depth='cb')],
                               steps=[dict(ref='step',x='zero',y='zero',length='head',width='w',depth='n')],
                               ribs=[dict(ref='rib',x='b',y='x',length='x',width='n',depth='depth')]))]:
            await c('new_part',filename=t.prefix+'_'+key+'.prt')
            await make(item)
            await c('save_as',filename=t.prefix+'_'+key+'_done.prt')
            if key=='thread':
                await c('reopen_part',filename=t.prefix+'_'+key+'_done.prt')
                before=await c('get_expressions')
                assert (await c('compare_model_to_spec',spec=item))['matches']
                assert (await c('compare_model_to_spec',spec=item))['matches']
                assert before==await c('get_expressions')
            print('PASS',key)


if __name__=='__main__':
    asyncio.run(run())
