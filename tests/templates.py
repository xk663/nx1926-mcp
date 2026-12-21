"""Real NX 1926 custom template integration tests. No external templates needed."""
import asyncio
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
from acceptance import Trial, session, BLOCK, HOLE

NX = Path(os.environ["UGII_BASE_DIR"])


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def stage(source, dest):
    with source.open('rb') as src, dest.open('xb') as dst:
        shutil.copyfileobj(src, dst)
    return digest(dest)


async def prepare(t):
    status = await t.start()
    await t.call("create_block", **BLOCK)
    await t.call("create_hole", **HOLE)
    await t.call("save_as", filename=t.prefix+"_plate.prt")
    return Path(status["output"])


async def native(t):
    root = await prepare(t)
    files = {}
    call = t.call
    for size, name, width, height in [("A3","试制图 1",420,297),("A4","试制图 2",297,210)]:
        path = root / f"{t.prefix} 企业 {size}.prt"
        files[path] = stage(NX/f"DRAFTING/templates/Drawing-{size}-Size-template.prt",path)
        sheet = dict(sheet=name)
        detail = (await call("create_sheet", template="company",template_file=path.name,**sheet))["detail"]
        assert (detail["name"],detail["width"],detail["height"]) == (name,width,height)
        layout = (await call("get_sheet_layout",**sheet))["layout"]
        print("LAYOUT",layout)
        assert layout["detected_edges"] == 4 and len(layout["tables"]) == 3
        title = await call("get_title_block",**sheet)
        assert title["count"] == 1
        editable = next(c for c in title["cells"] if c["label"]=="Drawn By")
        locked = next(c for c in title["cells"] if c["locked"])
        assert not editable["locked"] and editable["scope"]=="sheet"
        author = dict(kind="native",label="Drawn By",block=editable["block"],value="Demo "+size)
        err = await call("fill_title_block",**sheet,fields=[
            author,dict(kind="native",label=locked["label"],value="NO")],failure="TITLE_LOCKED")
        assert err["rollback"]=="succeeded"
        updates = [author,dict(kind="attribute",label="TITLE",value="Mounting Plate")]
        result=(await call("fill_title_block",**sheet,fields=updates))["detail"]
        assert len(result["verified"])==2
    page = dict(sheet="试制图 1")
    layout = (await call("get_sheet_layout",**page))["layout"]
    x,y,xx,yy = layout["tables"][-1]["bounds"]
    for zone in ([x+2,y+2,xx-2,yy-2], [60,120,90,150]):
        err=await call("fit_base_view",**page,ref="bad",direction="Top",scale=1,zone=zone,failure="LAYOUT_CONFLICT")
        assert err["rollback"]=="succeeded"
        assert not (await call("get_sheet_layout",**page))["views"]
    await call("fit_base_view",**page,ref="top",direction="Top",scale=1,zone=[55,130,185,220])
    await call("update_drawing",**page)
    filename=t.prefix+"_native.prt"
    await call("save_as",filename=filename)
    await call("reopen_part",filename=filename)
    for number,(name,size) in enumerate([("试制图 1","A3"),("试制图 2","A4")],1):
        title=await call("get_title_block",sheet=name)
        assert any(c["locked"] and c["text"]==f"SHEET {number} OF 2" for c in title["cells"])
        assert next(c["text"] for c in title["cells"] if c["label"]=="Drawn By")=="Demo "+size
        assert next(c["displayed"] for c in title["cells"] if c["label"]=="TITLE")==["Mounting Plate"]
    await call("export_pdf",filename=t.prefix+"_native.pdf",**page)
    await call("save_as",filename=t.prefix+"_checked.prt")
    assert all(digest(p)==d for p,d in files.items())
    print("PASS native title blocks, locked fields, sheet isolation and rollback", t.log)



