"""M4 tests. Measurements and candidate references come from NX itself."""
import asyncio
from pathlib import Path
from acceptance import Trial, session, BLOCK, HOLE


async def assembly(t, file):
    call = t.call
    await t.start()
    for ref, x in (("base",0),("near",90),("far",300)):
        await call("add_component",ref=ref,filename=file,origin=[x,0,0])
    await call("add_constraint",kind="fix",ref="base")
    children = (await call("list_components"))["components"]
    fixed = next(c for c in children if c["ref"]=="base")
    assert fixed["is_fixed"] and fixed["constraints"][0]["status"]=="Solved"
    assert (await call("check_interference",first="base",second="near"))["overlap"]
    assert not (await call("check_interference",first="base",second="far"))["overlap"]
    await call("remove_component",ref="near")
    assert len((await call("list_components"))["components"])==2
    await call("save_as",filename=t.prefix+".prt")
    print("PASS assembly", t.log)


async def drawing(t):
    call = t.call
    await t.start()
    await call("create_block",**BLOCK)
    await call("create_hole",**HOLE)
    model=t.prefix+"_model.prt"
    await call("save_as",filename=model)
    sheet=(await call("create_sheet",sheet="Plate",template="gb_a3"))["detail"]
    assert (sheet["width"],sheet["height"])==(420,297)

    async def draw(op, **args):
        return await call(op,sheet=sheet["name"],**args)

    for key,value in [("MCP_COMPANY","NX MCP  /  测试样件"),("DB_PART_NO","MCP-001"),("DB_PART_NAME","带孔板"),("SCALE","1:1"),("NO_OF_SHEET","1"),("SHEET_NUM","1")]:
        await draw("set_title_block",label=key,value=value)
    cells=(await draw("get_title_block"))["cells"]
    assert {c["label"]:c["text"] for c in cells}["DB_PART_NO"]=="MCP-001"
    await draw("add_base_view",ref="top",direction="Top",position=[68,167],scale=1)
    await draw("add_projection_view",ref="side",parent="top",position=[118,91],side="below")
    await draw("add_section_view",ref="sect",parent="top",position=[227,197],axis="vertical",cut=[118,197],scale=1)
    await draw("add_detail_view",ref="detail",parent="top",position=[323,187],lower=[103,182],upper=[133,212],scale=2)
    await draw("update_drawing")
    views=(await call("list_sheets"))["sheets"][0]["views"]
    assert {v["ref"] for v in views}=={"top","side","sect","detail"}
    points=(await draw("get_dimension_candidates",view="top"))["candidates"]

    def end(x,y):
        return next(p["key"] for p in points if p["point"]==[x,y,20])

    for direction,a,b,position,expected in [
        ("horizontal",end(0,60),end(100,60),[118,258],100),
        ("vertical",end(0,0),end(0,60),[47,197],60)
    ]:
        await draw("add_dimension",view="top",direction=direction,first=a,second=b,position=position,expected=expected)
    center=next(p["key"] for p in points if p["kind"]=="center" and p["point"][2]==20)
    await draw("add_dimension",view="top",direction="diameter",first=center,position=[148,217],expected=20)
    side=(await draw("get_dimension_candidates",view="side"))["candidates"]
    def side_end(z):
        return next(p["key"] for p in side if p["point"]==[100,0,z])
    await draw("add_dimension",view="side",direction="vertical",first=side_end(0),second=side_end(20),position=[188,91],expected=20)
    await draw("add_note",text="A-A",position=[222,242])
    await draw("add_note",text="2 : 1",position=[315,242])
    audit=await draw('check_drawing_completeness')
    assert audit['excluded_template_notes']>0 and len(audit['text_components'])==8
    assert not audit['issues'] and not (await draw('rearrange_drawing_leaders'))['detail']['moves']
    dims=(await call("list_dimensions"))["dimensions"]
    assert sorted(round(dim["value"],4) for dim in dims)==[20,20,60,100]
    assert all(d["associations"]>=1 for d in dims)
    assert {d["type"] for d in dims}=={"HorizontalDimension","VerticalDimension","DiameterDimension"}
    await draw("update_drawing")
    await call("save_as",filename=t.prefix+"_drawing.prt")
    pdf=await draw("export_pdf",filename=t.prefix+".pdf")
    data=Path(pdf["path"]).read_bytes()
    assert data.startswith(b"%PDF-") and b"%%EOF" in data[-1000:]
    print("PASS drawing", t.log)
    return model


async def run():
    async with session() as s:
        model=await drawing(Trial(s))
        await assembly(Trial(s), model)


if __name__=="__main__":
    asyncio.run(run())
