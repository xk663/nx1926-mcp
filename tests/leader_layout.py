"""Real NX sheet. Verify component geometry, leader recovery and native links."""
import asyncio
import math
from acceptance import BLOCK, Trial, session


def verify_text(audit, ref, angle):
    metric, = audit['text_components'][ref]
    region = metric['region']
    a = math.radians(angle)
    assert abs(math.cos(region['angle_rad']-a)-1)<1e-9
    c,s = math.cos(a),math.sin(a)
    x,y = metric['baseline_mm']
    w,h,t = metric['width_mm'],metric['height_mm'],metric['top_mm']
    assert w>h>0 and t>0
    for p,(u,v) in zip(region['corners_mm'],[(0,t),(w,t),(w,t-h),(0,t-h)],strict=True):
        assert math.dist(p,[x+c*u-s*v,y+s*u+c*v])<1e-6
    assert region==audit['text_regions'][ref] and region['bounds_mm']==audit['text_bounds'][ref]


def verify_clear(report):
    assert not any(report[k] for k in ('truncated','omitted','crossings','contacts','overlaps'))
    assert len(report['segments'])==6
    assert all(l['start'][1]>l['end'][1]==200 for l in report['segments'] if l['type']=='Leader')


def verify_symbols(before, after):
    assert set(before)==set(after)=={'left','right','middle'}
    for key,item in before.items():
        other=after[key]
        assert item['view']=='top' and item['model_edges']==item['associations']==1
        for attr in ('detail','type','view','target','associations','model_edges'):
            assert item[attr]==other[attr]
        assert math.dist(item['model_point'],other['model_point'])<1e-6


