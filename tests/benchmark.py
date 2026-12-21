"""Latency in milliseconds. Run in an isolated UI session with tests/acceptance.py."""
import asyncio
import json
import math
import os
import platform
from pathlib import Path
import time
from acceptance import Trial, session, BLOCK, HOLE


def summary(values):
    values=sorted(values)
    return dict(n=len(values), p50=round(values[(len(values)-1)//2],3),
                p95=round(values[math.ceil(len(values)*.95)-1],3), maximum=round(max(values),3))


async def run():
    async with session() as s:
        t=Trial(s)
        status=await t.start()
        await t.call("batch",ops=[dict(op="create_block",params=BLOCK),dict(op="create_hole",params=HOLE)])
        for i in range(30):
            await t.call("set_expression",name="bore_d",value=24 if i%2 else 20)
        await t.volume(120000-2880*math.pi)
        for i in range(10):
            await t.call("screenshot",filename=f"{t.prefix}_bench{i}.png")
        await t.call("save_as",filename=t.prefix+".prt")
        durations=[]
        for i in range(500):
            start=time.perf_counter()
            r=await s.call_tool("nx_status",{})
            durations.append((time.perf_counter()-start)*1e3)
            assert r.structuredContent["data"]["work"]==t.work and r.structuredContent["data"]["session"]==status["session"]
        records=[json.loads(line) for line in t.log.read_text("utf-8").splitlines()]
        log=Path(os.environ["LOCALAPPDATA"])/"nx-ai-bridge/bridge.log"
        audit=[json.loads(line) for line in log.read_text("utf-8-sig").splitlines()]
        serial={e["id"]:e["serialize_ms"] for e in audit if "serialize_ms" in e}
        edits=[r for r in records if r["tool"]=="set_expression"]
        shots=[r for r in records if r["tool"]=="screenshot"]
        result=dict(platform=platform.platform(),nx=status["release"],session=status["session"],log=t.log.name,
                    startup_ms=status["startup_ms"], status_roundtrip_ms=summary(durations),
                    edit_queue_ms=summary(r["reply"]["queue_ms"] for r in edits),
                    edit_exec_ms=summary(r["reply"]["exec_ms"] for r in edits),
                    edit_serialization_ms=summary(serial[r["reply"]["id"]] for r in edits),
                    edit_roundtrip_ms=summary(r["roundtrip_ms"] for r in edits),
                    edit_overhead_ms=summary(r["roundtrip_ms"]-r["reply"]["exec_ms"] for r in edits),
                    screenshot_roundtrip_ms=summary(r["roundtrip_ms"] for r in shots),
                    screenshot_exec_ms=summary(r["reply"]["exec_ms"] for r in shots))
        report=json.dumps(result,ensure_ascii=False,indent=2)
        with t.log.with_name(f'benchmark-{t.prefix}.json').open('x',encoding='utf-8') as out:
            out.write(report)
        print(report)


if __name__=="__main__":
    asyncio.run(run())
