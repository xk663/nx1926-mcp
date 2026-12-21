"""Exercise the actual MCP schema and the durable recovery path with a simulated Bridge."""
import asyncio
import json
import uuid

import pytest
from acceptance import session, BLOCK
from test_mock import FakeBridge
from mcp_server.server import Plan, TypeAdapter
from mcp_server.nx_client import validate_status, error
from mcp_server.workflows import Workflows, Journal

WORK = 'e'*32
STEPS = [dict(op='create_block',params=BLOCK)]


def test_discovery_and_bad_params(tmp_path, monkeypatch):
    async def run():
        async with FakeBridge() as bridge:
            folder=tmp_path/'nx-ai-bridge'
            folder.mkdir()
            (folder/'token').write_text(bridge.token)
            monkeypatch.setenv('APPDATA',str(tmp_path))
            async with session(bridge.port) as s:
                names={t.name:t.inputSchema for t in (await s.list_tools()).tools}
                assert {'nx_capabilities','get_brep_fingerprint','query_geometry','list_faces','list_holes','list_axes','list_datum_planes',
                    'list_coordinate_systems','resolve_entity','get_entity_signature','measure_entity','collect_model_evidence',
                    'preview_operation','preview_workflow','execute_workflow','get_workflow_status','resume_workflow',
                    'cancel_workflow','collect_workflow_evidence','rebind_workflow'}<=set(names)
                assert {'create_spline_curve','edit_spline_curve','create_through_curves_surface','create_swept_surface',
                    'cam_create_chamfer_tool','cam_create_chamfer_milling','cam_create_drill_tool','cam_create_drilling','cam_verify_toolpath','cam_check_remaining_stock','analyze_continuity','create_mesh_surface','extend_surface','trim_surface','offset_surface','replace_face',
                    'thicken_surface','sew_surfaces','analyze_surface','check_solid_validity','cam_capabilities','cae_capabilities',
                    'cam_create_setup','cam_create_tool','cam_create_pocket_milling','cam_query_toolpath','cae_solve','cae_query_status',
                    'check_design_intent','check_manufacturability','analyze_change_impact','compare_parts','compare_drawings','compare_assemblies'}<=set(names)
                assert {'create_datum_plane','create_datum_axis','create_oriented_cylinder','create_oriented_hole','create_oriented_drilled_hole','create_rectangle_sketch',
                    'add_thread_callout','add_symmetry_centerline','add_weld_symbol','create_parts_list','add_balloon',
                    'create_lofted_body','analyze_surface_gap','cam_create_contour_milling','cam_create_face_milling','cae_solve_distributed','cae_create_mesh','cae_query_mesh_quality','cae_solve_mesh'}<=set(names)
                assert all(x['additionalProperties'] is False for x in names.values())
                assert set(names['check_design_intent']['properties'])=={'work'}
                assert set(names['check_manufacturability']['required'])=={'work','min_edge_mm','min_web_mm','max_depth_diameter'}
                assert names['check_manufacturability']['properties']['min_bottom_mm']['default'] is None
                assert names['get_brep_fingerprint']['required']==['work']
                assert names['analyze_face_intersections']['required']==['work','first','second']
                assert names['analyze_face_intersections']['properties']['tolerance_mm']['default']==.001
                assert names['create_spline_curve']['properties']['closed']['default'] is False
                assert names['create_swept_surface']['required']==['work','ref','profile','guide']
                sample=names['analyze_continuity']['properties']['samples']
                assert (sample['minimum'],sample['default'],sample['maximum'])==(3,129,1025)
                poles=[[0,0,0],[1,0,0],[1,1,0],[0,1,0]]
                rail=dict(ref='sweep',profile='p',guide='a',second_guide='b',third_guide='c')
                steps=[dict(op='create_spline_curve',params=dict(ref='rim',poles=poles,closed=True)),
                       dict(op='create_swept_surface',params=rail)]
                parsed=TypeAdapter(Plan).validate_json(json.dumps(steps),strict=True)
                assert parsed[0].params.closed and parsed[1].params.third_guide=='c'
                body='NX1.body'+'.0123456789ABCDEFABCD'*4
                for invalid in [True,0,.10001,'.001']:
                    args=dict(work=WORK,first=body,second=body,tolerance_mm=invalid)
                    fault=await s.call_tool('analyze_face_intersections',args)
                    assert fault.isError and fault.structuredContent['error']['code']=='BAD_REQUEST'
                assert names['rearrange_drawing_leaders']['required']==['work','sheet']
                assert names['rearrange_drawing_leaders']['properties']['max_shift_mm']['default']==100
                assert names['add_note']['required']==['work','sheet','position','text']
                assert names['add_note']['properties']['angle_deg']['default']==0
                assert names['check_drawing_completeness']['required']==['work','sheet']
                for op,valid,key,invalid in [
                    ('rearrange_drawing_leaders',{},'max_shift_mm',[False,.09,301,'20']),
                    ('add_note',dict(position=[1,2],text='A'),'angle_deg',[True,-361,361,'30'])]:
                    for val in invalid:
                        fault=await s.call_tool(op,dict(valid,work=WORK,sheet='A')|{key:val})
                        assert fault.isError and fault.structuredContent['error']['code']=='BAD_REQUEST'
                for args in ({},dict(work=WORK,ref='1'),dict(work=WORK,ref=99),dict(work=WORK,edit=True)):
                    fault=await s.call_tool('get_brep_fingerprint',args)
                    assert fault.isError and fault.structuredContent['error']['code']=='BAD_REQUEST'
                assert 'check_planar_walls' in names
                walls=dict(work=WORK,ref='NX1.body'+('.'+'A'*20)*4,pull_direction=[0,0,1],min_draft_deg=2,tool_radius_mm=1)
                for invalid in [dict(min_draft_deg=46),dict(tool_radius_mm=0),dict(pull_direction=[0,'1',0]),dict(fix=True)]:
                    assert (await s.call_tool('check_planar_walls',walls|invalid)).structuredContent['error']['code']=='BAD_REQUEST'
                assert 'occurrence_hole' in names['query_geometry']['properties']['kind']['enum']
                loads=names['cae_solve_mesh']['properties']['load']['discriminator']['mapping']
                assert set(loads)=={'force','displacement','pressure','gravity'}
                tet=dict(work=WORK,ref='NX1.cae_object'+('.'+'A'*20)*4,fixed_face='NX1.face'+('.'+'A'*20)*4,
                         material=dict(name='test',e_mpa=210000,nu=.3,density_kg_m3=7850,yield_mpa=235,alpha_per_k=1.2e-5))
                assert names['cae_solve_native']['properties']['load']['discriminator']['mapping']==loads
                assert names['cam_verify_toolpath']['required']==['work','ref']
                native=dict(work=WORK,mesh_refs=[tet['ref']],fixed_face=tet['fixed_face'],material_name='Steel',
                            load=dict(kind='gravity',acceleration_z_mm_s2=-9810),relative_tolerance=.05,undo_history='allow_reset')
                fixture=dict(filename='clamp.prt',sha256='a'*64,translation_mm=[0,0,10])
                cutter=dict(work=WORK,ref='mill',tool_id='NXT0201_005',holder_id='HLD001_00005')
                for op,valid,bad in [('cae_solve_native',native,[dict(mesh_refs=[]),dict(mesh_refs=native['mesh_refs']*6),
                        dict(undo_history=True),dict(material_name='../steel'),dict(relative_tolerance=True),dict(solver='other.exe')]),
                        ('cam_load_library_tool',cutter,[dict(tool_id='mill.prt'),dict(holder_id='HLD001_'),dict(filename='a.prt')]),
                        ('cam_verify_toolpath',dict(work=WORK,ref='mill'),[dict(fixtures=[]),dict(fixtures=[fixture]*9),
                        dict(fixtures=[dict(fixture,filename='../x.prt')]),dict(fixtures=[dict(fixture,sha256='abc')]),
                        dict(fixtures=[dict(fixture,translation_mm=[0,True,0])])])]:
                    for invalid in bad:
                        assert (await s.call_tool(op,valid|invalid)).structuredContent['error']['code']=='BAD_REQUEST'
                for invalid in [dict(kind='pressure',pressure_z_mpa=1),dict(kind='pressure',face=tet['fixed_face'],pressure_z_mpa='1'),
                                dict(kind='gravity',acceleration_z_mm_s2=1e7),dict(kind='gravity',acceleration_z_mm_s2=-1,face='bad')]:
                    assert (await s.call_tool('cae_solve_mesh',dict(tet,load=invalid))).structuredContent['error']['code']=='BAD_REQUEST'
                for name in ('create_drawing_plan','preview_drawing_plan','apply_drawing_plan'):
                    assert names[name]['properties']['include_isometric']['default'] is False
                assert {'align_component_frames','transform_component','replace_component','add_assembly_constraint','delete_assembly_constraint',
                    'solve_assembly','analyze_constraint_conflicts','analyze_degrees_of_freedom','check_clearance','create_bom','suppress_assembly_constraint'}<=set(names)
                relation=names['add_assembly_constraint']
                assert relation['properties']['fix_reference']['default'] is False and 'fix_reference' not in relation['required']
                for op,key in [('add_constraint','ref'),('transform_component','ref'),('check_clearance','first'),('check_interference','second')]:
                    assert names[op]['properties'][key]['pattern']==relation['properties']['component_a']['pattern']
                path='/COMPONENT%20body%202/COMPONENT%20plate%201'
                face='NX1.occurrence_face'+'.0123456789ABCDEFABCD'*4
                args=dict(ref='gap',component_a=path,component_b='B',entity_a=face,entity_b=face,kind='distance',offset_mm=12,
                          angle_deg=0,direction='opposite',reference_coordinate_system='assembly',fix_reference=True)
                step=dict(op='add_assembly_constraint',params=args)
                assert TypeAdapter(Plan).validate_json(json.dumps([step]),strict=True)[0].params.component_a==path
                for invalid in [dict(fix_reference='true'),dict(fix_reference=1),dict(component_b=face),dict(component_a='/A//B'),
                                dict(component_a='/A/'+'B%X'),dict(component_b='/A'*65)]:
                    fault=await s.call_tool('add_assembly_constraint',dict(args,work=WORK)|invalid)
                    assert fault.isError and fault.structuredContent['error']['code']=='BAD_REQUEST'
                for op,kwargs in [('remove_component',{}),('replace_component',dict(filename='piece.prt'))]:
                    fault=await s.call_tool(op,dict(work=WORK,ref=path,**kwargs))
                    assert fault.isError and fault.structuredContent['error']['code']=='BAD_REQUEST'
                assert {'create_drawing_plan','preview_drawing_plan','apply_drawing_plan','check_drawing_completeness',
                        'add_center_mark','add_centerline','add_chamfer_dimension','add_hole_callout','create_hole_table','export_multi_sheet_pdf','export_drawing_dxf'}<=set(names)
                for op,kwargs in [('nx_capabilities',{'exec':'a'}),('query_geometry',dict(work=WORK,kind='any')),
                        ('add_chamfer_dimension',dict(work=WORK,sheet='A',view='top',ref='d',first='A'*20,second='B'*20,position=[12,7],expected=-2)),
                        ('create_parts_list',dict(work=WORK,sheet='A',ref='B',position=[1,2],file='bad')),
                        ('add_balloon',dict(work=WORK,sheet='A',ref='b',view='top',table='B',edge='a',position=[1,2])),
                        ('add_weld_symbol',dict(work=WORK,sheet='A',ref='w',size_mm=-2)),
                        ('add_thread_callout',dict(work=WORK,thread='bad!')),
                        ('add_symmetry_centerline',dict(work=WORK,sheet='x',first=True)),
                        ('create_lofted_body',dict(work=WORK,ref='a',sections=['base','top','side','extra'])),
                        ('create_spline_curve',dict(work=WORK,ref='s',poles=poles,closed=1)),
                        ('edit_spline_curve',dict(work=WORK,ref='s',poles=poles,closed=True)),
                        ('create_swept_surface',dict(rail,work=WORK,third_guide='bad path')),
                        ('analyze_face_intersections',dict(work=WORK,first=body,second='face')),
                        ('check_solid_validity',dict(work=WORK,ref='plate')),
                        ('analyze_continuity',dict(work=WORK,edge='NX1.edge'+('.'+'A'*20)*4,samples=1026,gap_mm=.001,angle_deg=.1,curvature_per_mm=.01)),
                        ('analyze_surface_gap',dict(work=WORK,first='a',second='b',samples=32,gap_mm=-.2)),
                        ('cam_check_remaining_stock',dict(work=WORK,ref='rough',threshold_mm='0.1')),
                        ('cam_check_remaining_stock',dict(work=WORK,ref='rough',threshold_mm=-.01)),
                        ('cam_check_remaining_stock',dict(work=WORK,ref='rough',threshold_mm=.01,output='x.nc')),
                        ('cam_create_chamfer_tool',dict(work=WORK,ref='tip',diameter_mm=8,length_mm=75,flute_length_mm=25,chamfer_length_mm=0)),
                        ('cam_create_chamfer_milling',dict(work=WORK,ref='c',tool='tip',target='NX1.body'+('.'+'A'*20)*4,hole='NX1.hole'+('.'+'A'*20)*4,
                            stock='NX1.body'+('.'+'B'*20)*4,rpm='1200',feed_mm_min=100,tolerance_mm=.01,clearance_mm=10)),
                        ('cam_create_chamfer_milling',dict(work=WORK,ref='c',tool='tip',target='NX1.body'+('.'+'A'*20)*4,hole='NX1.hole'+('.'+'A'*20)*4,
                            stock='NX1.body'+('.'+'B'*20)*4,rpm=1200,feed_mm_min=100,tolerance_mm=.01,clearance_mm=10,output='x.nc')),
                        ('cam_create_drill_tool',dict(work=WORK,ref='bit',diameter_mm=8,length_mm=75,flute_length_mm=30,point_angle_deg=180)),
                        ('cam_create_drill_tool',dict(work=WORK,ref='bit',diameter_mm='8',length_mm=75,flute_length_mm=30,point_angle_deg=118)),
                        ('cam_create_drilling',dict(work=WORK,ref='c',tool='bit',target='NX1.body'+('.'+'A'*20)*4,hole='NX1.hole'+('.'+'A'*20)*4,
                            approach_mm=3,breakthrough_mm=1,rpm=1200,feed_mm_min=100,tolerance_mm=.01,clearance_mm=10,post=True)),
                        ('cam_create_drilling',dict(work=WORK,ref='c',tool='bit',target='NX1.body'+('.'+'A'*20)*4,hole='NX1.hole'+('.'+'A'*20)*4,
                            approach_mm=3,breakthrough_mm=-1,rpm=1200,feed_mm_min=100,tolerance_mm=.01,clearance_mm=10)),
                        ('cam_create_contour_milling',dict(work=WORK,ref='c',tool='mill',target='NX1.body'+('.'+'A'*20)*4,
                            stock_top_mm=1,stock_side_mm=1,depth_mm=2,rpm=1000,feed_mm_min=300,allowance_mm=.1,tolerance_mm=.01,
                            clearance_mm=10,faces=['NX1.face'+('.'+'A'*20)*4]*3)),
                        ('cam_create_face_milling',dict(work=WORK,ref='f',face='bad',rpm=0)),
                        ('cae_create_mesh',dict(work=WORK,ref='NX1.body'+('.'+'A'*20)*4,size_mm=3,max_elements=20000,undo_history=True)),
                        ('cae_create_mesh',dict(work=WORK,ref='NX1.body'+('.'+'A'*20)*4,size_mm=3,max_elements=20001,undo_history='allow_reset')),
                        ('check_drawing_completeness',dict(work=WORK,sheet='A',required_dimensions=[dict(ref='bore',expected=5,unit='mm',max_error=True)])),
                        ('check_drawing_completeness',dict(work=WORK,sheet='A',required_dimensions=[dict(ref='bore',expected=5,unit='mm',max_error=.01,extra=True)])),
                        ('align_component_frames',dict(work=WORK,ref='frame',component_a='part',component_b='another',planes_a=['fake'],planes_b=[])),
                        ('create_oriented_cylinder',dict(work=WORK,ref='a',origin=[0,0,0],direction=[0,1],diameter=2,height=8)),
                        ('cae_solve_mesh',dict(work=WORK,ref='invalid',load={'kind':'file'})),
                        ('cae_query_mesh_quality',dict(work=WORK,ref='../file.fem')),
                        ('cae_solve_distributed',dict(work=WORK,load={'kind':'arbitrary'})),
                        ('check_design_intent',dict(work=WORK,pixels=[[0,0,0]])),
                        ('check_manufacturability',dict(work=WORK,min_edge_mm=1,max_depth_diameter=2,min_web_mm=0,image='unused')),
                        ('check_manufacturability',dict(work=WORK,min_edge_mm=1,max_depth_diameter=2,min_web_mm=0,min_bottom_mm=-1)),
                        ('cam_capabilities',dict(path='other')),('cae_capabilities',dict(shell=True)),
                        ('cam_create_setup',dict(work=WORK,template='unknown')),
                        ('cam_verify_toolpath',dict(work=WORK,ref='rough',output='a.nc')),
                        ('analyze_continuity',dict(work=WORK,edge='NX1.edge'+('.'+'A'*20)*4,samples=2,gap_mm=.001,angle_deg=.1,curvature_per_mm=.01)),
                        ('create_mesh_surface',dict(work=WORK,ref='a',primary=['a'],cross=['b','c'])),
                        ('offset_surface',dict(work=WORK,ref='a',target='b',offset_mm=0)),
                        ('extend_surface',dict(work=WORK,ref='a',edge='bad',distance_mm=-1)),
                        ('trim_surface',dict(work=WORK,ref='a',target='b',boundary='c',keep_point=[1,2],direction=[0,0,-1])),
                        ('preview_workflow',dict(work=WORK,steps=[dict(op='trim_surface',params=dict(ref='cut',target='sheet',boundary='s',keep_point=[0,1,2],direction=[0,0,'-1']))])),
                        ('replace_face',dict(work=WORK,ref='a',target='b',replacement='c')),
                        ('cam_create_tool',dict(work=WORK,ref='C',diameter_mm=0,length_mm=60,flute_length_mm=10)),
                        ('cae_query_status',dict(work=WORK,solution_id='../test')),
                        ('cae_solve',dict(work=WORK,ref='a',nx=2,ny=3,material={},force_z_n=10)),
                        ('create_spline_curve',dict(work=WORK,ref='s',poles=[[0,0,0]])),
                        ('thicken_surface',dict(work=WORK,ref='t',target='s',thickness_mm=-1)),
                        ('compare_parts',dict(work=WORK,baseline_id='../file')),
                        ('check_manufacturability',dict(work=WORK,min_edge_mm='0',max_depth_diameter=2,min_web_mm=0)),
                        ('create_drawing_plan',dict(work=WORK,sheet='A',reserve_bottom='0')),
                        ('create_drawing_plan',dict(work=WORK,sheet='A',include_isometric='true')),
                        ('apply_drawing_plan',dict(work=WORK,sheet='A',plan_id='A'*20,include_isometric=1)),
                        ('preview_drawing_plan',dict(work=WORK,sheet='A',plan_id='A'*20,include_isometric=True,extra=4)),
                        ('query_geometry',dict(work=WORK,kind='occurrence_hole',limit=257)),
                        ('transform_component',dict(work=WORK,ref='A',translation=[0,0,0],angle_deg=361)),
                        ('check_clearance',dict(work=WORK,first='NX1.occurrence_face'+('.'+'A'*20)*4,second='B')),
                        ('check_interference',dict(work=WORK,first='NX1.component_occurrence'+('.'+'A'*20)*3,second='B')),
                        ('suppress_assembly_constraint',dict(work=WORK,ref='A',suppressed='true')),
                        ('create_bom',dict(work=WORK,output='x.txt')),
                        ('apply_drawing_plan',dict(work=WORK,sheet='A',plan_id='abc')),
                        ('create_hole_table',dict(work=WORK,sheet='A',view='top',ref='ht',origin='A'*20,circles=[],position=[0,0])),
                        ('export_multi_sheet_pdf',dict(work=WORK,sheets=['A'],filename='drawing.pdf')),
                        ('export_drawing_dxf',dict(work=WORK,sheet='A',filename='drawing.prt')),
                        ('list_faces',dict(work=WORK,limit='5')),('list_holes',dict(work=WORK,offset=-1)),
                        ('list_faces',dict(work=WORK,limit=True)),('list_axes',dict(work=WORK,limit=257)),
                        ('list_datum_planes',dict(work=WORK,extra=1)),('resolve_entity',dict(work=WORK,ref='../bad')),
                        ('preview_operation',dict(work=WORK,ops=[dict(op='create_sheet',params={})])),
                        ('preview_workflow',dict(work=WORK,steps=json.dumps(STEPS))),
                        ('preview_workflow',dict(work=WORK,steps=[dict(op='add_note',params=dict(sheet='A',position=[2,3],text='x',angle_deg=361))])),
                        ('preview_workflow',dict(work=WORK,steps=[dict(op='rearrange_drawing_leaders',params=dict(sheet='A'))])),
                        ('preview_workflow',dict(work=WORK,steps=[dict(op='suppress_ref',params=dict(ref='a',suppressed='true'))])),
                        ('preview_workflow',dict(work=WORK,steps=[dict(op='screenshot',params=dict(filename='x.png'))])),
                        ('preview_workflow',dict(work=WORK,steps=[dict(op='save_as',params={})])),
                        ('preview_workflow',dict(work=WORK,steps=[dict(op='new_part',params=dict(filename='../new.prt'))])),
                        ('rebind_workflow',dict(work=WORK,workflow_id=WORK,saved_hash='x')),
                        ('resume_workflow',dict(work=WORK,workflow_id=WORK,max_steps=0)),
                        ('get_workflow_status',dict(workflow_id='../bad'))]:
                    result=await s.call_tool(op,kwargs)
                    assert result.isError and result.structuredContent['error']['code']=='BAD_REQUEST',op
                assert not bridge.requests
    asyncio.run(run())


