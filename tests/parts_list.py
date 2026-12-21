"""Native parts list, repeated component quantities and view balloons."""
import asyncio
from acceptance import session,Trial,BLOCK

async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        part=t.prefix+'_child.prt';await c('create_block',**BLOCK);await c('save_as',filename=part)
        other=t.prefix+'_rod.prt';await c('new_part',filename=t.prefix+'_tmp1.prt')
        await c('create_block',ref='rod',origin=[0,0,0],size=[40,60,20]);await c('save_as',filename=other)
        await c('new_part',filename=t.prefix+'_tmp2.prt')
        for i in range(2):await c('add_component',ref='item'+str(i),filename=part,origin=[i*120,0,0])
        await c('add_component',ref='rod',filename=other,origin=[240,0,0])
        await c('save_as',filename=t.prefix+'_asm.prt')
        sheet='Assembly';await c('create_sheet',sheet=sheet,template='blank_a3')
        await c('add_base_view',ref='top',direction='Top',scale=.5,position=[120,90],sheet=sheet)
        assert (await c('create_parts_list',sheet=sheet,ref='overlap',position=[130,110],failure='LAYOUT_CONFLICT'))['rollback']=='succeeded'
        table=await c('create_parts_list',sheet=sheet,ref='items',position=[280,215]);print(table,flush=True)
        assert sorted(r[-1] for r in table['detail']['cells'])==['1','2']
        edges=(await c('query_geometry',kind='occurrence_edge'))['entities']
        edge=next(e['ref'] for e in edges if e['legacy_ref']=='item0' and e['world_point']==[50,60,20])
        await c('add_balloon',sheet=sheet,table='items',view='top',ref='bubble',edge=edge,position=[110,155])
        other_edge=next(e['ref'] for e in edges if e['legacy_ref']=='rod' and e['world_point']==[260,60,20])
        args=dict(sheet=sheet,table='items',view='top',ref='other',edge=other_edge,position=[300,155])
        await c('add_balloon',**args)
        assert (await c('add_balloon',**args,failure='REF_EXISTS'))['rollback']=='succeeded'
        await c('update_drawing',sheet=sheet)
        name=t.prefix+'_bom.prt';await c('save_as',filename=name);await c('reopen_part',filename=name)
        evidence=await c('collect_model_evidence')
        assert evidence['parts_lists'][0]['cells']==table['detail']['cells']
        symbols=(await c('list_drafting_symbols',sheet=sheet))['symbols']
        assert len(symbols)==2 and all(s['associations']==s['model_edges']==1 for s in symbols)
        bounds=(await c('check_drawing_completeness',sheet=sheet))['symbol_bounds']
        assert bounds['bubble']==[105,150,115,160] and bounds['other']==[295,150,305,160],bounds
        for e in evidence['symbols']:await c('resolve_entity',ref=e['ref'])
        await c('export_pdf',sheet=sheet,filename=t.prefix+'_parts.pdf')

if __name__=='__main__':asyncio.run(run())
