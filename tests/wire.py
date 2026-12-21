"""Black-box tests against the real C# listener. Never modify an existing part."""
import asyncio
import json
import os
import uuid
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from mcp_server.nx_client import Client, LIMIT


async def run():
    client = Client()
    token = (Path(os.environ["APPDATA"])/"nx-ai-bridge/token").read_text().strip()
    assert (await Client(client.port,"bad").call("sys.ping"))["error"]["code"]=="AUTH_FAILED"
    assert (await client.call("sys.ping"))["data"]["protocol"]==1
    assert (await client.call("python_exec"))["error"]["code"]=="UNKNOWN_OPERATION"
    assert "create_block" in (await client.call("sys.capabilities"))["data"]["tools"]
    reader,writer=await asyncio.open_connection("127.0.0.1",client.port)
    rid=uuid.uuid4().hex
    wire=json.dumps(dict(id=rid,op="sys.status",params={},token=token)).encode()+b"\n"
    writer.write(b"invalid\n\xff\n"+wire[:10])
    await writer.drain()
    await asyncio.sleep(0.02)
    writer.write(wire[10:]+wire)
    for _ in range(2):
        assert json.loads(await reader.readline())["error"]["code"]=="BAD_JSON"
    assert json.loads(await reader.readline())["id"]==rid
    assert json.loads(await reader.readline())["error"]["code"]=="DUPLICATE_ID"
    writer.write(b"x"*(LIMIT+1))
    await writer.drain()
    assert json.loads(await reader.readline())["error"]["code"]=="TOO_LARGE"
    writer.close()
    assert (await client.call("sys.request_status",{"request_id":rid}))["data"]["state"]=="completed"
    status=(await client.call("sys.status"))["data"]
    if status["part"]:
        assert Path(status["part"]["path"]).parent==Path(status["output"]) and status["part"]["name"].startswith("nx")
    filename="nx"+uuid.uuid4().hex[:10]+".prt"
    fresh=(await client.call("new_part",dict(work=status["work"],filename=filename)))["data"]
    work=fresh["work"]
    for op,params,code in [
        ("save_as",dict(filename="../other.prt"),"PATH_DENIED"),
        ("create_sheet",dict(sheet="Frame",template="company",template_file="../company.prt"),"PATH_DENIED"),
        ("create_sheet",dict(sheet="Frame",template="company",template_file="foo:bar.prt"),"PATH_DENIED"),
        ("open_part",dict(filename=r"C:\Temp\file.prt"),"PATH_DENIED"),
        ("set_work",dict(filename="../"+filename),"PATH_DENIED"),
        ("set_work",dict(filename="NUL.prt"),"PATH_DENIED"),
        ("set_work",dict(filename=filename,extra=True),"GEOMETRY_INVALID"),
        ("screenshot",dict(filename="NUL.png",view="iso"),"PATH_DENIED"),
        ("save_as",dict(filename="foo:bar.prt"),"PATH_DENIED"),
        ("batch",dict(ops=[dict(op="save_as",params={})],atomic=True),"BATCH_FORBIDDEN"),
        ("batch",dict(ops=[dict(op="add_component",params={})],atomic=True),"BATCH_FORBIDDEN"),
        ("batch",dict(ops=[dict(op="create_sheet",params={})],atomic=True),"BATCH_FORBIDDEN"),
        ("preview_operation",dict(ops=[dict(op="open_part",params={})]),"BATCH_FORBIDDEN"),
        ("preview_operation",dict(ops=[dict(op="update_model",params={"extra":1})]),"GEOMETRY_INVALID"),
        ("batch",dict(ops=[dict(op="update_model",params={"extra":1})],atomic=True),"GEOMETRY_INVALID"),
        ("list_faces",dict(limit=257),"GEOMETRY_INVALID"),
        ("list_faces",dict(surprise=0),"GEOMETRY_INVALID"),
        ("create_block",dict(expected_checkpoint="0"*20),"WORKFLOW_CONTEXT_CHANGED"),
        ("create_block",dict(ref="plate",size=[100,-1,20],origin=[0,0,0]),"GEOMETRY_INVALID"),
        ("undo",dict(request_id=rid),"UNDO_CONFLICT"),
        ("update_model",dict(work=status["work"]),"WORK_CHANGED")]:
        r=await client.call(op,{"work":work,**params})
        assert r["error"]["code"]==code, r
    assert (await client.call("sys.status"))["data"]["feature_count"]==0
    ops=[dict(op='create_block',params=dict(ref='base',origin=[0,0,0],size=[100,60,20])),
         dict(op='create_drilled_hole',params=dict(ref='seat',target='base',center=[50,30],diameter=6,expression='pilot',
              drill=dict(kind='counterbore',recess_diameter=12,recess_depth=3)))]
    expected=dict(min=[0,0,0],max=[100,60,20],holes=[dict(ref='seat',kind='counterbore',center=[50,30,20],diameter=6,
                  profile=dict(recess_diameter_mm=12,recess_depth_mm=4))])
    for op in ['preview_operation','batch']:
        params=dict(work=work,ops=ops,expected_model=expected)
        if op=='batch':params['atomic']=True
        result=await client.call(op,params);fault=result['error']
        assert fault['code']=='MODEL_MISMATCH' and fault['field']=='seat.recess_depth_mm' and fault['rollback']=='succeeded',result
        assert fault['actual']==3 and fault['expected']==4
        ev=(await client.call('collect_model_evidence',dict(work=work)))['data']
        assert not ev['features'] and not ev['bodies'] and not ev['expressions']
        print('PASS',op,'wrong profile rolled back',fault)
    assert (await client.call("save_as",dict(work=work,filename="nx"+uuid.uuid4().hex[:10]+".prt")))["ok"]
    print("PASS C# protocol and path checks")


if __name__=="__main__":
    asyncio.run(run())
