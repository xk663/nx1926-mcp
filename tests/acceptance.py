"""Real stdio -> TCP -> interactive NX. Only write to newly created parts."""
import asyncio
import json
import math
import os
from pathlib import Path
import sys
import time
import uuid
from contextlib import asynccontextmanager

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

ROOT = Path(__file__).resolve().parents[1]
BLOCK = dict(ref="plate", origin=[0, 0, 0], size=[100, 60, 20])
HOLE = dict(ref="hole", target="plate", center=[50, 30], diameter=20, expression="bore_d")


@asynccontextmanager
async def session(port=None, *, mode="full"):
    server = StdioServerParameters(command=sys.executable, args=[str(ROOT / "mcp_server/server.py")],
                                  env={"NX_TOOL_MODE":mode,"NX_BRIDGE_PORT": str(port or os.getenv("NX_BRIDGE_PORT", 49527)),
                                       "PYTHONUTF8": "1", "LOCALAPPDATA": os.environ["LOCALAPPDATA"],
                                       "APPDATA": os.environ["APPDATA"], "PYTHONDONTWRITEBYTECODE":"1"})
    async with stdio_client(server) as streams, ClientSession(*streams) as s:
        await s.initialize()
        yield s


class Trial:
    def __init__(self, s):
        self.session = s
        self.prefix = "nx" + uuid.uuid4().hex[:10]
        self.log = Path(os.environ.get('NX_TEST_LOG_DIR', ROOT / 'artifacts')) / (self.prefix + '.jsonl')
        self.work = None
        self.id = None

    async def call(self, name, /, *, failure=None, **args):
        if name not in ("nx_status", "nx_capabilities", "cam_capabilities", "cae_capabilities", "list_parts", "request_status", "cancel_request",
                        "get_workflow_status", "collect_workflow_evidence", "cancel_workflow", "validate_model_spec", "create_model_plan"):
            args["work"] = self.work
        started = time.perf_counter()
        result = await self.session.call_tool(name, args)
        reply = result.structuredContent
        assert reply is not None, result.content[0].text
        entry = dict(tool=name, args=args, roundtrip_ms=(time.perf_counter()-started)*1000, reply=reply)
        with self.log.open("a", encoding="utf-8") as output:
            print(json.dumps(entry, ensure_ascii=False), file=output)
        print(name, str(reply.get("data", reply.get("error")))[:340], flush=True)
        if failure:
            assert result.isError and reply["error"]["code"] == failure, reply
            return reply["error"]
        assert reply["ok"] and not result.isError, reply
        if name == "screenshot":
            assert any(c.type == "image" and c.mimeType == "image/png" for c in result.content)
        data = reply["data"]
        self.work = data.get("work", self.work)
        self.id = reply["id"]
        return data

    async def start(self):
        s = await self.call("nx_status")
        assert s["release"] == 1926 and s["ui_thread"] == s["dispatch_thread"]
        assert s["part"] is None or (s["part"]["name"].startswith("nx") and
            Path(s["part"]["path"]).parent == Path(s["output"])), "Use a dedicated NX session"
        fresh = await self.call("new_part", filename=self.prefix + "_tmp.prt")
        assert fresh["part"]["units"] == "Millimeters" and fresh["feature_count"] == 0
        return s

    async def volume(self, expected, tol=0.01):
        value = (await self.call("mass_props"))["volume_mm3"]
        assert abs(value - expected) < tol, (expected, value)
        return value

    async def state(self):
        return [await self.call(name) for name in ("get_model_tree","get_expressions","mass_props","bbox")]


async def run():
    async with session() as s:
        t = Trial(s)
        print(t.log, flush=True)
        tools = {x.name for x in (await s.list_tools()).tools}
        assert {"create_block", "bbox", "mass_props", "screenshot", "undo"} <= tools
        call = t.call
        await t.start()
        await call("create_block", **BLOCK)
        block_id = t.id
        assert all(abs(a-b)<0.001 for a,b in zip((await call("bbox"))["size"], BLOCK["size"], strict=True))
        await t.volume(120000)
        await call("screenshot", filename=t.prefix+"_block.png")
        await call("undo", request_id=block_id)
        assert not (await call("list_bodies"))["bodies"]
        assert not (await call("get_model_tree"))["features"]
        print("M1 PASS", flush=True)
        await call("batch", ops=[dict(op="create_block",params=BLOCK),dict(op="create_hole",params=HOLE)])
        await t.volume(120000 - math.pi*100*20)
        assert "HOLE" in (await call("get_feature", ref="hole"))["type"]
        await call("screenshot", filename=t.prefix+"_d20.png")
        await call("set_expression",name="bore_d",value=24)
        expected = 120000 - math.pi*12**2*20
        await t.volume(expected)
        update = await call("check_update_status")
        assert update["healthy"] and not update["update_errors"]
        before = await t.state()
        err = await call("batch", failure="GEOMETRY_INVALID", ops=[
            dict(op="set_expression",params=dict(name="bore_d",value=16)),
            dict(op="create_hole",params=dict(HOLE,ref="bad",center=[1,1],expression="outside_d"))])
        assert err["step"] == 1 and err["rollback"] == "succeeded"
        after = await t.state()
        # UF mass integration can vary by a few ULP even across consecutive reads.
        assert before[:2] == after[:2] and before[3:] == after[3:]
        assert before[2].keys() == after[2].keys()
        for key,value in before[2].items():
            actual=after[2][key]
            if key in ('volume_mm3','area_mm2','mass_kg'):
                assert math.isclose(value,actual,rel_tol=1e-14), (key,value,actual)
            else:
                assert value==actual, (key,value,actual)
        await call("screenshot",filename=t.prefix+"_d24.png")
        name = t.prefix + ".prt"
        await call("save_as",filename=name)
        await call("save_as",filename=name,failure="FILE_EXISTS")
        await call("reopen_part",filename=name)
        for ref in ("plate","hole"):
            assert (await call("get_feature",ref=ref))["ref"]==ref
        await t.volume(expected)
        stp = t.prefix + ".stp"
        step = await call("export_step",filename=stp)
        content = Path(step["path"]).read_bytes()
        assert b"ISO-10303-21;" in content and b"MANIFOLD_SOLID_BREP" in content and b"END-ISO-10303-21;" in content
        imported = t.prefix + "_back.prt"
        await call("import_step",source=stp,filename=imported)
        current = await call("nx_status")
        if Path(current["part"]["path"]).name != imported:
            await call("open_part",filename=imported)
        await t.volume(expected,0.1)
        print("M2 PASS", t.log, flush=True)


if __name__ == "__main__":
    asyncio.run(run())


