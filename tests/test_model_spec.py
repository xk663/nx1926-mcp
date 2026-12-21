import asyncio
import uuid

import pytest
from acceptance import session
from p1 import sample
from round_features import CASES, flange_pocket, flange_slot, shaft_rib
from test_mock import FakeBridge
from mcp_server.server import Steps, TypeAdapter
from mcp_server.model_spec import MODEL_TOOLS, ModelPlans, ReferenceModelSpec, compare, compile_plan
from mcp_server.workflows import Stop
from mcp_server.nx_client import error


def test_brep_spec_without_nx():
    spec=sample(holes=[dict(kind='through',ref='bore',x='b',y='y',diameter='d')])
    plan=compile_plan(ReferenceModelSpec.model_validate(spec).model_dump(mode='json',exclude_none=True),TypeAdapter(Steps))
    assert plan['brep_source']=='spec'
    assert plan['expected']['brep']==dict(face_count=7,edge_count=14,vertex_count=8,
        surface_types={'Planar':6,'Cylindrical':1},adjacency_types={'Planar/Planar':12,'Cylindrical/Planar':2},
        cylinder_diameters_mm=[6])


def test_brep_measurement_tolerance_and_connectivity():
    fp=dict(face_count=3,edge_count=2,vertex_count=0,surface_types={'Planar':2,'Cylindrical':1},
            face_types=['Cylindrical','Planar','Planar'],adjacency=[[0,1],[0,2]],
            adjacency_types={'Cylindrical/Planar':2},cylinder_diameters_mm=[6.],
            face_bounds_mm=[[-3,-3,0,3,3,10],[-3,-3,0,3,3,0],[-3,-3,10,3,3,10]])
    expected=dict(brep=ModelPlans.full_brep(fp),holes=[],min=[-3,-3,0],max=[3,3,10])
    plan=dict(expected=expected,brep_source='nx_preview',ops=[],sequence=[])
    measures=dict(healthy=True,mass_props=dict(solid_count=1),bbox=dict(min=expected['min'],max=expected['max']))
    live=dict(holes=[],features=[],checkpoint='read',measures=measures)
    for changes,field in [({'cylinder_diameters_mm':[6.0009]},None),
                          ({'cylinder_diameters_mm':[6.0011]},'brep.cylinder_diameters_mm[0]'),
                          ({'adjacency':[[0,1],[0,1]]},'brep.adjacency'),
                          ({'vertex_count':1},'brep.vertex_count')]:
        measures['brep']=dict(fp,**changes)
        result=compare(plan,live)
        assert result['matches']==(field is None)
        assert [x['field'] for x in result['differences']]==([field] if field else [])
    for bad in (None, {}, dict(fp,adjacency=[[0,3],[0,2]]),dict(fp,cylinder_diameters_mm=[float('nan')]),
                dict(fp,face_bounds_mm=[[0]*5]*3),dict(fp,surface_types={'Planar':3})):
        with pytest.raises(Stop) as issue:ModelPlans.full_brep(bad)
        assert issue.value.detail['code']=='BAD_RESPONSE'


def test_round_feature_plan_boundaries():
    async def run():
        async with FakeBridge() as fake, session(fake.port) as s:
            for case in CASES:
                spec, (volume, lo, hi) = case()
                result = await s.call_tool('create_model_plan', dict(spec=spec))
                assert not result.isError
                plan = result.structuredContent['data']
                assert plan['expected'] == dict(volume_mm3=pytest.approx(volume), min=lo, max=hi, holes=[], brep={})
                assert plan['brep_source']=='preview_required'
                assert plan['ops'][-1]['params']['mode'] == ('unite' if case is shaft_rib else 'subtract')

            async def reject(spec, code):
                result = await s.call_tool('preview_model_plan', dict(work='1'*32, spec=spec))
                assert result.isError and result.structuredContent['error']['code'] == code

            pocket, _ = flange_pocket()
            slot, _ = flange_slot()
            rib, _ = shaft_rib()
            frame = dict(origin=['zero']*3, x_axis=['pitch','zero','zero'], y_axis=['zero','pitch','zero'])
            for spec in (dict(pocket, datum_plane='local_XY', coordinate_system=frame),
                         dict(pocket, pockets=pocket['pockets']*2), dict(pocket, slots=slot['slots']),
                         dict(pocket, holes=[dict(kind='through', ref='bore', x='y', y='zero', diameter='d')]),
                         dict(slot, slots=[dict(slot['slots'][0], depth='depth')]),
                         dict(rib, stock=pocket['stock']), dict(pocket, stock=rib['stock']),
                         sample('shaft', shell_wall='cb'), sample('flange', steps=pocket['pockets']),
                         sample('shaft', fillets=[dict(ref='f', edge='min_min', size='small')])):
                await reject(spec, 'API_UNVERIFIED')
            await reject(dict(pocket, pockets=[dict(pocket['pockets'][0], depth='h')]), 'SPEC_INVALID')
            # The farthest corner (40, 30) and the farthest slot tip (±50, 0) touch the rim.
            pocket['dimensions']['left']['value'] = 20
            pocket['dimensions']['bottom']['value'] = 18
            await reject(pocket, 'SPEC_INVALID')
            rib['dimensions']['left']['value'] = -30
            await reject(rib, 'SPEC_INVALID')
            slot['slots'][0]['x'] = 'b'
            for offset in (-35, 35):
                slot['dimensions']['b']['value'] = offset
                await reject(slot, 'SPEC_INVALID')
            assert not fake.requests
    asyncio.run(run())


