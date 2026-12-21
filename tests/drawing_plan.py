"""Associative layout and export on an independently staged A3 template."""
import asyncio
from pathlib import Path
from acceptance import session, Trial, BLOCK
from templates import NX, stage, digest, prepare


async def four_views(t,template):
    c=t.call
    await c('new_part',filename=t.prefix+'_tilt.prt')
    await c('create_rectangle_sketch',ref='profile',origin=[13,7,9],x_axis=[1,0,0],y_axis=[0,.8,.6],
            width=100,height=60,width_expression='panel_w',height_expression='panel_h')
    await c('create_extrude',sketch='profile',ref='blank',height=20)
    await c('create_oriented_hole',ref='mount',target='blank',entry=[63,19,43],direction=[0,.6,-.8],depth=20,diameter=18,expression='mount_d')
    await c('save_as',filename=t.prefix+'_oblique.prt')
    sheet='Tilted'
    await c('create_sheet',sheet=sheet,template='company',template_file=template.name)
    empty=await c('check_drawing_completeness',sheet=sheet,required_fields=['TITLE'])
    assert 'missing title field TITLE' in empty['issues']
    await c('set_title_block',sheet=sheet,label='TITLE',kind='attribute',value='Inclined Plate')
    tight=dict(sheet=sheet,reserve_bottom=105,include_isometric=True)
    reduced=await c('create_drawing_plan',**tight)
    assert reduced['scale']==.5
    trial=await c('preview_drawing_plan',**tight,plan_id=reduced['plan_id'])
    assert trial['rollback']=='succeeded' and trial['detail']['title_scale']['state']=='mismatch'
    args=dict(sheet=sheet,reserve_bottom=12,include_isometric=True)
    plan=await c('create_drawing_plan',**args)
    assert plan['recommend_isometric'] and plan['iso']['direction']=='Isometric' and plan['evidence']['holes']
    args.update(plan_id=plan['plan_id'])
    bad=await c('apply_drawing_plan',**dict(args,include_isometric=False),failure='WORKFLOW_CONTEXT_CHANGED')
    assert bad['rollback']=='succeeded'
    await c('create_drawing_plan',sheet=sheet,reserve_bottom=280,include_isometric=True,failure='LAYOUT_CONFLICT')
    preview=await c('preview_drawing_plan',**args)
    assert preview['rollback']=='succeeded' and len(preview['detail']['readback']['views'])==4
    assert not (await c('get_sheet_layout',sheet=sheet))['views']
    result=(await c('apply_drawing_plan',**args))['detail'];request=t.id
    assert result['scale']==1 and result['title_scale']['state']=='matched'
    assert not result['readback']['layout']['issues']
    await c('undo',request_id=request)
    assert not (await c('get_sheet_layout',sheet=sheet))['views']
    args.pop('plan_id');args['plan_id']=(await c('create_drawing_plan',**args))['plan_id']
    result=(await c('apply_drawing_plan',**args))['detail']
    await c('update_drawing',sheet=sheet)
    pdf=await c('export_pdf',sheet=sheet,filename=t.prefix+'_iso.pdf')
    assert Path(pdf['path']).read_bytes().startswith(b'%PDF-')
    name=t.prefix+'_iso.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
    layout=await c('get_sheet_layout',sheet=sheet)
    audit=await c('check_drawing_completeness',sheet=sheet,required_fields=['TITLE'])
    assert 'missing title field TITLE' not in audit['issues'] and 'no dimensions' in audit['issues']
    cells=(await c('get_title_block',sheet=sheet))['cells']
    assert next(x['displayed'] for x in cells if x['label']=='TITLE')==['Inclined Plate']
    assert any(x['locked'] and x['text']=='SHEET 1 OF 1' for x in cells)
    assert audit['title_scale']['state']=='matched' and audit['title_scale']['texts']==['1:1']
    assert not layout['layout']['issues'] and {v['ref'] for v in layout['views']}=={'front','right','top','iso'}
    assert all(v['bounds'][1]>=result['area'][1]-.01 for v in layout['views'])
    views=(await c('collect_model_evidence'))['views']
    assert len(views)==4 and all(abs(v['geometric_size']['Scale']-result['scale'])<1e-6 for v in views)
    print('PASS isometric placement, reserve, rollback, undo, PDF and reopen',result['scale'],layout['views'])


