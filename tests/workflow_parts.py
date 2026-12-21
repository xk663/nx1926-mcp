"""Checkpoint switches and verified recovery in an independent NX process."""
import asyncio
import os
import sys
from pathlib import Path

from acceptance import session, Trial, BLOCK, HOLE, ROOT
from p0 import step


async def lost_save_reply(t):
    # Complete a real save in NX, withhold its acknowledgement at the client boundary,
    # and let the independent stdio server recover by the recorded request ID.
    sys.path.insert(0,str(ROOT))
    from mcp_server.server import Plan,TypeAdapter
    from mcp_server.nx_client import Client,error
    from mcp_server.workflows import Workflows
    class LostAck(Client):
        save_requests=[]
        async def call(self,op,params=None,timeout=120,request_id=None):
            result=await super().call(op,params,timeout,request_id)
            if op=='save_as':
                assert result['ok'],result
                self.save_requests.append(request_id)
                return error(request_id,'DISCONNECTED','withheld reply','check ID')
            return result
    c=t.call;await c('new_part',filename=t.prefix+'_lost.prt')
    filename=t.prefix+'_once.prt'
    steps=[step('create_block',**BLOCK),step('save_as',filename=filename),step('create_hole',**HOLE)]
    wid=dict(workflow_id=(await c('preview_workflow',steps=steps))['workflow_id'])
    client=LostAck();host=Workflows(client,TypeAdapter(Plan))
    pending=await host.call('execute_workflow',dict(**wid,work=t.work,max_steps=2))
    assert pending['error']['code']=='WORKFLOW_PENDING' and len(client.save_requests)==1
    recovered=await c('get_workflow_status',**wid)
    assert recovered['request_ids'][1:]==client.save_requests and recovered['stage']=='paused'
    assert Path(recovered['path']).name==filename and recovered['work']==(await c('nx_status'))['work']
    done=await c('resume_workflow',**wid)
    assert done['stage']=='completed' and len(set(done['request_ids']))==3
    assert len((await c('list_holes'))['entities'])==1
    print('PASS recovered original save ID',client.save_requests[0],flush=True)


async def unsaved_switch(t):
    c=t.call
    part=(await c('nx_status'))['part'];path=Path(part['path']);original=t.work
    await c('create_block',**BLOCK);request=t.id
    assert not path.exists()
    await c('new_part',filename=t.prefix+'_switch.prt')
    await c('set_work',filename=t.prefix+'_missing.prt',failure='FILE_NOT_FOUND')
    await c('open_part',filename=path.name,failure='FILE_NOT_FOUND')
    await c('preview_workflow',steps=[step('set_work',filename=path.name)],failure='BAD_REQUEST')
    assert not (await c('list_bodies'))['bodies']
    switched=await c('set_work',filename=path.name)
    assert t.work!=original and switched['part']['display'] and switched['part']['work']
    assert Path(switched['part']['path'])==path and not path.exists()
    ev=await c('collect_model_evidence')
    assert len(ev['bodies'])==1 and ev['bodies'][0]['created_by_request']==request
    await t.volume(120000)
    png=await c('screenshot',filename=t.prefix+'_recovered.png')
    assert Path(png['path']).read_bytes().startswith(b'\x89PNG') and not path.exists()
    await c('save_as',filename=t.prefix+'_recovered.prt')
    await c('new_part',filename=t.prefix+'_workflow.prt')
    print('PASS unsaved part switch, matching request, independent screenshot and save')


async def run():
    async with session() as s:
        t=Trial(s);c=t.call;print(t.log,flush=True);await t.start()
        await unsaved_switch(t)
        first=t.prefix+'_first.prt';second=t.prefix+'_second.prt'
        steps=[step('create_block',**BLOCK),step('save_as',filename=first),
               step('new_part',filename=t.prefix+'_next.prt'),step('create_cylinder',ref='rod',origin=[0,0,0],height=30,diameter=12),
               step('save_as',filename=second),step('set_work',filename=first),step('export_step'),step('create_hole',**HOLE)]
        await c('preview_workflow',steps=[step('set_work',filename=first)],failure='BAD_REQUEST')
        wid=dict(workflow_id=(await c('preview_workflow',steps=steps))['workflow_id'])
        paused=await c('execute_workflow',**wid,max_steps=5)
        assert paused['stage']=='paused' and Path(paused['path']).name==second
        exported=await c('resume_workflow',**wid,max_steps=2)
        assert exported['next_step']==7 and exported['stage']=='paused'
        output=(await c('collect_workflow_evidence',**wid))['outputs'][6]['data']['path']
        await c('reopen_part',filename=first)
        rebound=await c('rebind_workflow',**wid)
        assert rebound['request_ids']==exported['request_ids']
        done=await c('resume_workflow',**wid)
        assert done['stage']=='completed' and Path(done['path']).name==first
        ev=await c('collect_workflow_evidence',**wid)
        assert len(done['part_history'])==4 and len(set(done['request_ids']))==8
        assert ev['outputs'][6]['data']['path']==output and Path(output).stat().st_size>0
        assert len(ev['model']['holes'])==1
        await c('preview_workflow',steps=steps,failure='FILE_EXISTS')
        await c('new_part',filename=t.prefix+'_tmp3.prt')
        name=t.prefix+'_saved.prt'
        steps=[step('create_block',**BLOCK),step('save_as',filename=name),step('screenshot'),step('collect_model_evidence'),step('create_hole',**HOLE)]
        wid=dict(workflow_id=(await c('preview_workflow',steps=steps))['workflow_id'])
        paused=await c('execute_workflow',**wid,max_steps=4)
        assert paused['next_step']==4 and paused['stage']=='paused'
        assert len(paused['parts_saved'][name])==64
        await c('rebind_workflow',**wid,failure='WORKFLOW_STATE')
        other=os.getenv('NX_SECOND_TEST_PORT')
        if other:
            async with session(int(other)) as second_session:
                other_trial=Trial(second_session);c=other_trial.call;print(other_trial.log,flush=True)
                status=await other_trial.start();assert status['session']!=paused['session']
                await c('resume_workflow',**wid,failure='WORKFLOW_CONTEXT_CHANGED')
                await c('rebind_workflow',**wid,failure='WORKFLOW_CONTEXT_CHANGED')
                await c('open_part',filename=name)
                bound=await c('rebind_workflow',**wid)
                assert bound['stage']=='paused' and bound['request_ids']==paused['request_ids']
                await t.call('resume_workflow',**wid,failure='WORKFLOW_CONTEXT_CHANGED')
                await c('reopen_part',filename=name)
                assert len((await c('rebind_workflow',**wid))['bindings'])==2
                done=await c('resume_workflow',**wid)
                assert done['stage']=='completed' and len((await c('list_holes'))['entities'])==1
        else:
            await c('reopen_part',filename=name)
            await c('rebind_workflow',**wid)
            assert (await c('resume_workflow',**wid))['stage']=='completed'
        await lost_save_reply(t)
        print('PASS workflow file boundaries, checkpoint rebind and no duplicate steps')


if __name__=='__main__':asyncio.run(run())