async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        await c('create_block',**BLOCK);await c('save_as',filename=t.prefix+'_solid.prt')
        sheet='Layout'
        async def draw(op,**kw):return await c(op,sheet=sheet,**kw)
        async def audit():return await draw('check_drawing_completeness')
        async def symbols():return {x['ref']:x for x in (await draw('list_drafting_symbols'))['symbols']}
        await draw('create_sheet',template='blank_a3',drawing_area=[15,15,405,282])
        await draw('add_base_view',ref='top',direction='Top',scale=1,position=[200,140])
        async def top_edge():
            pts=(await draw('get_dimension_candidates',view='top'))['candidates']
            return next(p['key'] for p in pts if p['point']==[0,60,20] and p['other']==[100,60,20])
        edge=await top_edge()
        note=dict(position=[80,100],text='MCP test',angle_deg=30)
        fail=await draw('add_note',**dict(note,position=[17,100]),failure='LAYOUT_CONFLICT')
        assert fail['rollback']=='succeeded'
        ref=(await draw('add_note',**note))['detail']['ref']
        second=(await draw('add_note',**dict(note,angle_deg=-45,position=[115,100])))['detail']['ref']
        initial=await audit();verify_text(initial,ref,30);verify_text(initial,second,-45)
        assert not initial['text_overlaps'] and len(initial['text_regions'])==2
        for dy,hit in [(6,False),(2,True)]:
            probe=(await draw('add_note',**dict(note,position=[80,100+dy])))['detail']['ref'];rid=t.id
            checked=await audit();a,b=(checked['text_bounds'][k] for k in (probe,ref))
            assert all(min(a[i+2],b[i+2])>max(a[i],b[i])+.01 for i in (0,1))
            assert bool(checked['text_overlaps'])==hit
            if hit:
                pair,=checked['text_overlaps'];assert {pair['first'],pair['second']}=={ref,probe}
            await c('undo',request_id=rid)
        print('PASS rotated NX notes, signed angle, AABB false positive, overlap and boundary rollback')
        async def weld(name,fraction,pos):
            return await draw('add_weld_symbol',view='top',ref=name,edge=edge,fraction=fraction,
                              position=pos,weld='fillet',size_code='A',size_mm=4)
        await weld('left',.25,[290,230]);await weld('right',.75,[190,230]);await weld('middle',.5,[250,265])
        await draw('update_drawing')
        start=await symbols();original=await audit();report=original['leaders']
        assert len(report['crossings'])>=3 and len(report['segments'])==6
        assert original['symbol_bounds']['left'][2]>301 and original['symbol_bounds']['left'][1]<225
        await c('save_as',filename=t.prefix+'_before.prt')
        before=(await c('collect_model_evidence'))['checkpoint']
        err=await draw('rearrange_drawing_leaders',max_shift_mm=.1,failure='LAYOUT_CONFLICT')
        assert err['rollback']=='succeeded' and start==await symbols() and report==(await audit())['leaders']
        assert before==(await c('collect_model_evidence'))['checkpoint']
        print('PASS constrained search rollback and unchanged sheet')
        edge=await top_edge()
        await weld('shared',.25,[270,250]);saved=await symbols();shared=await audit()
        assert any(c['kind']=='endpoint' for c in shared['leaders']['contacts'])
        err=await draw('rearrange_drawing_leaders',failure='LAYOUT_CONFLICT')
        assert err['rollback']=='succeeded' and saved==await symbols() and shared['leaders']==(await audit())['leaders']
        print('PASS unresolvable shared tip returned LAYOUT_CONFLICT and rolled back')
        await c('save_as',filename=t.prefix+'_shared.prt')
        await c('open_part',filename=t.prefix+'_before.prt')
        for undo in (True,False):
            detail=(await draw('rearrange_drawing_leaders'))['detail'];rid=t.id
            assert len(detail['before']['crossings'])>=3 and len(detail['moves'])>=2
            verify_clear(detail['after']);verify_clear((await audit())['leaders'])
            placed=await symbols();verify_symbols(start,placed)
            for m in detail['moves']:
                assert m['association_checked'] and 0<math.dist(m['from_mm'],m['to_mm'])<=100.000001
                assert math.dist(m['to_mm'],placed[m['ref']]['position'])<1e-6
            if undo:
                await c('undo',request_id=rid)
                assert (await symbols())==start and len((await audit())['leaders']['crossings'])>=3
        assert (await draw('rearrange_drawing_leaders'))['detail']['moves']==[]
        await draw('update_drawing')
        file=t.prefix+'_clear.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
        final=await audit();verify_clear(final['leaders']);verify_text(final,ref,30);verify_text(final,second,-45)
        reopened=await symbols();verify_symbols(start,reopened)
        assert all(math.dist(placed[k]['position'],reopened[k]['position'])<1e-6 for k in placed)
        await t.volume(120000)
        await draw('export_pdf',filename=t.prefix+'_clear.pdf')
        print('PASS 3 crossed leaders cleared, native links, undo, no-op, update, reopen and PDF',t.log)
        sheet='GB'
        await draw('create_sheet',template='gb_a3')
        await draw('add_base_view',ref='top',direction='Top',scale=1,position=[200,140])
        edge=await top_edge()
        await weld('left',.25,[290,230]);await weld('right',.75,[190,230])
        label=(await draw('add_note',position=[230,220],text='Keep clear',angle_deg=30))['detail']['ref']
        audit_gb=await audit()
        assert audit_gb['excluded_template_notes']>0 and len(audit_gb['leaders']['crossings'])==1
        gb=(await draw('rearrange_drawing_leaders'))['detail']
        assert gb['moves'] and not any(gb['after'][k] for k in ('contacts','crossings','overlaps','truncated'))
        final=await audit();assert final['text_regions'][label]==audit_gb['text_regions'][label]
        for key,box in final['symbol_bounds'].items():
            note_box=final['text_bounds'][label]
            assert any(min(box[i+2],note_box[i+2])<=max(box[i],note_box[i])+.01 for i in (0,1)),key
        await c('save_as',filename=t.prefix+'_gb.prt')
        print('PASS GB template empty field, stationary rotated note and two crossed leaders')


async def note_workflow():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        await c('create_block',**BLOCK);await c('save_as',filename=t.prefix+'_plain.prt')
        await c('create_sheet',sheet='Notes',template='blank_a3')
        steps=[dict(op='add_note',params=dict(sheet='Notes',text='Test angle',position=[88,90],angle_deg=60))]
        plan=await c('preview_workflow',steps=steps)
        assert not (await c('check_drawing_completeness',sheet='Notes'))['text_components']
        wid=dict(workflow_id=plan['workflow_id'])
        assert (await c('execute_workflow',**wid))['stage']=='completed'
        output,=(await c('collect_workflow_evidence',**wid))['outputs']
        verify_text(await c('check_drawing_completeness',sheet='Notes'),output['data']['detail']['ref'],60)
        await c('save_as',filename=t.prefix+'_notes.prt')
        print('PASS workflow preview without edit, 60 degree note and measured readback')


if __name__=='__main__':
    asyncio.run(run())
    asyncio.run(note_workflow())
