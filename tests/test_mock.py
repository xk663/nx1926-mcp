"""No NX, NXOpen, real files or production secrets required."""
import asyncio
import json
import uuid

import pytest
from acceptance import session, BLOCK
from mcp_server.nx_client import Client, error, LIMIT


DROP_REPLY = ('get_brep_fingerprint','query_geometry','preview_drawing_plan','apply_drawing_plan','check_drawing_completeness','cam_check_remaining_stock','cam_create_chamfer_tool','cam_create_chamfer_milling','cam_create_drill_tool','cam_create_drilling','cam_create_contour_milling','align_component_frames','create_oriented_cylinder','create_oriented_drilled_hole','cae_create_mesh','cae_query_mesh_quality','cae_solve_mesh','create_parts_list','add_balloon','add_thread_callout','add_symmetry_centerline','add_weld_symbol',
              'add_note','rearrange_drawing_leaders','create_lofted_body','analyze_surface_gap','cam_create_face_milling','cae_solve_distributed','cam_load_library_tool','cae_solve_native',
              'create_datum_axis','create_datum_plane','create_rectangle_sketch','create_oriented_hole','drop','new_part','save_as','set_work','export_step','cam_create_pocket_milling','cam_verify_toolpath','cae_solve','create_swept_surface',
              'check_planar_walls','check_design_intent','check_manufacturability','analyze_continuity','create_mesh_surface','extend_surface',
              'create_spline_curve','edit_spline_curve','analyze_face_intersections','check_solid_validity',
              'trim_surface','offset_surface','replace_face','add_chamfer_dimension','add_assembly_constraint',
              'add_constraint','transform_component','check_interference','check_clearance','solve_assembly',
              'analyze_constraint_conflicts','replace_component','remove_component','suppress_assembly_constraint','delete_assembly_constraint')


class FakeBridge:
    def __init__(self):
        self.requests = []
        self.seen = set()
        self.token = uuid.uuid4().hex * 2

    async def __aenter__(self):
        self.srv = await asyncio.start_server(self.handle, "127.0.0.1", 0)
        self.port = self.srv.sockets[0].getsockname()[1]
        self.client = Client(self.port, self.token)
        return self

    async def __aexit__(self, *args):
        self.srv.close()
        await self.srv.wait_closed()

    async def handle(self, reader, writer):
        try:
            while line := await reader.readline():
                req = json.loads(line)
                rid, op = req["id"], req["op"]
                self.requests.append(op)
                reply = dict(id=rid, ok=True, data={"part": "测试板"}, ms=1)
                if req["token"] != self.token:
                    reply = error(rid, "AUTH_FAILED", "rejected", "install")
                elif rid in self.seen:
                    reply = error(rid, "DUPLICATE_ID", "duplicate", "request_status")
                elif op == "sys.request_status":
                    reply["data"] = {"state": "running"}
                elif op in DROP_REPLY:
                    return
                elif op == "timeout":
                    await asyncio.sleep(0.3)
                    return
                elif op == "mismatch":
                    reply["id"] = "different"
                elif op == "bad":
                    writer.write(b"invalid-json\n")
                    return
                elif op == "create_block":
                    reply = error(rid, "REF_EXISTS", "plate", "choose a new ref")
                self.seen.add(rid)
                packet = json.dumps(reply, ensure_ascii=False).encode() + b"\n"
                for chunk in (packet[:3], packet[3:-4], packet[-4:]):
                    writer.write(chunk)
                    await writer.drain()
                    await asyncio.sleep(0)
        finally:
            writer.close()


@pytest.mark.parametrize(("op","code"),[(op,"DISCONNECTED") for op in DROP_REPLY]+[("mismatch","ID_MISMATCH"),
                                       ("timeout","TIMEOUT"),("bad","BAD_RESPONSE")])
def test_lost_reply_never_replays(op,code):
    async def run():
        async with FakeBridge() as fake:
            result = await fake.client.call(op, timeout=0.1)
            assert result["error"]["code"] == code
            assert result["recovery"] == {"state":"running"}
            assert fake.requests == [op, "sys.request_status"]
            assert (await fake.client.call("sys.status"))["data"]["part"]=="测试板"
    asyncio.run(run())


def test_duplicate_auth_framing_and_limits():
    async def run():
        async with FakeBridge() as fake:
            assert (await Client(fake.port, "wrong").call("sys.status"))["error"]["code"]=="AUTH_FAILED"
            reader, writer = await asyncio.open_connection("127.0.0.1",fake.port)
            wire = json.dumps(dict(id="dup", op="sys.status", params={},token=fake.token)).encode()+b"\n"
            writer.write(wire[:8])
            await writer.drain()
            writer.write(wire[8:]+wire)
            assert json.loads(await reader.readline())["ok"]
            assert json.loads(await reader.readline())["error"]["code"]=="DUPLICATE_ID"
            writer.close()
            for arg, code in [(float("nan"),"BAD_REQUEST"),("x"*LIMIT,"TOO_LARGE")]:
                assert (await fake.client.call("huge",{"a":arg}))["error"]["code"]==code
            assert "huge" not in fake.requests
        assert (await fake.client.call("sys.status"))["error"]["code"]=="BRIDGE_DOWN"
    asyncio.run(run())


