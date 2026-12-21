"""Real NX 1926 drafting. Each composite must be ONE linked FCF with ordered native rows."""
import asyncio
import math
from pathlib import Path
from acceptance import Trial, session, BLOCK, HOLE

OP="add_composite_geometric_tolerance"
SHEET="Composite"


def segment(value,*letters):
    return dict(tolerance_mm=value,datums=list(letters))


async def run_composite(t):
    c=t.call
    st=await t.start()
    assert OP in st["tools"]
    await c("create_block",**dict(BLOCK,size=[160,80,16]))
    await c("create_hole",**dict(HOLE,diameter=16,center=[20,40]))
    await c("pattern_linear",ref="row",seed="hole",count=4,pitch=40)
    await t.volume(160*80*16-4*math.pi*8**2*16)
    await c("save_as",filename=t.prefix+"_solid.prt")

    async def draw(op,**kwargs):
        return await c(op,sheet=SHEET,**kwargs)
    await draw("create_sheet",template="gb_a3")
    await draw("add_base_view",direction="Top",position=[118,128],scale=1,ref="top")
    await draw("add_projection_view",parent="top",side="below",position=[198,78],ref="side",hidden_lines=True)
    await draw("update_drawing")
    attrs={"MCP_COMPANY":"NX MCP  制图验证样件","DB_PART_NO":"FCF-160-01",
           "DB_PART_NAME":"复合公差验证板","SCALE":"1:1","NO_OF_SHEET":"1","SHEET_NUM":"1"}
    await draw("fill_title_block",fields=[dict(kind="attribute",label=k,value=v) for k,v in attrs.items()])
    pts=(await draw("get_dimension_candidates",view="top"))["candidates"]
    side=(await draw("get_dimension_candidates",view="side"))["candidates"]

    def line(start,end,items=pts):
        return next(p["key"] for p in items if p["edge_type"]=="Linear" and
                    math.dist(p["point"],start)<.001 and math.dist(p["other"],end)<.001)
    def hole(x):
        return next(p["key"] for p in pts if p["kind"]=="center" and p["circleInView"]
                    and p["fullCircle"] and math.dist(p["point"],[x,40,16])<.001)
    left=line([0,0,16],[0,80,16])
    right=line([160,0,16],[160,80,16])
    bottom=line([0,0,16],[160,0,16])
    top=line([0,80,16],[160,80,16])
    floor=line([0,0,0],[160,0,0],side)
    for ref,view,kind,first,second,pos,size in [
        ("width","top","horizontal",bottom,right,[198,254],160),
        ("height","top","vertical",left,top,[45,168],80),
        ("pitch","top","horizontal",hole(20),hole(60),[158,228],40),
        ("bore","top","diameter",hole(20),None,[156,188],16),
        ("thickness","side","vertical",line([160,0,0],[160,0,16],side),
         line([160,0,16],[160,0,0],side),[301,78],16)]:
        await draw("add_dimension",ref=ref,view=view,direction=kind,first=first,
                   second=second,position=pos,expected=size)
    for tag,view,key,fraction,pos in [
            ("A","side",floor,.25,[158,44]),("B","top",bottom,.5,[198,106]),("C","top",left,.25,[94,148])]:
        await draw("add_datum_symbol",ref="datum"+tag,letter=tag,view=view,edge=key,
                   position=pos,fraction=fraction)

    position=dict(view="top",ref="location",characteristic="position",edge=hole(140),
                  fraction=.5,position=[342,168],segments=[
                      segment(.30,"A","B","C"),segment(.15,"A","B"),segment(.05,"A")])
    contour=dict(view="top",ref="outline",characteristic="line_profile",edge=left,
                 fraction=.75,position=[80,188],segments=[segment(.18,"A","B"),segment(.06,"A")])
    surface=dict(view="top",ref="face",characteristic="surface_profile",edge=top,
                 fraction=.525,position=[236,232],segments=[segment(.20,"A","B","C"),segment(.08)])
    frames=[position,contour,surface]
    expected={"location":"Position","outline":"ProfileOfALine","face":"ProfileOfASurface"}

    async def symbols():
        return [s for s in (await draw("list_drafting_symbols"))["symbols"] if s["ref"]]
    def check_frame(record,source):
        d=record["detail"]
        assert record["type"]=="DraftingFcf" and d["style"]=="CompositeFrame",record
        assert record["view"]=="top" and record["target"] in {"Edge","DraftingCurve"},record
        assert record["associations"]==1 and record["model_edges"]==1,record
        assert d["characteristic"]==expected[source["ref"]],record
        assert len(d["segments"])==len(source["segments"]),record
        for row,requested in zip(d["segments"],source["segments"]):
            assert abs(float(row["tolerance_mm"])-requested["tolerance_mm"])<1e-9,record
            assert row["datums"]==requested["datums"],record
            assert row["zone"]==("Diameter" if source["characteristic"]=="position" else "None"),record
        assert all(d[k]==d["segments"][0][k] for k in ("datums","zone","tolerance_mm"))
    async def verify(diameter):
        items=await symbols()
        assert len(items)==6 and sum(s["type"]=="DraftingFcf" for s in items)==3,items
        data={s["ref"]:s for s in items}
        for frame in frames:
            check_frame(data[frame["ref"]],frame)
        for key,point in [("outline",[0,60,16]),("face",[84,80,16])]:
            assert math.dist(data[key]["model_point"],point)<.001,data[key]
        p=data["location"]["model_point"]
        assert math.dist(p,[140+diameter/2,40,16])<.001,p
        dims={d["ref"]:d for d in (await draw("list_dimensions"))["dimensions"]}
        assert len(dims)==5 and dims["bore"]["value"]==diameter
        assert all(x["associations"]>0 for x in dims.values())
        checks=(await draw('check_drawing_completeness'))['datum_checks']
        assert len(checks)==7
        for frame in frames:
            rows=[x for x in checks if x['object_ref']==frame['ref']]
            for index,(row,spec) in enumerate(zip(rows,frame['segments'],strict=True),1):
                assert row['segment']==index and row['status']==('matched' if spec['datums'] else 'not_specified')
                assert [d['refs'] for d in row['measured']]==[['datum'+letter] for letter in spec['datums']]
        assert (await c("check_update_status"))["healthy"]

    for code,changes in [
        ("GEOMETRY_INVALID",dict(edge=left)),
        ("GEOMETRY_INVALID",dict(segments=[segment(.2),segment(.1)])),
        ("GEOMETRY_INVALID",dict(segments=[segment(.2,"A"),segment(.2,"A")])),
        ("GEOMETRY_INVALID",dict(segments=[segment(.1,"A"),segment(.2,"A")])),
        ("GEOMETRY_INVALID",dict(segments=[segment(.2,"A","A"),segment(.1)])),
        ("GEOMETRY_INVALID",dict(segments=[segment(.2,"A","B"),segment(.1,"B")])),
        ("GEOMETRY_INVALID",dict(segments=[segment(.3,"A","B"),segment(.2,"A"),segment(.1,"A","B")])),
        ("DATUM_NOT_UNIQUE",dict(segments=[segment(.2,"Z"),segment(.1)])),
        ("CANDIDATE_CHANGED",dict(edge="stale"))]:
        assert (await draw(OP,**dict(position,**changes),failure=code))["rollback"]=="succeeded"
    assert len(await symbols())==3
    check_frame((await draw(OP,**position))["detail"],position)
    await c("undo",request_id=t.id)
    assert len(await symbols())==3
    print("PASS rejected invalid rows, datums, targets and undo of one whole composite",t.log)
    for frame in frames:
        check_frame((await draw(OP,**frame))["detail"],frame)
    assert (await draw(OP,**position,failure="REF_EXISTS"))["rollback"]=="succeeded"
    await draw("update_drawing")
    await verify(16)
    name=t.prefix+"_composite.prt"
    await c("save_as",filename=name)
    await c("reopen_part",filename=name)
    await verify(16)
    pdf=await draw("export_pdf",filename=t.prefix+"_composite.pdf")
    assert Path(pdf["path"]).read_bytes().startswith(b"%PDF-")
    print("PASS native CompositeFrame, position 3 rows, line and surface profiles 2 rows, reopen and PDF",t.log)
    await c("set_expression",name="bore_d",value=20)
    await draw("update_drawing")
    await verify(20)
    await c("save_as",filename=t.prefix+"_revised.prt")
    print("PASS pattern diameter 16 -> 20, leaders and all seven rows retained",t.log)


async def main():
    async with session() as s:
        await run_composite(Trial(s))


if __name__=="__main__":
    asyncio.run(main())