def test_local_corner_plan_boundaries():
    async def run():
        async with FakeBridge() as fake, session(fake.port) as s:
            frame=dict(origin=['zero']*3,x_axis=['pitch','zero','zero'],y_axis=['zero','pitch','zero'])
            spec=sample(shell_wall='cb',chamfers=[dict(ref='cut',edge='max_min',size='small')])
            spec.update(datum_plane='local_XY',coordinate_system=frame)
            result=await s.call_tool('create_model_plan',dict(spec=spec))
            assert not result.isError
            bad=await s.call_tool('preview_model_plan',dict(work='1'*32,spec=dict(spec,shell_wall='small')))
            assert bad.isError and bad.structuredContent['error']['code']=='API_UNVERIFIED'
            assert not fake.requests
    asyncio.run(run())


def test_model_schema_and_discovery():
    async def run():
        async with FakeBridge() as fake, session(fake.port) as s:
            names={t.name for t in (await s.list_tools()).tools}
            assert set(MODEL_TOOLS)|{'create_datum_plane','create_datum_axis','create_rectangle_sketch','create_oriented_hole','create_plane_sketch','create_plate_draft','create_drilled_hole','create_internal_thread'}<=names
            for changes,code in [({'source':'assumed'},'SPEC_UNCONFIRMED'),({'source':'unknown','value':None},'SPEC_UNCONFIRMED'),
                                 ({'confidence':1.1},'BAD_REQUEST'),({'value':'12'},'BAD_REQUEST'),({'other':1},'BAD_REQUEST'),
                                 ({'value':-2},'SPEC_INVALID'),({'source':'auto'},'BAD_REQUEST')]:
                spec=sample()
                spec['dimensions']['h'].update(changes)
                result=await s.call_tool('preview_model_plan',dict(work='1'*32,spec=spec))
                assert result.isError and result.structuredContent['error']['code']==code
            for name,params in [('create_datum_plane',dict(origin=[0,0,0],normal=[1,2])),('create_datum_axis',dict(origin=[0,0,0],direction=[1,0,'1'])),
                    ('create_rectangle_sketch',dict(origin=[0,0,0],x_axis=[1,0,0],y_axis=[0,1,0],width=0,height=3,width_expression='x',height_expression='y')),
                    ('create_oriented_hole',dict(target='plate',entry=[0,0,0],direction=[0,0,-1],depth=1,diameter=3,expression='a',other=1))]:
                assert (await s.call_tool(name,dict(work='1'*32,ref='n',**params))).structuredContent['error']['code']=='BAD_REQUEST'
            assert not fake.requests
    asyncio.run(run())


@pytest.mark.parametrize('mode',['rollback','disconnect','evidence','recover','missing_twice','unknown','wrong_id',
                                 'changed_session','changed_work','changed_checkpoint','screenshot_timeout'])
