"""M3 regression on fresh millimeter parts. Also works via scripts/harness.ps1."""
import asyncio
import math
import struct
from pathlib import Path
from acceptance import Trial, session, BLOCK, HOLE


async def profiles(t):
    c = t.call
    for points in ([[0,0],[2,0],[2,2],[0,2]], [[0,0],[2,2],[0,2],[2,0],[0,0]]):
        await c("create_sketch",ref="bad",points=points,z=0,failure="GEOMETRY_INVALID")
    await c("create_sketch",ref="sk",points=[[0,0],[30,0],[30,10],[0,10],[0,0]],z=3)
    await c("create_extrude",ref="e",sketch="sk",height=20)
    assert abs((await c("bbox"))["min"][2]-3)<1e-5
    await t.volume(6000)
    await c("create_sketch",ref="ring",points=[[60,5],[80,5],[80,10],[60,10],[60,5]],z=0)
    await c("create_revolve",ref="turn",sketch="ring",angle=360,axis_origin=[0,0,0])
    await t.volume(6000+math.pi*75*20)
    assert abs((await c("measure_distance",first="e",second="turn"))["distance_mm"]-30)<1e-4


async def corners(t):
    c = t.call
    await c("create_block",**BLOCK)
    edges=(await c("list_edges",target="plate"))["edges"]
    assert len(edges)==12
    await c("create_chamfer",ref="bad",target="plate",midpoint=[1,2,3],size=1,failure="EDGE_AMBIGUOUS")
    await c("create_chamfer",ref="cut",target="plate",midpoint=[0,0,10],size=2)
    await t.volume(120000-40)
    await c("create_fillet",ref="radius",target="plate",midpoint=[100,60,10],size=4)
    await t.volume(120000-40-20*(16-4*math.pi))


async def patterns(t):
    c=t.call
    await c("create_block",**BLOCK)
    await c("create_hole",**dict(HOLE,center=[15,15],diameter=6))
    await c("pattern_linear",ref="row",seed="hole",count=3,pitch=15)
    await t.volume(120000-3*math.pi*9*20)
    await c("create_hole",**dict(HOLE,ref="seed",expression="small_d",center=[80,30],diameter=6))
    await c("pattern_circular",ref="wheel",seed="seed",count=4,center=[70,30,0],angle=90)
    await t.volume(120000-7*math.pi*9*20)


async def solids(t):
    c=t.call
    await c("create_block",**BLOCK)
    await c("create_cylinder",ref="tool",origin=[50,30,-5],diameter=20,height=30)
    await t.volume(120000+3000*math.pi)
    await c("boolean",mode="subtract",target="plate",tool="tool",ref="cut")
    await t.volume(120000-2000*math.pi)
    await c("create_cone",ref="cone",origin=[200,0,0],base_diameter=20,top_diameter=0,height=30)
    await c("create_sphere",ref="ball",center=[300,0,0],diameter=20)
    await t.volume(120000-1000*math.pi+4000*math.pi/3)


async def editing(t):
    c=t.call
    await c("create_expression",name="width_mm",value=20)
    await c("create_block",**BLOCK)
    await c("set_attr",ref="plate",key="AI_REF",value="bad",failure="RESERVED_ATTRIBUTE")
    await c("set_attr",ref="plate",key="MaterialNote",value="铝合金")
    assert (await c("get_attr",ref="plate",key="MaterialNote"))["value"]=="铝合金"
    await c("rename_feature",ref="plate",name="BASE")
    assert (await c("get_feature",ref="plate"))["name"]=="BASE"
    await c("create_hole",**HOLE)
    await c("suppress_ref",ref="hole",suppressed=True)
    await t.volume(120000)
    await c("suppress_ref",ref="hole",suppressed=False)
    await t.volume(120000-2000*math.pi)
    await c("delete_ref",ref="hole")
    await c("update_model")
    await t.volume(120000)
    await c("get_feature",ref="hole",failure="REF_NOT_FOUND")


async def formats(t):
    c=t.call
    await c("create_block",**BLOCK)
    await c("create_hole",**HOLE)
    await c("save_as",filename=t.prefix+".prt")
    for suffix,typ in [("stl","stl"),("igs","iges"),("dxf","dxf")]:
        res=await c("export_"+typ,filename=t.prefix+"."+suffix)
        data=Path(res["path"]).read_bytes()
        if typ=="stl":
            count=struct.unpack("<I",data[80:84])[0]
            assert count>12 and len(data)==84+50*count
        elif typ=="iges":
            assert set(b"SGDPT") <= {line[72] for line in data.splitlines() if len(line)>=80}
            log=Path(res["path"]).with_suffix('.log')
            previous=log.read_bytes() if log.exists() else None
        else:
            if previous is not None:
                assert log.read_bytes()==previous
            assert b"ENTITIES" in data and b"AcDbLine" in data and data.strip().endswith(b"EOF")
    await c("new_part",filename=t.prefix+"_next.prt")
    await c("save_as",filename=t.prefix+"_second.prt")
    await c("set_work",filename=t.prefix+".prt")
    await t.volume(120000-2000*math.pi)


async def run():
    failures=[]
    async with session() as s:
        for case in (profiles,corners,patterns,solids,editing,formats):
            t=Trial(s)
            await t.start()
            try:
                await case(t)
                assert (await t.call("check_update_status"))["healthy"]
                if case is not formats:
                    await t.call("save_as",filename=t.prefix+".prt")
                print("PASS",case.__name__,t.log,flush=True)
            except AssertionError as exc:
                failures.append(case.__name__)
                print("FAIL",case.__name__,exc,t.log,flush=True)
    assert not failures,failures


if __name__ == "__main__":
    asyncio.run(run())
