"""Test native model-linked threaded callouts and symmetry centerlines."""
import asyncio
from acceptance import Trial,session,BLOCK

async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        await c('create_block',**BLOCK)
        for name,x in [('tap',20),('plain',80)]:await c('create_hole',ref=name,target='plate',center=[x,30],diameter=5,expression=name+'_d')
        await c('create_internal_thread',ref='thread',target='tap',size='M6 x 1.0',depth=12)
        await c('save_as',filename=t.prefix+'_thread.prt')
        sheet='Tap';view=dict(sheet=sheet,view='top')
        await c('create_sheet',sheet=sheet,template='blank_a3')
        await c('add_base_view',ref='top',direction='Top',scale=1,position=[150,110],sheet=sheet)
        pts=(await c('get_dimension_candidates',**view))['candidates']
        first,second=[next(p['key'] for p in pts if p['point']==[x,30,20] and p['kind']=='center') for x in (20,80)]
        assert (await c('add_symmetry_centerline',**view,ref='bad',first=first,second=first,failure='GEOMETRY_INVALID'))['rollback']=='succeeded'
        await c('add_symmetry_centerline',**view,ref='sym',first=first,second=second)
        await c('update_drawing',sheet=sheet)
        assert (await c('add_thread_callout',**view,ref='wrong',first=second,thread='thread',position=[110,210],failure='REFERENCE_STALE'))['rollback']=='succeeded'
        callout=await c('add_thread_callout',**view,ref='callout',first=first,thread='thread',position=[110,210])
        assert callout['detail']['dimension']['value']==6
        assert {'M6','1.0','12'}<=set(callout['detail']['text'])
        await c('update_drawing',sheet=sheet)
        file=t.prefix+'_sheet.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
        sym,=(await c('list_drafting_symbols',sheet=sheet))['symbols']
        assert sym['type']=='SymmetricalCenterline' and sym['associations']==2
        dim,=(await c('list_dimensions',sheet=sheet))['dimensions']
        assert dim['value']==6 and dim['associations']==1 and dim['type']=='HoleDimension'
        await c('export_pdf',sheet=sheet,filename=t.prefix+'_tap.pdf')

if __name__=='__main__':asyncio.run(run())