async def chamfer(t):
    c=t.call
    await c('new_part',filename=t.prefix+'_bevel.prt');await c('create_block',**BLOCK)
    await c('create_chamfer',ref='cut',target='plate',midpoint=[0,0,10],size=2)
    await c('save_as',filename=t.prefix+'_part.prt')
    await c('create_sheet',sheet='Bevel',template='blank_a3')
    view=dict(sheet='Bevel',view='plan')
    await c('add_base_view',ref='plan',direction='Top',scale=1,position=[200,140],sheet='Bevel')
    pts=(await c('get_dimension_candidates',**view))['candidates']
    def close(a,b):return a is not None and all(abs(x-y)<1e-6 for x,y in zip(a,b))
    def at(p,q):return next(item['key'] for item in pts if close(item['point'],p) and close(item['other'],q))
    args=dict(**view,ref='edge_dim',first=at([2,0,20],[0,2,20]),second=at([2,0,20],[100,0,20]),position=[120,90])
    err=await c('add_chamfer_dimension',**args,expected=3,failure='DIMENSION_MISMATCH')
    assert err['rollback']=='succeeded'
    dim=(await c('add_chamfer_dimension',**args,expected=2))['detail']
    assert dim['type']=='ChamferDimension' and dim['associations']>0
    await c('update_drawing',sheet='Bevel');await c('export_pdf',sheet='Bevel',filename=t.prefix+'_bevel.pdf')
    file=t.prefix+'_dimension.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
    result=await c('check_drawing_completeness',sheet='Bevel',required_dimensions=[dict(ref='edge_dim',expected=2,unit='mm',max_error=.001)])
    assert result['dimension_checks'][0]['status']=='matched'
    assert any(d['ref']=='edge_dim' and abs(d['value']-2)<.001 and d['associations']>0 for d in (await c('list_dimensions',sheet='Bevel'))['dimensions'])

