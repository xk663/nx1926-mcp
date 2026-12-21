import asyncio,json
from pathlib import Path
from acceptance import session, Trial

async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        block=await c('create_block',ref='beam',origin=[0,0,0],size=[100,20,3])
        settings=dict(material=dict(name='test',e_mpa=210000,nu=.3,density_kg_m3=7850,yield_mpa=235,alpha_per_k=1.2e-5),force_z_n=-10,nx=10,ny=4)
        async def solve():
            ref=(await c('query_geometry',kind='body'))['entities'][0]['ref']
            result=await c('cae_solve',ref=ref,**settings)
            assert result['state']=='solved' and result['result']['force_balanced'] and result['result']['max_von_mises_mpa']>0
            assert json.loads(Path(result['report']).read_text('utf8'))==result
            assert await c('cae_query_status',solution_id=result['solution_id'])==result
            return result
        first=await solve()
        base=dict(settings);del base['force_z_n']
        base['ref']=(await c('query_geometry',kind='body'))['entities'][0]['ref']
        cp=(await c('collect_model_evidence'))['checkpoint']
        await c('cae_solve_distributed',**base,load=dict(kind='gravity',acceleration_z_mm_s2=0),failure='GEOMETRY_INVALID')
        for load,total in [(dict(kind='pressure',pressure_z_mpa=.005),10),(dict(kind='gravity',acceleration_z_mm_s2=-9810),-9810*7850e-12*6000)]:
            data=await c('cae_solve_distributed',**base,load=load)
            assert data['load']==load and data==json.loads(Path(data['report']).read_text('utf8'))
            assert await c('cae_query_status',solution_id=data['solution_id'])==data
            r=data['result'];print('distributed',total,r,flush=True)
            assert r['force_balanced'] and abs(r['reaction_z_n']/total+1)<.001 and r['load_point_z_mm']*total>0 and r['max_von_mises_mpa']>0
        assert cp==(await c('collect_model_evidence'))['checkpoint']
        await c('set_expression',name=block['feature']['expressions'][2],value=4)
        await c('cae_query_status',solution_id=first['solution_id'],failure='CAE_STALE')
        await c('cae_query_status',solution_id=data['solution_id'],failure='CAE_STALE')
        second=await solve()
        assert second['result']['max_abs_z_mm']<first['result']['max_abs_z_mm']
if __name__=='__main__':asyncio.run(run())
