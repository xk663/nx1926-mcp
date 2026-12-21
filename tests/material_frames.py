"""NX 1926 interactive and journal acceptance for native multi-row FCFs and material modifiers."""
import asyncio
import math
from pathlib import Path

from acceptance import BLOCK, HOLE, Trial, session
from templates import NX, stage
from composite import OP, segment


def row(value,modifier,letters="",mods=None):
    obj=dict(segment(value,*letters),material_modifier=modifier)
    if mods is not None:
        obj["datum_modifiers"]=mods
    return obj


def verify_frame(x,rows,kind="Position",zone="Diameter",view="top"):
    d=x["detail"]
    assert x["type"]=="DraftingFcf" and x["associations"]==1 and x["model_edges"]==1,x
    assert x["view"]==view and x["target"] in {"Edge","DraftingCurve"}
    assert d["style"]==("SingleFrame" if len(rows)==1 else "CompositeFrame")
    assert d["characteristic"]==kind and len(d["segments"])==len(rows)
    assert all(d[k]==d["segments"][0][k] for k in ("material_modifier","datum_modifiers","datums","zone","tolerance_mm"))
    for got,expected in zip(d["segments"],rows):
        assert abs(float(got["tolerance_mm"])-expected["tolerance_mm"])<1e-9 and got["zone"]==zone,got
        assert got["datums"]==expected["datums"] and got["material_modifier"]==expected["material_modifier"],got
        assert got["datum_modifiers"]==expected.get("datum_modifiers",["none"]*len(got["datums"])),got
    x1,y1,x2,y2=d["bounds"]
    assert x2>x1 and y2-y1>len(rows)*3


