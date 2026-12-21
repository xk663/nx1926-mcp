import asyncio, math
from acceptance import session, Trial, BLOCK, HOLE

def check_levels(data, *, advice=(), risk=(), manual=()):
    expected={'建议':advice,'风险':risk,'需人工确认':manual}
    levels=data['levels'];findings=data['findings'];linked=[]
    assert levels.keys()==expected.keys()
    for level,rules in expected.items():
        assert sorted(row['rule'] for row in levels[level])==sorted(rules),levels
        for row in levels[level]:
            assert row['object_ref'] and row['suggestion']
            index=row['finding_index']
            if index is None:
                assert level!='风险'
                continue
            assert type(index) is int and index>=0 and level!='建议'
            linked.append(index);finding=findings[index]
            assert finding['severity']=='review' and finding['evidence']
            assert all(finding[k]==row[k] for k in ('object_ref','measured','threshold'))
            if finding['threshold_source'].startswith('user.'):
                assert finding['threshold_source']=='user.'+row['rule'] and level=='风险'
            if row['rule']=='min_web_mm':
                assert row['other_ref']==finding['evidence']['other']!=row['object_ref']
    assert sorted(linked)==list(range(len(findings)))


def check_mixed(data):
    check_levels(data,advice=['min_edge_mm'],risk=['min_web_mm'],manual=['min_bottom_mm'])
    samples={s['legacy_ref']:s for s in data['samples']}
    edge,=data['levels']['建议'];gap,=data['levels']['风险'];bottom,=data['levels']['需人工确认']
    assert edge['object_ref']==samples['head']['ref'] and abs(edge['measured']-2)<1e-9 and edge['threshold']==2
    assert {gap['object_ref'],gap['other_ref']}=={samples[r]['ref'] for r in ('head','seat')}
    assert abs(gap['measured']-2)<1e-9 and gap['threshold']==3
    assert bottom['object_ref']==samples['deep']['ref'] and bottom['threshold'] is None
    assert bottom['measured']==samples['deep']['bottom_web_mm'] and abs(bottom['measured']-(5-3/math.tan(math.radians(59))))<.001