async def custom(t):
    root = await prepare(t)
    path = root / f"{t.prefix} 定制图框.prt"
    source = root / (t.prefix+"_fixture.prt")
    stage(NX/"LOCALIZATION/prc/simpl_chinese/startup/A4-noviews-template.prt",source)
    subprocess.run([NX/"NXBIN/run_journal.exe",Path(__file__).with_name("template_fixture.py")],
                   check=True,env=dict(os.environ,NX_FIXTURE_NAME=source.name),timeout=90)
    original = stage(source,path)
    call=t.call
    page=dict(sheet="零件图")
    async def draw(op,**kw):
        return await call(op,**page,**kw)

    area=[30,60,200,280]
    await draw("create_sheet",template="company",template_file=path.name,prc_font=True,drawing_area=area)
    layout=(await draw("get_sheet_layout"))["layout"]
    assert layout["area"]==area and len(layout["tables"])==2 and not layout["issues"]
    title=await draw("get_title_block",include_table_cells=True)
    attrs={c["label"] for c in title["cells"] if c["kind"]=="attribute"}
    assert {"DEMO_ORG","DEMO_MATERIAL","DB_PART_NAME","DB_PART_NO"}<=attrs
    # Drawing revision indicator. No synthetic signatures or approvals.
    main=next(t["id"] for t in title["tables"] if t["columns"]==7)
    assert not any(c["label"]==main+"_R3C1" for c in title["cells"])  # merged cell
    marker=next(c for c in title["cells"] if c["label"]==main+"_R3C3")
    assert marker["text"]=="" and not marker["locked"],marker
    change=dict(kind="table",label=marker["label"],value="A")
    await draw("set_title_block",**change,expected="stale",failure="TITLE_CHANGED")
    data={"DB_PART_NAME":"带孔安装板","DB_PART_NO":"PL-100-01","DEMO_MATERIAL":"示例材料  6061",
          "DEMO_ORG":"NX MCP  制图验证样件","SCALE":"1:1","NO_OF_SHEET":"1","SHEET_NUM":"1"}
    fields=[dict(kind="attribute",label=k,value=v) for k,v in data.items()]
    fields.append(dict(change,expected=""))
    result=await draw("fill_title_block",fields=fields)
    assert len(result["detail"]["verified"])==len(fields)
    await draw("fit_base_view",ref="top",direction="Top",scale=1,zone=[50,155,180,245])
    await draw("add_projection_view",ref="side",parent="top",side="below",position=[115,103],hidden_lines=True)
    await draw("update_drawing")
    points=(await draw("get_dimension_candidates",view="top"))["candidates"]
    def end(x,y):
        return next(p["key"] for p in points if p["point"]==[x,y,20])
    center=next(p["key"] for p in points if p["kind"]=="center" and p["point"][2]==20)
    await draw("add_dimension",view="top",direction="diameter",first=center,position=[120,42],
               expected=20,failure="LAYOUT_CONFLICT")
    for direction,one,two,position,expected in [
        ("horizontal",end(0,60),end(100,60),[115,263],100),
        ("vertical",end(0,0),end(0,60),[39,200],60),
        ("horizontal",end(0,60),center,[90,246],50),
        ("vertical",end(0,0),center,[52,185],30),
        ("diameter",center,None,[145,218],20),
    ]:
        await draw("add_dimension",view="top",direction=direction,first=one,second=two,position=position,expected=expected)
    side=(await draw("get_dimension_candidates",view="side"))["candidates"]
    def edge(z):
        return next(p["key"] for p in side if p["point"]==[100,0,z])
    await draw("add_dimension",view="side",direction="vertical",first=edge(0),second=edge(20),position=[185,103],expected=20)
    await draw("update_drawing")
    assert (await draw('check_drawing_completeness'))['title_scale']['state']=='matched'
    await draw('set_title_block',kind='attribute',label='SCALE',value='1:2')
    assert (await draw('check_drawing_completeness'))['title_scale']['state']=='mismatch'
    await draw('set_title_block',kind='attribute',label='SCALE',value='1:1')
    assert (await draw('check_drawing_completeness'))['title_scale']['state']=='matched'
    filename=t.prefix+"_custom.prt"
    await call("save_as",filename=filename)
    await call("reopen_part",filename=filename)
    layout = await draw("get_sheet_layout")
    assert layout["layout"]["area"]==area and not layout["layout"]["issues"]
    assert len(layout["views"])==2
    cells=(await draw("get_title_block",include_table_cells=True))["cells"]
    assert all(next(c["text"] for c in cells if c["label"]==k)==v for k,v in data.items())
    assert next(c["text"] for c in cells if c["label"]==marker["label"])=="A"
    dims=(await draw("list_dimensions"))["dimensions"]
    assert sorted(round(d["value"],3) for d in dims)==[20,20,30,50,60,100],dims
    assert {d["type"] for d in dims}=={"HorizontalDimension","VerticalDimension","DiameterDimension"}
    assert all(d["associations"]>0 for d in dims)
    pdf=await draw("export_pdf",filename=t.prefix+"_custom.pdf")
    assert Path(pdf["path"]).read_bytes().startswith(b"%PDF-") and digest(path)==original
    print("PASS custom A4, linked attributes, table cell, 6 NX dimensions, reopen and PDF",t.log)
    for diameter in (24,20):
        await call("set_expression",name="bore_d",value=diameter)
        await draw("update_drawing")
        actual=(await draw("list_dimensions"))["dimensions"]
        assert len(actual)==6 and all(d["associations"]>0 for d in actual)
        hole=next(d for d in actual if d["type"]=="DiameterDimension")
        assert abs(hole["value"]-diameter)<0.001,hole
    print("PASS associative diameter 20 -> 24 -> 20 mm",t.log)
    table=root/(t.prefix+"_table.prt")
    fingerprint=digest(table)
    blank=dict(sheet="Standalone")
    await call("create_sheet",template="blank_a3",**blank)
    await call("insert_title_table",template_file=table.name,position=[385,55],**blank,failure="LAYOUT_CONFLICT")
    assert not (await call("get_sheet_layout",**blank))["layout"]["tables"]
    await call("insert_title_table",template_file=table.name,position=[280,55],prc_font=True,**blank)
    title=await call("get_title_block",**blank)
    assert len(title["tables"])==1 and any(c["label"]=="DEMO_ORG" for c in title["cells"])
    await call("set_title_block",kind="attribute",label="DEMO_ORG",value=data["DEMO_ORG"],**blank)
    await call("fit_base_view",ref="iso",direction="Isometric",scale=1,zone=[100,90,320,240],**blank)
    assert not (await call("list_dimensions",**blank))["dimensions"]
    await call("save_as",filename=t.prefix+"_table_test.prt")
    assert digest(table)==fingerprint
    print("PASS separate NX title table",t.log)


async def run():
    async with session() as s:
        await custom(Trial(s))
        await native(Trial(s))


if __name__=="__main__":
    asyncio.run(run())