class Bridge:
    token='1'*64
    def __init__(self,mode):
        self.calls=[]
        self.mode=mode
        self.checkpoint='A'*20
        self.state='unknown'

    async def call(self,op,params,timeout=0,request_id=None):
        self.calls.append(op)
        rid=request_id or uuid.uuid4().hex
        data={}
        if op=='sys.status':
            data=dict(work=WORK,session='S',part=dict(path='a.prt'),tools=['collect_model_evidence'])
        elif op=='collect_model_evidence':
            data=dict(work=WORK,session='S',part=dict(path='a.prt'),checkpoint=self.checkpoint)
        elif op in ('create_block','add_center_mark','transform_component'):
            assert params['expected_checkpoint']==self.checkpoint
            if self.mode=='rollback':
                result=error(rid,'NX_EXCEPTION','failure','inspect')
                result['error']['rollback']='succeeded'
                return result
            self.checkpoint='B'*20
            self.result=dict(id=rid,ok=True,data=dict(checkpoint=self.checkpoint,created_entities=[]))
            if self.mode=='disconnect':
                return dict(error(rid,'DISCONNECTED','dropped','inspect'),recovery=dict(state='unknown'))
            await asyncio.sleep(.03)
            return self.result
        elif op=='sys.request_status':
            assert params['request_id']==self.result['id']
            data=dict(state=self.state,result=self.result if self.state=='completed' else None)
        return dict(id=rid,ok=True,data=data)


