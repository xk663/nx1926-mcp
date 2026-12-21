"""Deterministic fault injection. Compile only into Harness-49528.dll."""
import asyncio
import os
import sys
import uuid
from time import monotonic
from pathlib import Path

ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT))
from mcp_server.nx_client import Client


async def run():
    port=int(os.getenv('NX_BRIDGE_PORT', '49528'))
    client=Client(port)
    active=Path(os.getenv('NX_TEST_ACTIVE', ROOT/f'build/test-{port}.active'))
    assert active.name==f'test-{port}.active' and active.is_file(), "Start scripts/harness.ps1"
    status=(await client.call("sys.status"))["data"]
    assert status["part"] is None or Path(status["part"]["path"]).parent==Path(status["output"])
    filename="nx"+uuid.uuid4().hex[:10]+".prt"
    part=(await client.call("new_part",dict(work=status["work"],filename=filename)))["data"]
    work=part["work"]
    block=dict(work=work,ref="trial",origin=[0,0,0],size=[100,60,20])

    async def empty():
        for op,key in [("get_model_tree","features"),("list_bodies","bodies"),("get_expressions","expressions")]:
            assert not (await client.call(op,dict(work=work)))["data"][key]

    for stage in ("commit","update","read"):
        r=await client.call("create_block",dict(block,test_fault=stage))
        assert r["error"]["rollback"]=="succeeded" and r["error"]["message"]==stage
        await empty()
        print("PASS",stage,"failure and rollback")

    # Time out after enqueue, query phase over a separate connection, then
    # cancel a running write and a second queued request at safe boundaries.
    r=await client.call("create_block",dict(block,test_fault="pause"),timeout=0.18)
    assert r["error"]["code"]=="TIMEOUT" and r["recovery"]["state"]=="running",r
    q=await client.call("create_block",dict(block,ref="other"),timeout=0.1)
    assert q["recovery"]["state"]=="queued"
    for rid in (r["id"],q["id"]):
        assert (await client.call("sys.cancel",dict(request_id=rid)))["data"]["cancel_requested"]
    await asyncio.sleep(0.85)
    for rid in (r["id"],q["id"]):
        state=(await client.call("sys.request_status",dict(request_id=rid)))["data"]
        assert state["state"]=="completed" and state["result"]["error"]["code"]=="CANCELLED"
    await empty()
    print("PASS queued/running timeout, cancellation and completed lookup")

    # A shorter host budget expires while the first write is inside an NX operation.
    async def timed(ref, budget, pause=False):
        request = uuid.uuid4().hex
        params = dict(block, ref=ref)
        if pause:
            params['test_fault'] = 'pause'
        envelope = dict(id=request, op='create_block', token=(Path(os.environ['APPDATA'])/'nx-ai-bridge/token').read_text().strip(),
                        params=params, budget_ms=budget)
        return await client._send(request, envelope, monotonic()+3)
    slow = asyncio.create_task(timed('slow', 450, True))
    await asyncio.sleep(.12)
    expired = await timed('expired', 80)
    assert expired['error']['code']=='CANCELLED' and expired['error']['rollback']=='not_started', expired
    late = await slow
    assert late['error']['code']=='TIMEOUT',late
    assert (await client.call('sys.request_status',{'request_id':late['id']}))['data']['cancel_requested']
    assert (await client.call('sys.status'))['error']['code']=='BRIDGE_BUSY'
    await asyncio.sleep(.6)
    done=(await client.call('sys.request_status',{'request_id':late['id']}))['data']
    assert done['state']=='completed' and done['result']['error']['rollback']=='succeeded', done
    assert (await client.call('create_block',block,request_id=expired['id']))['error']['code']=='DUPLICATE_ID'
    await empty()
    print('PASS expired queue entry never dispatched, overdue running write fenced and rolled back')

    failed=await client.call("create_block",dict(block,test_fault="rollback"))
    assert failed["error"]["rollback"]=="failed" and "undo_error" in failed["error"]
    assert (await client.call("sys.status"))["data"]["feature_count"]==1
    print("PASS rollback failure explicitly reported, retained result observable")
    recent=await client.call("create_expression",dict(work=work,name="width_mm",value=20))
    undo=await client.call("undo",dict(work=work,request_id=recent["id"],test_fault="undo"))
    assert undo["error"]["code"]=="UNDO_FAILED"
    assert (await client.call("sys.status"))["data"]["last_undo"] is None
    print("PASS undo failure invalidates previous handle")

    if os.getenv('NX_TEST_CAM')=='1':
        async def call(op,**values):
            reply=await client.call(op,dict(work=work,**values))
            assert reply['ok'],reply
            return reply['data']
        work=(await call('new_part',filename='nx'+uuid.uuid4().hex[:10]+'.prt'))['work']
        await call('create_block',ref='plate',origin=[0,0,0],size=[100,60,20])
        await call('cam_create_setup',template='mill_planar')
        await call('cam_create_tool',ref='mill',diameter_mm=8,length_mm=75,flute_length_mm=30)
        target=(await call('query_geometry',kind='body'))['entities'][0]['ref']
        face=next(e['ref'] for e in (await call('list_faces'))['entities'] if e['normal'][2]==1)
        await call('cam_create_face_milling',ref='top',tool='mill',target=target,face=face,stock_top_mm=2,
                   depth_mm=1,rpm=2500,feed_mm_min=200,allowance_mm=.2,tolerance_mm=.01,clearance_mm=10)
        before=await call('cam_query_toolpath',ref='top')
        saved=(await client.call('sys.status'))['data']['last_undo']
        failure=await client.call('cam_check_remaining_stock',dict(work=work,ref='top',threshold_mm=.1,test_fault='ipw_consumer'))
        assert failure['error']['code']=='INJECTED_FAILURE' and failure['error']['rollback']=='succeeded',failure
        assert before==await call('cam_query_toolpath',ref='top')
        result=await call('cam_check_remaining_stock',ref='top',threshold_mm=.1)
        assert abs(result['detail']['net_vs_design_mm3']-1200)<.1
        await call('undo',request_id=saved)
        assert not any(x['legacy_ref']=='top' for x in (await call('query_geometry',kind='cam_object'))['entities'])
        print('PASS IPW consumer rollback, repeat measurement and original undo')


if __name__=="__main__":
    asyncio.run(run())