async def run():
    async with session() as s:
        t=Trial(s)
        root=await prepare(t)
        c=t.call
        print(t.log)
        template=root/(t.prefix+'_a3.prt')
        original=stage(NX/'DRAFTING/templates/Drawing-A3-Size-template.prt',template)
        sheet='Plate'
        await c('create_sheet',sheet=sheet,template='company',template_file=template.name)
        plan=await c('create_drawing_plan',sheet=sheet)
        assert plan['recommended_primary']=='Top' and plan['evidence']['holes']
        await c('set_title_block',sheet=sheet,label='TITLE',kind='attribute',value='Mounting Plate')
        err=await c('apply_drawing_plan',sheet=sheet,plan_id=plan['plan_id'],failure='WORKFLOW_CONTEXT_CHANGED')
        assert err['rollback']=='succeeded'
        plan=await c('create_drawing_plan',sheet=sheet)
        args=dict(sheet=sheet,plan_id=plan['plan_id'])
        preview=await c('preview_drawing_plan',**args)
        assert preview['rollback']=='succeeded' and len(preview['detail']['readback']['views'])==3
        assert not (await c('list_sheets'))['sheets'][0]['views']
        layout=(await c('apply_drawing_plan',**args))['detail']['readback']
        assert not layout['layout']['issues'] and {v['ref'] for v in layout['views']}=={'front','top','right'}
        view=dict(sheet=sheet,view='top')
        pts=(await c('get_dimension_candidates',**view))['candidates']
        circle=next(p for p in pts if p['point']==[50,30,20] and p['kind']=='center')
        first,second=[next(p['key'] for p in pts if p['point']==[0,y,20] and p['other']==[100,y,20]) for y in (0,60)]
        mark=(await c('add_center_mark',**view,ref='mark',first=circle['key']))['detail']
        line=(await c('add_centerline',**view,ref='axis',first=first,second=second))['detail']
        assert mark['type']=='CenterMark' and mark['associations']==1
        assert line['type']=='Centerline2d' and line['associations']==2
        callout=dict(**view,ref='bore',first=circle['key'],position=[circle['xy'][0]+80,circle['xy'][1]+24])
        err=await c('add_hole_callout',**callout,expected=18,failure='DIMENSION_MISMATCH')
        assert err['rollback']=='succeeded'
        dim=(await c('add_hole_callout',**callout,expected=20))['detail']
        assert dim['type']=='HoleDimension' and dim['associations']>0
        audit=await c('check_drawing_completeness',sheet=sheet,required_fields=['TITLE','Unknown'])
        assert audit['issues']==['missing title field Unknown'],audit
        for key,length in [('axis',112.7),('mark',32.7)]:
            box=audit['symbol_bounds'][key]
            assert abs(box[2]-box[0]-length)<.01,box
        requirement=dict(ref='bore',expected=20,unit='mm',max_error=.005)
        for changes,status in [({},'matched'),({'expected':19},'value_mismatch'),({'unit':'deg'},'unit_mismatch'),({'ref':'outside'},'missing')]:
            result=await c('check_drawing_completeness',sheet=sheet,required_dimensions=[requirement|changes])
            assert result['dimension_checks'][0]['status']==status and bool(result['issues'])==(status!='matched'),result
        await c('check_drawing_completeness',sheet=sheet,required_dimensions=[requirement,requirement],failure='GEOMETRY_INVALID')
        await c('check_drawing_completeness',sheet=sheet,required_dimensions=[requirement|dict(max_error=-1)],failure='BAD_REQUEST')
        table=dict(**view,ref='origin',origin=first,circles=[circle['key']])
        issue=await c('create_hole_table',**table,position=[410,10],failure='LAYOUT_CONFLICT')
        assert issue['rollback']=='succeeded'
        info=(await c('create_hole_table',**table,position=[245,275]))['detail']
        assert info['type']=='HoleTable' and info['associated'] and info['selected']==1
        assert len((await c('collect_model_evidence'))['hole_tables'])==1
        await c('create_sheet',sheet='Other',template='blank_a3')
        await c('add_base_view',ref='iso',direction='Isometric',scale=1,position=[180,120],sheet='Other')
        await c('update_drawing',sheet='Other')
        pdf=await c('export_multi_sheet_pdf',sheets=['Plate','Other'],filename=t.prefix+'.pdf')
        assert Path(pdf['path']).read_bytes().startswith(b'%PDF-')
        file=t.prefix+'_drawing.prt'
        await c('save_as',filename=file)
        dxf=await c('export_drawing_dxf',sheet=sheet,filename=t.prefix+'.dxf')
        data=Path(dxf['path']).read_bytes()
        assert b'ENTITIES' in data and b'LINE' in data and b'3DSOLID' not in data
        await c('reopen_part',filename=file)
        cells=(await c('get_title_block',sheet=sheet))['cells']
        assert any(x['locked'] and x['text']=='SHEET 1 OF 2' for x in cells)
        assert next(x['displayed'] for x in cells if x['label']=='TITLE')==['Mounting Plate']
        dimensions=(await c('list_dimensions',sheet=sheet))['dimensions']
        assert any(d['ref']=='bore' and d['value']==20 and d['associations']>0 for d in dimensions)
        assert (await c('collect_model_evidence'))['hole_tables'][0]['associated']
        symbols=(await c('list_drafting_symbols',sheet=sheet))['symbols']
        assert {'axis','mark'}=={e['ref'] for e in symbols if e['associations']>0}
        assert digest(template)==original
        await chamfer(t)
        await four_views(t,template)
        assert digest(template)==original
        print('PASS A3 plan, sheet rollback, native marks, hole dimension, PDF, 2D DXF and reopen')


if __name__=='__main__':
    asyncio.run(run())