@pytest.mark.parametrize('mode,steps',[(m,STEPS) for m in ['disconnect','corrupt','rollback','race','changed']]+[
    (m,[step]) for m in ['disconnect','rollback'] for step in [dict(op='add_center_mark',params=dict(sheet='A',ref='M',view='top',first='A'*20)),
    dict(op='transform_component',params=dict(ref='base',translation=[0,0,1]))]])
def test_workflow_recovery(tmp_path,monkeypatch,mode,steps):
    monkeypatch.setenv('LOCALAPPDATA',str(tmp_path))
    root=tmp_path/'nx-ai-bridge/parts'
    root.mkdir(parents=True)
    async def run():
        client=Bridge(mode)
        host=Workflows(client,TypeAdapter(Plan))
        plan=await host.call('preview_workflow',dict(work=WORK,steps=steps))
        wid=plan['data']['workflow_id']
        args=dict(work=WORK,workflow_id=wid,max_steps=1)
        if mode=='corrupt':
            path=Journal(wid,client).path('plan')
            path.write_bytes(path.read_bytes().replace(b'plate',b'other'))
        if mode=='changed':client.checkpoint='C'*20
        if mode=='race':
            a,b=await asyncio.gather(host.call('execute_workflow',args),host.call('execute_workflow',args))
            assert a['ok']!=b['ok'] and client.calls.count('create_block')==1
            return
        result=await host.call('execute_workflow',args)
        assert not result['ok']
        if mode=='disconnect':
            assert result['error']['code']=='WORKFLOW_PENDING'
            resumed=Workflows(client,TypeAdapter(Plan))
            assert (await resumed.call('resume_workflow',args))['error']['code']=='WORKFLOW_PENDING'
            pending=await resumed.call('get_workflow_status',dict(workflow_id=wid))
            assert pending['data']['pending_id']==client.result['id'] and pending['data']['request_state']=='unknown'
            client.state='completed'
            assert (await resumed.call('resume_workflow',args))['data']['stage']=='completed'
            assert client.calls.count(steps[0]['op'])==1
        elif mode=='rollback':
            assert result['error']['rollback']=='succeeded' and result['error']['failed_step']==0
        else:
            assert result['error']['code']==('WORKFLOW_RECORD_INVALID' if mode=='corrupt' else 'WORKFLOW_CONTEXT_CHANGED')
            assert 'create_block' not in client.calls
    asyncio.run(run())


def test_nested_id_must_match():
    with pytest.raises(ValueError):
        validate_status(dict(state='completed',result=dict(ok=True,id='other',data={})), 'original')



def test_portable_boundary_is_invalidated_by_edit_or_pending_step():
    from mcp_server.workflows import Stop
    steps=[dict(op='save_as',params={'filename':'a.prt'}),dict(op='export_step'),dict(op='screenshot')]
    saved=dict(path='a.prt',saved_hash='hash',model_digest='digest',portable=True)
    results=[dict(data=saved),dict(data={}),dict(data={})]
    status=dict(stage='paused',next_step=3,path='a.prt')
    assert Workflows.saved_boundary(steps,results,status)==saved
    with pytest.raises(Stop):Workflows.saved_boundary(steps,results,dict(status,stage='pending'))
    with pytest.raises(Stop):Workflows.saved_boundary(steps,results,dict(status,path='b.prt'))
    steps[1]={'op':'create_block'}
    with pytest.raises(Stop):Workflows.saved_boundary(steps,results,status)
    steps[1]=dict(op='set_work',params={'filename':'a.prt'})
    results[1]=dict(data=dict(saved,portable=False,model_digest='changed'))
    with pytest.raises(Stop):Workflows.saved_boundary(steps,results,status)