def test_model_no_replay(monkeypatch,tmp_path,mode):
    monkeypatch.setenv('LOCALAPPDATA',str(tmp_path))
    (tmp_path/'nx-ai-bridge/parts').mkdir(parents=True)
    brep=dict(face_count=6,edge_count=12,vertex_count=8,surface_types={'Planar':6},face_types=['Planar']*6,
              adjacency_types={'Planar/Planar':12},cylinder_diameters_mm=[],face_bounds_mm=[[0]*6]*6,
              adjacency=[[a,b] for a in range(6) for b in range(a+1,6) if a+b!=5])

    class Client:
        token='1'*64
        commits=0
        shots=[]
        lookups=[]

        async def call(self,op,params,timeout,request_id=None):
            rid=request_id or uuid.uuid4().hex
            data={}
            if op=='nx_capabilities':
                data=dict(batch_session=False,model_verification=1,brep_verification=1)
            if op=='get_brep_fingerprint':
                assert params==dict(work='1'*32,expected_checkpoint='b')
                data=brep
            if op=='collect_model_evidence':
                data=dict(session='s',work='1'*32,checkpoint='a',features=[],components=[],bodies=[],expressions=[],sheets=[])
                if 'expected_checkpoint' in params:
                    assert params==dict(work='1'*32,expected_checkpoint='b')
                    data.update(checkpoint='b',features=[dict(ref='stock',suppressed=False)],holes=[],
                                measures=dict(healthy=True,bbox={'min':[0]*3,'max':[100,60,20]},
                                              mass_props=dict(solid_count=1,volume_mm3=120000,mass_kg=1)))
                    if mode.startswith('changed_'):data[mode[8:]]='changed'
            if op=='preview_operation':
                assert params['expected_checkpoint']=='a'
                data=dict(committed=False,rollback='succeeded',projected=dict(mass_props=dict(mass_kg=1),brep=brep))
            if op=='batch':
                self.commits+=1
                assert params['atomic'] and params['expected_model']['mass_kg']==1
                assert params['expected_model']['brep']==brep
                if mode=='disconnect':
                    return dict(error(rid,'DISCONNECTED','test','inspect'),recovery=dict(state='unknown'))
                if mode=='rollback':
                    result=error(rid,'MODEL_MISMATCH','test','inspect')
                    result['error']['rollback']='succeeded'
                    return result
                data=dict(checkpoint='b')
            if op=='screenshot':
                assert params['expected_checkpoint']=='b' and params['work']=='1'*32
                self.shots.append((rid,params['filename']))
                if mode=='evidence':return error(rid,'NX_EXCEPTION','test','inspect')
                if mode=='screenshot_timeout':return dict(error(rid,'TIMEOUT','test','inspect'),recovery=dict(state='unknown'))
                if len(self.shots)==1 or mode=='missing_twice':return error(rid,'OUTPUT_MISSING','test','inspect')
                data=dict(path=params['filename'])
            if op=='sys.request_status':
                first=self.shots[0][0];assert params==dict(request_id=first)
                self.lookups.append(first)
                data=dict(state='completed',result=error('wrong' if mode=='wrong_id' else first,'OUTPUT_MISSING','test','inspect'))
                if mode=='unknown':data=dict(state='unknown')
            return dict(id=rid,ok=True,data=data)

    async def run():
        client=Client()
        plans=ModelPlans(client,TypeAdapter(Steps))
        spec=sample()
        args=dict(work='1'*32,spec=ReferenceModelSpec.model_validate(spec).model_dump(mode='json',exclude_none=True))
        preview=await plans.call('preview_model_plan',args)
        args.update(preview_id=preview['data']['preview_id'])
        result=await plans.call('apply_model_plan',args)
        problem=result.get('error',{})
        if mode=='disconnect':
            assert problem['model_checkpoint']=='a' and problem['request_id']==result['id']
        if mode=='rollback':
            assert problem['rollback']=='succeeded'
        if mode=='recover':
            data=result['data']
            assert data['committed'] and data['comparison']['matches']
            assert data['screenshot']['recovered_from']==dict(code='OUTPUT_MISSING',request_id=client.shots[0][0])
        elif client.shots:
            assert problem['committed'] and problem['model_request_id']==result['id']
            if mode.startswith('changed_'):assert problem['code']=='WORKFLOW_CONTEXT_CHANGED'
            if mode=='missing_twice':
                assert problem['request_id']==client.shots[-1][0] and problem['missing_screenshot_request_id']==client.shots[0][0]
        if client.shots:
            assert len(client.shots)==(2 if mode in ('recover','missing_twice') else 1)
            assert len(set(name for _,name in client.shots))==len(client.shots)
            assert len(client.lookups)==(0 if mode in ('screenshot_timeout','evidence') else 1)
        assert (await plans.call('apply_model_plan',args))['error']['code']=='MODEL_PLAN_USED'
        assert client.commits==1
    asyncio.run(run())