async def materials(t):
    c=t.call
    st=await t.start()
    await c("create_block",**dict(BLOCK,size=[160,86,16]))
    for name,x,y,d in [("pinB",20,63,20),("pinC",20,23,18),("upper",60,63,12),("lower",60,23,10)]:
        await c("create_hole",**dict(HOLE,ref=name,expression=name+"_d",center=[x,y],diameter=d))
        if x==60:
            await c("pattern_linear",ref=name+"Row",seed=name,count=3,pitch=36)
    await c("save_as",filename=t.prefix+"_solid.prt")

    sheet="Material"
    async def draw(op,**kwargs):
        return await c(op,sheet=sheet,**kwargs)
    async def symbols():
        return {x["ref"]:x for x in (await draw("list_drafting_symbols"))["symbols"] if x["ref"]}
    await draw("create_sheet",template="gb_a3")
    await draw("add_base_view",direction="Top",position=[125,115],scale=1,ref="top")
    await draw("add_projection_view",parent="top",side="below",position=[205,73],ref="side",hidden_lines=True)
    await draw("update_drawing")
    attrs={"MCP_COMPANY":"NX MCP  制图验证样件","DB_PART_NO":"MAT-160-01",
           "DB_PART_NAME":"材料条件验证板","SCALE":"1:1","NO_OF_SHEET":"1","SHEET_NUM":"1"}
    await draw("fill_title_block",fields=[dict(kind="attribute",label=k,value=v) for k,v in attrs.items()])
    pts=(await draw("get_dimension_candidates",view="top"))["candidates"]
    side=(await draw("get_dimension_candidates",view="side"))["candidates"]
    def line(a,b,items=None):
        return next(p["key"] for p in (items or pts) if p["edge_type"]=="Linear"
                    and math.dist(p["point"],a)<.001 and math.dist(p["other"],b)<.001)
    def hole(x,y):
        return next(p["key"] for p in pts if p["fullCircle"] and p["circleInView"]
                    and math.dist(p["point"],[x,y,16])<.001)
    floor=line([0,0,0],[160,0,0],side)
    bottom=line([0,0,16],[160,0,16])
    top=line([0,86,16],[160,86,16])
    right=line([160,0,16],[160,86,16])
    for ref,view,kind,first,second,xy,value in [
        ("width","top","horizontal",bottom,right,[205,261],160),
        ("height","top","vertical",bottom,top,[54,158],86),
        ("pitch","top","horizontal",hole(60,63),hole(96,63),[203,228],36),
        ("offset","top","horizontal",top,hole(20,63),[135,228],20),
        ("gap","top","horizontal",hole(20,63),hole(60,63),[165,228],40),
        ("pinBdia","top","diameter",hole(20,63),None,[165,191],20),
        ("pinCdia","top","diameter",hole(20,23),None,[165,151],18),
        ("upperDia","top","diameter",hole(60,63),None,[202,190],12),
        ("lowerDia","top","diameter",hole(60,23),None,[202,151],10),
        ("thickness","side","vertical",line([160,0,0],[160,0,16],side),
         line([160,0,16],[160,0,0],side),[308,73],16)]:
        await draw("add_dimension",ref=ref,view=view,direction=kind,first=first,second=second,
                   expected=value,position=xy)
    for ref,diameter in [("pinBdia",20),("pinCdia",18),("upperDia",12),("lowerDia",10)]:
        await draw("set_dimension_tolerance",dimension=ref,expected=diameter,style="symmetric",
                   upper=.05,decimals=2)
    for letter,view,key,f,pos in [("A","side",floor,.25,[165,40]),
               ("B","top",hole(20,63),.001,[96,178]),("C","top",hole(20,23),.001,[96,138])]:
        await draw("add_datum_symbol",ref="datum"+letter,view=view,edge=key,fraction=f,position=pos,letter=letter)

    def base(ref,key,xy):
        return dict(ref=ref,view="top",edge=key,fraction=.5,position=xy,characteristic="position")
    upper=base("upperFcf",hole(132,63),[350,178])
    lower=base("lowerFcf",hole(132,23),[350,138])
    first=[row(.40,"MMC","ABC",["none","MMC","LMC"]),row(.25,"MMC","AB",["none","MMC"]),
           row(.15,"MMC","A"),row(.08,"MMC")]
    second=[row(.50,"LMC","ABC",["none","LMC","MMC"]),row(.35,"LMC","AB",["none","LMC"]),
            row(.22,"LMC","A"),row(.14,"LMC","A"),row(.07,"LMC")]

    for change,code in [
        (dict(segments=[row(.3,"MMC","AB",["none"]),first[-1]]),"GEOMETRY_INVALID"),
        (dict(segments=[row(.3,"MMC","A",["LMC"]),first[-1]]),"GEOMETRY_INVALID"),
        (dict(segments=[first[0],row(.2,"MMC","AB",["none","LMC"])]),"GEOMETRY_INVALID"),
        (dict(edge=top,characteristic="line_profile"),"GEOMETRY_INVALID"),
        (dict(position=[350,282]),"LAYOUT_CONFLICT"),
        (dict(position=[350,64],segments=second),"LAYOUT_CONFLICT")]:
        args=dict(upper,segments=first)
        args.update(change)
        assert (await draw(OP,**args,failure=code))["rollback"]=="succeeded"
    assert len(await symbols())==3
    print("PASS modifier alignment, planar datum, prefix, profile, frame border and title table rejection",t.log)
    for frame,rows in [(upper,first),(lower,second)]:
        verify_frame((await draw(OP,**frame,segments=rows))["detail"],rows)
    async def verify(diameter):
        data=await symbols()
        assert len(data)==5 and all(x["model_edges"]==1 for x in data.values())
        verify_frame(data["upperFcf"],first)
        verify_frame(data["lowerFcf"],second)
        assert math.dist(data["upperFcf"]["model_point"],[132+diameter/2,63,16])<.001
        assert math.dist(data["lowerFcf"]["model_point"],[137,23,16])<.001
        dims={x["ref"]:x for x in (await draw("list_dimensions"))["dimensions"]}
        assert len(dims)==10 and dims["upperDia"]["value"]==diameter
        for ref in ("pinBdia","pinCdia","upperDia","lowerDia"):
            assert abs(dims[ref]["tolerance"]["upper"]-.05)<1e-9
        assert (await c("check_update_status"))["healthy"]
    await draw("update_drawing")
    await verify(12)
    filename=t.prefix+"_material.prt"
    await c("save_as",filename=filename)
    await c("reopen_part",filename=filename)
    await verify(12)
    pdf=await draw("export_pdf",filename=t.prefix+"_material.pdf")
    assert Path(pdf["path"]).read_bytes().startswith(b"%PDF-")
    print("PASS four MMC and five LMC segments with separate datum modifiers, reopen, PDF",t.log)
    await c("set_expression",name="upper_d",value=14)
    await draw("update_drawing")
    await verify(14)
    await c("save_as",filename=t.prefix+"_updated.prt")
    print("PASS diameter 12 -> 14, nine native rows and both hole datum links survive",t.log)

    pts=(await draw("get_dimension_candidates",view="top"))["candidates"]
    single=base("single",hole(96,63),[250,228])
    stale=dict(single,characteristic="line_profile",edge=top,position=[261,237])
    rejected=await draw(OP,**stale,segments=[row(.08,"none"),row(.04,"none")],failure="CANDIDATE_CHANGED")
    assert rejected["rollback"]=="succeeded"
    top=line([0,86,16],[160,86,16])
    for kind,mod in [("position","MMC"),("parallelism","LMC"),("perpendicularity","MMC"),
                     ("angularity","RFS"),("straightness","MMC"),("position","RFS")]:
        spec=row(.1,mod) if kind=="straightness" else row(.1,mod,"BC",[mod,"none"])
        got=await draw("add_geometric_tolerance",**dict(single,characteristic=kind),**spec)
        verify_frame(got["detail"],[spec],kind.capitalize())
        await c("undo",request_id=t.id)
    for kind,n,nxname in [("line_profile",6,"ProfileOfALine"),("surface_profile",8,"ProfileOfASurface")]:
        profile=dict(single,characteristic=kind,edge=top,position=[261,237])
        rows=[row((n-i)/100,"none","AB",["none","MMC"]) for i in range(n)]
        verify_frame((await draw(OP,**profile,segments=rows))["detail"],rows,nxname,"None")
        await c("undo",request_id=t.id)
    varied=[row(.4,"MMC","BC",["RFS","LMC"]),row(.3,"LMC","B",["RFS"]),row(.2,"RFS"),row(.1,"none")]
    verify_frame((await draw(OP,**single,segments=varied))["detail"],varied)
    await c("undo",request_id=t.id)
    assert len(await symbols())==5
    print("PASS native single frames, MMC/LMC/RFS/none, mixed rows, 6/8 segment profiles and undo",t.log)
    # A separate test drawing keeps an explicit circled S next to an unmarked row.
    mixed=dict(single,ref="mixed",position=[256,230],fraction=.375)
    await draw(OP,**mixed,segments=varied)
    await draw("update_drawing")
    mixedfile=t.prefix+"_variants.prt"
    await c("save_as",filename=mixedfile)
    await c("reopen_part",filename=mixedfile)
    verify_frame((await symbols())["mixed"],varied)
    await draw("export_pdf",filename=t.prefix+"_variants.pdf")
    print("PASS explicit RFS and unmarked segment reopen and PDF",t.log)
    sheet="Capacity"
    source=NX/"LOCALIZATION/prc/simpl_chinese/startup/A0-noviews-template.prt"
    template=Path(st["output"])/(t.prefix+"_A0.prt")
    stage(source,template)
    await draw("create_sheet",template="company",template_file=template.name,prc_font=True)
    await draw("add_base_view",direction="Top",position=[180,378],scale=1,ref="largeTop")
    await draw("update_drawing")
    pts=(await draw("get_dimension_candidates",view="largeTop"))["candidates"]
    await draw("add_datum_symbol",ref="sizeB",letter="B",view="largeTop",edge=hole(20,63),
               fraction=.001,position=[140,441])
    tall=base("capacity",hole(132,63),[590,420.5])
    tall["view"]="largeTop"
    rows=[row((128-i)/100,"MMC","B",["LMC"]) for i in range(128)]
    made=await draw(OP,**tall,segments=rows)
    verify_frame(made["detail"],rows,view="largeTop")
    await draw("update_drawing")
    file=t.prefix+"_capacity.prt"
    await c("save_as",filename=file)
    await c("reopen_part",filename=file)
    frame=(await symbols())["capacity"]
    verify_frame(frame,rows,view="largeTop")
    print("PASS A0 native 128-row frame all segments verified after reopen",frame["detail"]["bounds"],t.log)


async def main():
    async with session() as s:
        await materials(Trial(s))


if __name__=="__main__":
    asyncio.run(main())
