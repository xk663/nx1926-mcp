"""Real metric milling library. The test fixture is a separate NX block, not shop tooling."""
import asyncio
import hashlib
import os
from pathlib import Path

from acceptance import session, Trial, BLOCK


def check_tool(audit):
    lib=audit['library_tool']
    assert lib['tool_id']=='NXT0201_005' and lib['holder_id']=='HLD001_00005'
    assert (lib['diameter_mm'],lib['length_mm'],lib['flute_length_mm'])==(12,83,26)
    assert [s['diameter_mm'] for s in lib['sections']]==[16.5,28,64]
    assert [s['length_mm'] for s in lib['sections']]==[10,22.75,15.9]
    assert audit['option']=='GougeAndHolderCollisions' and audit['nx_gouge_check_status'] and not audit['nc_output']
    assert audit['gouges']==audit['holder_collisions']==0


async def run():
    async with session() as s:
        t=Trial(s); c=t.call;print(t.log,flush=True);status=await t.start()
        await c('create_block',ref='clamp',origin=[0,0,0],size=[20,20,4])
        filename=t.prefix+'_clamp.prt'
        path=Path((await c('save_as',filename=filename))['path'])
        digest=hashlib.sha256(path.read_bytes()).hexdigest()
        def fixture(x,z):return dict(filename=filename,sha256=digest,translation_mm=[x,20,z])
        source=os.environ.get('NX_TEST_LOADED_FIXTURE')
        table=None
        if source:
            assert source==Path(source).name and source.endswith('_sim08_table_fixture.prt')
            sample=Path(status['output'])/source
            assert sample.resolve(strict=True)==sample and any(Path(p['path'])==sample and not p['modified'] for p in (await c('list_parts'))['parts'])
            table=dict(filename=sample.name,sha256=hashlib.sha256(sample.read_bytes()).hexdigest(),translation_mm=[-120,5,108])
        await c('new_part',filename=t.prefix+'_work.prt')
        await c('create_block',**BLOCK);await c('cam_create_setup',template='mill_planar')
        tool=dict(ref='mill',tool_id='NXT0201_005',holder_id='HLD001_00005')
        bad=await c('cam_load_library_tool',**dict(tool,holder_id='HLD001_00006'),failure='CAM_TOOL_MISMATCH')
        assert bad['rollback']=='succeeded'
        await c('cam_load_library_tool',**tool);await c('undo',request_id=t.id)
        assert not any(e['legacy_ref']=='mill' for e in (await c('query_geometry',kind='cam_object'))['entities'])
        created=(await c('cam_load_library_tool',**tool))['detail']
        target=(await c('query_geometry',kind='body'))['entities'][0]['ref']
        top=next(f['ref'] for f in (await c('list_faces'))['entities'] if f['normal']==[0,0,1])
        await c('cam_create_face_milling',ref='face',tool='mill',target=target,face=top,stock_top_mm=2,
                depth_mm=1,rpm=2500,feed_mm_min=200,allowance_mm=.2,tolerance_mm=.01,clearance_mm=10)
        async def verify(*fixtures):
            audit=(await c('cam_verify_toolpath',ref='face',fixtures=list(fixtures)))['detail']
            check_tool(audit);assert audit['library_tool']==created['library_tool']
            return audit['fixture_screen']
        bad=await c('cam_verify_toolpath',ref='face',fixtures=[dict(fixture(40,118),sha256='0'*64)],failure='CAM_STALE')
        assert bad['rollback']=='succeeded'
        far=await verify(fixture(300,118));assert not far['possible_contact']
        risks=await verify(fixture(40,118),fixture(40,30))
        holder,cutter=risks['fixtures']
        assert risks['possible_contact'] and holder['holder_candidates']>0 and not holder['cutter_candidates']
        assert cutter['cutter_candidates']>0 and not cutter['holder_candidates']
        for fixture_hit,key in [(holder,'holder_overlap_sample'),(cutter,'cutter_overlap_sample')]:
            sample_point=fixture_hit[key]['fixture_point_mm']
            assert all(0<x<limit for x,limit in zip(sample_point,[20,20,4],strict=True))
        if table:
            screen=await verify(table)
            assert screen['possible_contact'] and screen['fixtures'][0]['holder_candidates']>0
            assert hashlib.sha256(sample.read_bytes()).hexdigest()==table['sha256']
            print('PASS NX sim08 fixture',screen,flush=True)
        save=t.prefix+'_mill.prt';await c('save_as',filename=save);await c('reopen_part',filename=save)
        assert risks==await verify(fixture(40,118),fixture(40,30))
        assert digest==hashlib.sha256(path.read_bytes()).hexdigest()
        await t.volume(120000);await c('save_as',filename=t.prefix+'_verified.prt')
        print('PASS library assembly',created['library_tool'],'fixture',risks,flush=True)


if __name__=='__main__':asyncio.run(run())