async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        check_levels(await c('check_design_intent'),manual=['no_bodies'])
        await c('create_block',**BLOCK)
        limits=dict(min_edge_mm=20,max_depth_diameter=1,min_web_mm=2)
        blank=await c('check_manufacturability',**limits)
        check_levels(blank,manual=['no_bores']);assert not blank['samples']
        await c('create_hole',**HOLE)
        state=await c('collect_model_evidence')
        check_levels(await c('check_design_intent'))
        check_levels(await c('check_manufacturability',**limits),advice=['min_edge_mm','max_depth_diameter'])
        assert 'hole' in (await c('analyze_change_impact',expression='bore_d'))['features']
        baseline=(await c('compare_parts'))['snapshot_id']
        assert not (await c('compare_parts',baseline_id=baseline))['findings']
        result=await c('check_manufacturability',min_edge_mm=21,max_depth_diameter=.8,min_web_mm=2)
        check_levels(result,risk=['min_edge_mm','max_depth_diameter'])
        assert len(result['findings'])==2 and abs(result['samples'][0]['min_outer_web_mm']-20)<.01
        assert state['checkpoint']==(await c('collect_model_evidence'))['checkpoint']
        await c('set_expression',name='bore_d',value=24)
        assert (await c('compare_parts',baseline_id=baseline))['findings']
        await c('compare_assemblies',baseline_id=baseline,failure='BASELINE_NOT_FOUND')
        await c('save_as',filename=t.prefix+'.prt')
        await c('new_part',filename=t.prefix+'_asm.prt')
        base=(await c('compare_assemblies'))['snapshot_id']
        await c('add_component',ref='base',filename=t.prefix+'.prt',origin=[0,0,0])
        assert (await c('compare_assemblies',baseline_id=base))['findings']
        base=(await c('compare_drawings'))['snapshot_id']
        await c('create_sheet',sheet='Check',template='blank_a3')
        assert (await c('compare_drawings',baseline_id=base))['findings']
        await c('new_part',filename=t.prefix+'_intent.prt')
        await c('create_block',**BLOCK);await c('create_block',**dict(BLOCK,ref='copy'))
        cp=(await c('collect_model_evidence'))['checkpoint']
        duplicate=await c('check_design_intent')
        check_levels(duplicate,manual=['matching_body_signatures'])
        assert duplicate['bodies']==2 and len(set(duplicate['findings'][0]['evidence']))==2
        await c('check_manufacturability',**limits,failure='API_UNVERIFIED')
        assert cp==(await c('collect_model_evidence'))['checkpoint']
        await c('suppress_ref',ref='copy',suppressed=True)
        cp=(await c('collect_model_evidence'))['checkpoint']
        suppressed=await c('check_design_intent')
        check_levels(suppressed,advice=['suppressed_feature'])
        assert suppressed['bodies']==1 and suppressed['levels']['建议'][0]['object_ref']=='copy'
        assert cp==(await c('collect_model_evidence'))['checkpoint']
        print('PASS design review on empty part, matching bodies, suppressed feature and unsupported multi-body stock')
        await c('new_part',filename=t.prefix+'_dfm.prt');await c('create_block',**BLOCK)
        for ref,x,drill in [('deep',40,dict(kind='blind',depth=15,tip_angle=118)),('head',8,dict(kind='countersink',recess_diameter=12,included_angle=90)),('seat',22,dict(kind='counterbore',recess_diameter=12,recess_depth=4))]:
            await c('create_drilled_hole',target='plate',ref=ref,center=[x,30],diameter=6,expression=ref+'_d',drill=drill)
        name=t.prefix+'_dfm_saved.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
        limits=dict(min_edge_mm=3,min_web_mm=3,max_depth_diameter=10,min_bottom_mm=4)
        cp=(await c('collect_model_evidence'))['checkpoint']
        result=await c('check_manufacturability',**limits);print(result,flush=True)
        check_levels(result,risk=['min_edge_mm','min_web_mm','min_bottom_mm'])
        samples={s['legacy_ref']:s for s in result['samples']}
        assert abs(samples['deep']['bottom_web_mm']-(5-3/math.tan(math.radians(59))))<.001
        assert abs(samples['head']['min_outer_web_mm']-2)<.001 and samples['seat']['rim_diameter_mm']==12
        assert sorted(i['threshold_source'] for i in result['findings'])==['user.min_bottom_mm','user.min_edge_mm','user.min_web_mm']
        check_mixed(await c('check_manufacturability',min_edge_mm=2,min_web_mm=3,max_depth_diameter=10))
        check_levels(await c('check_manufacturability',min_edge_mm=1,min_web_mm=1,max_depth_diameter=10,min_bottom_mm=3))
        assert cp==(await c('collect_model_evidence'))['checkpoint']
        print('PASS all three review levels on reopened stock, four user limits, missing bottom threshold and read-only checkpoints')
        async def review(**changes):
            body,=(await c('query_geometry',kind='body'))['entities']
            args=dict(ref=body['ref'],pull_direction=[0,0,1],min_draft_deg=0,tool_radius_mm=3)
            return await c('check_planar_walls',**(args|changes))
        await review(failure='API_UNVERIFIED')
        await c('new_part',filename=t.prefix+'_walls.prt');await c('create_block',**BLOCK)
        await review(pull_direction=[0,0,2],failure='GEOMETRY_INVALID')
        plain=await review();assert len(plain['corners'])==4 and not plain['findings']
        await c('create_plate_draft',ref='taper',target='plate',angle=2);rid=t.id
        draft=await review(min_draft_deg=2);print('DRAFT',draft,flush=True)
        assert len(draft['walls'])==4 and not draft['findings'] and all(abs(w['draft_deg']-2)<1e-6 for w in draft['walls'])
        assert len((await review(min_draft_deg=2.001))['findings'])==4
        reverse=await review(pull_direction=[0,0,-1]);assert len(reverse['findings'])==4 and all(abs(x['measured']+2)<1e-6 for x in reverse['findings'])
        await c('undo',request_id=rid)
        await c('create_block',ref='tool',origin=[20,10,12],size=[50,30,8])
        await c('boolean',ref='pocket',target='plate',tool='tool',mode='subtract')
        name=t.prefix+'_pocket.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
        before=(await c('collect_model_evidence'))['checkpoint']
        result=await review();print('POCKET',result['corners'],flush=True)
        assert len(result['walls'])==8 and len(result['corners'])==8 and len(result['findings'])==4
        refs={v['ref'] for v in result['corners'] if v['inside_quadrants']==3}
        assert len(refs)==4 and refs=={f['object_ref'] for f in result['findings'] if f['threshold_source']=='user.tool_radius_mm' and f['threshold']==3}
        for ref in refs:assert (await c('resolve_entity',ref=ref))['entity']['world_point'][2]==16
        assert before==(await c('collect_model_evidence'))['checkpoint']
        print('PASS signed draft, reversed pull and four concave vertical pocket corners')
if __name__=='__main__':asyncio.run(run())