def test_stdio_calls_and_schema(tmp_path, monkeypatch):
    async def run():
        async with FakeBridge() as fake:
            monkeypatch.setenv("APPDATA", str(tmp_path))
            folder = tmp_path / "nx-ai-bridge"
            folder.mkdir()
            (folder/"token").write_text(fake.token)
            async with session(fake.port) as s:
                tools=(await s.list_tools()).tools
                names={t.name for t in tools}
                assert {"nx_status","create_block","batch","export_pdf","get_sheet_layout",
                        "fill_title_block","insert_title_table","fit_base_view","set_dimension_tolerance",
                        "add_geometric_tolerance","add_composite_geometric_tolerance",
                        "add_datum_symbol","add_surface_finish","list_drafting_symbols"}<=names
                assert not {"python_exec","eval","shell"} & names
                assert len((await s.list_prompts()).prompts)==3
                assert len((await s.list_resources()).resources)==3
                assert (await s.call_tool("nx_status",{})).structuredContent["data"]["part"]=="测试板"
                block=dict(BLOCK,work="1"*32)
                symbol=dict(work="1"*32,sheet="Plate",view="top",ref="sym",edge="edge",position=[100,150])
                r=await s.call_tool("create_block",block)
                assert r.isError and r.structuredContent["error"]["code"]=="REF_EXISTS"
                op_name="add_composite_geometric_tolerance"
                upper=dict(tolerance_mm=.25,datums=["A","B"])
                lower=dict(tolerance_mm=.08)
                frame=dict(symbol,characteristic="position",segments=[upper,lower])
                assert not (await s.call_tool(op_name,frame)).isError
                assert not (await s.call_tool(op_name,dict(frame,segments=[dict(upper,material_modifier="MMC",datum_modifiers=["none","LMC"]),lower,dict(tolerance_mm=.06),dict(tolerance_mm=.02)]))).isError
                for op,args in [
                    ('check_manufacturability',dict(work='1'*32,min_edge_mm=0,min_web_mm=2,max_depth_diameter=0)),
                    ('check_manufacturability',dict(work='1'*32,min_edge_mm=0,min_web_mm=2,max_depth_diameter=5,direction=[0,0,1])),
                    (op_name,dict(frame,segments=[upper])),
                    (op_name,dict(frame,segments=[upper]*129)),
                    (op_name,dict(frame,segments=[upper,dict(lower,material_modifier="M")])),
                    (op_name,dict(frame,segments=[dict(upper,datum_modifiers=["X","LMC"]),lower])),
                    ("add_geometric_tolerance",dict(symbol,characteristic="position",tolerance_mm=.2,
                                                   material_modifier="circled-M")),
                    (op_name,dict(frame,segments=[upper,dict(lower,datums=["AA"])])),
                    (op_name,dict(frame,segments=[upper,dict(lower,tolerance_mm=-1)])),
                    (op_name,dict(frame,segments=[upper,dict(lower,other="unsupported")])),
                    (op_name,dict(frame,characteristic="parallelism")),
                    ("create_block",dict(block,size=[0,1,1])),("create_block",dict(block,origin=[0,1])),
                    ("create_block",dict(block,ref="bad!")),("save_as",dict(work="empty",filename="../outside.prt")),
                    ("add_datum_symbol",dict(symbol,letter="<A>")),
                    ("add_surface_finish",dict(symbol,parameter="Ra",value_um=-1,removal="required")),
                    ("add_geometric_tolerance",dict(symbol,characteristic="flatness",tolerance_mm=0)),
                    ("set_dimension_tolerance",dict(work="1"*32,sheet="Plate",dimension="cut",
                                                    style="deviation",expected=20,upper=0.1,lower=0,decimals=9)),
                    ("create_sheet",dict(work="empty",sheet="图纸",template="company",template_file="../bad.prt")),
                    ("fit_base_view",dict(work="empty",sheet="A3",ref="top",direction="Top",zone=[2,3],scale=1)),
                    ("fill_title_block",dict(work="empty",sheet="A3",fields=[])),
                    ("fill_title_block",dict(work="empty",sheet="A3",
                         fields=[dict(kind="native",label="Title",value="<W@bad>")])),
                    ("batch",dict(work="empty",ops=[{"op":"save_as","params":{"filename":"bad.prt"}}])),
                    ("batch",dict(work="empty",ops=[{"op":"create_block","params":BLOCK}],atomic=False)),
                    ("pattern_linear",dict(work="empty",ref="a",seed="b",pitch=1,count=999))]:
                    assert (await s.call_tool(op,args)).isError
                assert fake.requests==["sys.status","create_block",op_name,op_name]
    asyncio.run(run())

