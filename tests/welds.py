"""Native weld associations and actual leader intersections on an A3 test sheet."""
import asyncio
from acceptance import Trial,session,BLOCK


async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        await c('create_block',**BLOCK);await c('save_as',filename=t.prefix+'_solid.prt')
        sheet='Welds';view=dict(sheet=sheet,view='top')
        await c('create_sheet',sheet=sheet,template='blank_a3')
        await c('add_base_view',ref='top',direction='Top',scale=1,position=[200,140],sheet=sheet)
        pts=(await c('get_dimension_candidates',**view))['candidates']
        key=next(p['key'] for p in pts if p['point']==[0,60,20] and p['other']==[100,60,20])
        first=dict(**view,ref='left',edge=key,fraction=.25,position=[290,230],weld='fillet',size_code='A',size_mm=4)
        second=dict(first,ref='right',fraction=.75,position=[110,230],size_code='Z',size_mm=6)
        for i,args in enumerate([first,second]):
            data=(await c('add_weld_symbol',**args))['detail']
            assert data['model_edges'] and data['view']=='top' and data['type']=='LineWeld'
            assert data['detail']==dict(arrow_side='Fillet',size_code=args['size_code'],size_mm=str(args['size_mm']))
            assert (await c('request_status',request_id=t.id))['state']=='completed'
            if i==0:assert not (await c('check_drawing_completeness',sheet=sheet))['leaders']['crossings']
        assert (await c('add_weld_symbol',**first,failure='REF_EXISTS'))['rollback']=='succeeded'
        await c('update_drawing',sheet=sheet)
        audit=await c('check_drawing_completeness',sheet=sheet);print(audit['leaders'])
        assert len(audit['leaders']['crossings'])==1
        assert not audit['leaders']['contacts'] and not audit['leaders']['overlaps']
        for case,pos,kind in [('shared',[270,250],'endpoint'),('tee',[260,215],'tee'),('overlap',[292,230],'overlap')]:
            await c('add_weld_symbol',**dict(first,ref=case,position=pos));rid=t.id
            before=(await c('collect_model_evidence'))['checkpoint']
            leaders=(await c('check_drawing_completeness',sheet=sheet))['leaders'];print(case,leaders,flush=True)
            assert before==(await c('collect_model_evidence'))['checkpoint']
            assert not leaders['truncated'] and not leaders['omitted']
            if case=='overlap':
                assert any({pair['first'],pair['second']}=={'left',case} and abs(pair['length_mm']-3)<1e-6 for pair in leaders['overlaps'])
            else:
                assert any({pair['first'],pair['second']}=={'left',case} and pair['kind']==kind for pair in leaders['contacts'])
            await c('undo',request_id=rid)
        assert audit['symbol_bounds']['left'][2]>301 and audit['symbol_bounds']['right'][0]<99
        await c('add_weld_symbol',**dict(first,ref='outside',position=[405,230]))
        request=t.id
        edge_review=await c('check_drawing_completeness',sheet=sheet)
        assert edge_review['symbol_bounds']['outside'][2]>410 and 'outside outside drawing area' in edge_review['issues']
        await c('undo',request_id=request)
        file=t.prefix+'_weld.prt';await c('save_as',filename=file);await c('reopen_part',filename=file)
        symbols=(await c('list_drafting_symbols',sheet=sheet))['symbols']
        assert len(symbols)==2 and all(x['model_edges'] and x['associations'] for x in symbols)
        assert (await c('check_drawing_completeness',sheet=sheet))['leaders']['crossings']
        await c('export_pdf',sheet=sheet,filename=t.prefix+'_weld.pdf')
        print('PASS fillet weld and leader review')
        data=(await c('rearrange_drawing_leaders',sheet=sheet))['detail']
        assert {m['ref'] for m in data['moves']}=={'left','right'}
        assert all(m['to_mm'][1]>200 and m['association_checked'] for m in data['moves'])
        assert all(not data['after'][k] for k in ('crossings','overlaps','contacts','truncated'))
        await c('save_as',filename=t.prefix+'_pair.prt')
        print('PASS jointly shortened two long leaders within 100 mm',t.log)


if __name__=='__main__':asyncio.run(run())
