"""NX 1926 real-session native annotation acceptance. Writes only fresh test parts."""
import asyncio
import math
from pathlib import Path
from acceptance import Trial, session, BLOCK, HOLE


async def drawing(t):
    c=t.call
    await t.start()
    await c("create_block",**dict(BLOCK,size=[140,80,20]))
    await c("create_hole",**dict(HOLE,center=[70,40]))
    await c("create_chamfer",ref="cut",target="plate",midpoint=[0,0,10],size=16)
    await c("create_fillet",ref="radius",target="plate",midpoint=[140,80,10],size=12)
    await c("save_as",filename=t.prefix+"_solid.prt")
    await c("create_sheet",sheet="Plate",template="gb_a3")
    await c("add_base_view",sheet="Plate",direction="Top",position=[120,130],scale=1,ref="top")
    await c("add_projection_view",sheet="Plate",parent="top",side="below",position=[190,76],ref="side",hidden_lines=True)
    await c("update_drawing",sheet="Plate")
    async def draw(op,**options):
        return await c(op,sheet="Plate",**options)

    attrs={"MCP_COMPANY":"NX MCP  制图验证样件","DB_PART_NO":"GD-140-01",
           "DB_PART_NAME":"圆角定位板","SCALE":"1:1","NO_OF_SHEET":"1","SHEET_NUM":"1"}
    await draw("fill_title_block",fields=[dict(kind="attribute",label=k,value=v) for k,v in attrs.items()])
    points=(await draw("get_dimension_candidates",view="top"))["candidates"]
    def close(p,xyz):
        return p is not None and math.dist(p,xyz)<0.001
    def line(x,y,u,v):
        return next(p["key"] for p in points if p["edge_type"]=="Linear"
                    and close(p["point"],[x,y,20]) and close(p["other"],[u,v,20]))
    def arc(r):
        return next(p["key"] for p in points if p["kind"]=="center" and p["circleInView"]
                    and abs(p["radius"]-r)<0.001 and abs(p["point"][2]-20)<0.001)
    bevel=line(0,16,16,0)
    top=line(0,80,128,80)
    left=line(0,80,0,16)
    bottom=line(140,0,16,0)
    corner=line(16,0,140,0)
    right=line(140,68,140,0)
    fillet=arc(12)
    bore=arc(10)

    bad=await draw("add_dimension",view="top",ref="invalid",direction="angular",first=bevel,
                   second=bottom,expected=45,position=[92,148],failure="DIMENSION_MISMATCH")
    assert bad["rollback"]=="succeeded" and not (await draw("list_dimensions"))["dimensions"]
    for ref,direction,one,two,pos,value in [
        ("cornerR","radius",fillet,None,[236,196],12),
        ("slope","angular",bevel,corner,[92,148],45),
        ("holeD","diameter",bore,None,[162,187],20),
        ("bevelWidth","horizontal",bevel,corner,[128,113],16),
        ("width","horizontal",top,right,[190,256],140),
        ("height","vertical",top,corner,[63,170],80),
        ("holeX","horizontal",top,bore,[155,228],70),
        ("holeY","vertical",bottom,bore,[274,150],40),
    ]:
        response=await draw("add_dimension",view="top",ref=ref,direction=direction,first=one,
                            second=two,position=pos,expected=value)
        assert response["detail"]["ref"]==ref
    side=(await draw("get_dimension_candidates",view="side"))["candidates"]
    def side_point(z):
        return next(p["key"] for p in side if close(p["point"],[140,0,z]))
    await draw("add_dimension",view="side",ref="thickness",direction="vertical",
               first=side_point(0),second=side_point(20),position=[284,76],expected=20)

    async def tol(dimension,expected,style,**args):
        return await draw("set_dimension_tolerance",dimension=dimension,expected=expected,style=style,**args)
    await tol("width",140,"symmetric",upper=0.05,decimals=2)
    await tol("holeD",20,"deviation",upper=0.025,lower=-0.013,decimals=3)
    await tol("slope",45,"symmetric",upper=0.5)
    await tol("height",80,"limits",upper=0.1,lower=-0.05,decimals=2)
    await tol("thickness",20,"deviation",upper=0,lower=-0.1,decimals=2)
    await tol("cornerR",12,"symmetric",upper=0.1,decimals=1)
    cleared=await tol("cornerR",12,"none")
    assert cleared["detail"]["tolerance"]["type"]=="None"
    for failure,params in [
        ("DIMENSION_MISMATCH",dict(dimension="width",expected=141,style="none")),
        ("GEOMETRY_INVALID",dict(dimension="holeD",expected=20,style="deviation",upper=.025,lower=-.013,decimals=2)),
        ("GEOMETRY_INVALID",dict(dimension="width",expected=140,style="deviation",upper=-.1,lower=.1)),
    ]:
        assert (await tol(**params,failure=failure))["rollback"]=="succeeded"

    frame=dict(view="top",edge=right,fraction=14/68,position=[322,184],ref="normal",
               characteristic="perpendicularity",tolerance_mm=0.05,datums=["A"])
    await draw("add_geometric_tolerance",**frame,failure="DATUM_NOT_UNIQUE")
    await draw("add_datum_symbol",ref="base",letter="A",view="top",edge=bottom,
               fraction=100/124,position=[160,105])
    await draw("add_geometric_tolerance",**frame)
    await draw("add_geometric_tolerance",ref="flat",view="top",edge=left,position=[91,194],
               fraction=.25,characteristic="flatness",tolerance_mm=.03)
    await draw("add_surface_finish",ref="rough",view="top",edge=top,fraction=96/128,
               position=[210,228],parameter="Ra",value_um=1.6,removal="required")
    await draw("update_drawing")

    async def verify():
        dims={d["ref"]:d for d in (await draw("list_dimensions"))["dimensions"]}
        assert len(dims)==9 and all(d["associations"]>0 for d in dims.values())
        assert dims["cornerR"]["type"]=="RadiusDimension" and abs(dims["cornerR"]["value"]-12)<.001
        assert dims["slope"]["type"]=="MinorAngularDimension" and abs(dims["slope"]["value"]-45)<.001
        for ref,style,upper,lower in [("width","BilateralOneLine",.05,-.05),
                 ("holeD","BilateralTwoLines",.025,-.013),("slope","BilateralOneLine",.5,-.5),
                 ("thickness","BilateralTwoLines",0,-.1),("height","LimitTwoLines",.1,-.05)]:
            item=dims[ref]["tolerance"]
            assert item["type"]==style and abs(item["upper"]-upper)<1e-7 and abs(item["lower"]-lower)<1e-7,item
        assert dims["holeD"]["tolerance"]["decimals"]==3
        syms={s["ref"]:s for s in (await draw("list_drafting_symbols"))["symbols"] if s["ref"]}
        assert set(syms)=={"base","normal","flat","rough"},syms
        for ref,p in [("base",[40,0,20]),("normal",[140,54,20]),("flat",[0,64,20]),("rough",[96,80,20])]:
            item=syms[ref]
            assert item["associations"]==1 and item["target"] in {"Edge","DraftingCurve"} and item["view"]=="top",item
            assert item["model_edges"]==1,item
            assert close(item["model_point"],p),item
        assert syms["base"]["type"]=="DraftingDatum" and syms["base"]["detail"]["letter"]=="A"
        for key in ("normal","flat"):
            frame=syms[key]["detail"]
            assert frame["style"]=="SingleFrame" and len(frame["segments"])==1,frame
            assert all(frame[k]==frame["segments"][0][k] for k in ("tolerance_mm","zone","datums"))
        assert syms["normal"]["type"]=="DraftingFcf"
        normal=syms["normal"]["detail"]
        assert normal["characteristic"]=="Perpendicularity" and normal["datums"]==["A"] and normal["tolerance_mm"]=="0.05"
        assert syms["flat"]["detail"]["characteristic"]=="Flatness" and syms["flat"]["detail"]["datums"]==[]
        assert syms["rough"]["type"]=="DraftingSurfaceFinish"
        finish=syms["rough"]["detail"]
        assert (finish["a1"],finish["finish"],finish["standard"])==("Ra 1.6","MaterialRemovalRequired","Gb")
        audit=await draw("check_drawing_completeness")
        assert not audit['text_overlaps'] and len(audit['text_regions'])==9
        assert not audit['issues'] and audit['excluded_template_notes']>0
        assert {p['type'] for p in audit['text_components']['holeD']}=={'Text','Tolerance','DiameterRadius'}
        assert [p['type'] for p in audit['text_components']['slope']]==['Text','Tolerance']
        stacked=next(p for p in audit['text_components']['thickness'] if p['type']=='Tolerance')
        assert stacked['height_mm']>stacked['top_mm']>0 and abs(stacked['region']['angle_rad']-math.pi/2)<1e-6
        assert all(len(r['corners_mm'])==4 for r in audit['text_regions'].values())
        assert abs(audit['text_regions']['thickness']['angle_rad']-math.pi/2)<1e-6
        x,y,u,v=audit['text_bounds']['thickness']
        assert v-y>15 and u-x<10
        assert audit['symbol_bounds']['rough'][3]>240
        checks={row['object_ref']:row for row in audit['datum_checks']}
        assert checks['normal']['status']=='matched' and checks['normal']['measured'][0]['refs']==['base']
        assert checks['flat']['status']=='not_specified'
    await verify()
    for pos,hit in [([92,148],True),([87,158],False)]:
        await draw('add_dimension',view='top',ref='probe',direction='horizontal',first=bevel,second=corner,position=pos,expected=16)
        request=t.id
        audit=await draw('check_drawing_completeness')
        a,b=[audit['text_bounds'][k] for k in ('probe','slope')]
        assert all(min(a[i+2],b[i+2])>max(a[i],b[i])+.01 for i in (0,1)),(a,b)
        assert bool(audit['text_overlaps'])==hit,audit['text_overlaps']
        if hit:
            pair=audit['text_overlaps'][0]
            assert {pair['first'],pair['second']}=={'probe','slope'} and pair['method']=='oriented_rectangles'
        await c('undo',request_id=request)
    print('PASS rotated overlap, separated text, datum review and undo',t.log)
    file=t.prefix+"_annotations.prt"
    await c("save_as",filename=file)
    await c("reopen_part",filename=file)
    await verify()
    pdf=await draw("export_pdf",filename=t.prefix+"_annotations.pdf")
    assert Path(pdf["path"]).read_bytes().startswith(b"%PDF-")
    print("PASS native dimensions, signed tolerances, datum, FCF, surface finish, reopen, PDF",t.log)
    await c("set_expression",name="bore_d",value=24)
    await draw("update_drawing")
    await verify()
    dims=(await draw("list_dimensions"))["dimensions"]
    assert next(x for x in dims if x["ref"]=="holeD")["value"]==24
    await c("save_as",filename=t.prefix+"_changed.prt")
    print("PASS associative update and deviation retention",t.log)
    blend=(await c("get_feature",ref="radius"))["expressions"]
    assert len(blend)==1
    await c("set_expression",name=blend[0],value=10)
    await draw("update_drawing")
    dims={x["ref"]:x for x in (await draw("list_dimensions"))["dimensions"]}
    assert dims["cornerR"]["value"]==10 and dims["cornerR"]["associations"]==1
    print("PASS radius update R12 -> R10",t.log)
    # Keep the extra datums and position frame in the variant only.
    points=(await draw("get_dimension_candidates",view="top"))["candidates"]
    circle=arc(12)
    straight=line(0,80,0,16)
    top=line(0,80,130,80)
    bevel=line(0,16,16,0)
    angle=await draw("add_dimension",view="top",ref="major",direction="angular",
                     first=bevel,second=line(140,0,16,0),position=[110,105],expected=225)
    assert angle["detail"]["type"]=="MajorAngularDimension" and angle["detail"]["associations"]==2
    await c("undo",request_id=t.id)
    asymmetric=await tol("slope",45,"deviation",upper=0.25,lower=-0.5)
    a=asymmetric["detail"]["tolerance"]
    assert a["type"]=="BilateralTwoLines" and abs(a["upper"]-.25)<1e-7 and abs(a["lower"]+.5)<1e-7,a
    await c("undo",request_id=t.id)
    assert (await tol("slope",45,"deviation",upper=.001,lower=-.5,
                      failure="GEOMETRY_INVALID"))["rollback"]=="succeeded"
    await draw("add_datum_symbol",ref="secondDatum",letter="B",view="top",edge=straight,
               fraction=.7,position=[90,165])
    await draw("add_datum_symbol",ref="thirdDatum",letter="C",view="side",edge=next(
        p["key"] for p in (await draw("get_dimension_candidates",view="side"))["candidates"]
        if p["edge_type"]=="Linear" and abs(p["xy"][0]-p["other_xy"][0])>100),
        position=[190,50])
    abc=dict(ref="abc",view="top",edge=circle,position=[310,234],
             characteristic="position",tolerance_mm=.025)
    await draw("add_geometric_tolerance",**abc,datums=["A","B","B"],failure="GEOMETRY_INVALID")
    await draw("add_geometric_tolerance",**abc,datums=["A","B","C"])
    await draw("update_drawing")
    labels={s["ref"]:s for s in (await draw("list_drafting_symbols"))["symbols"] if s["ref"]}
    assert labels["abc"]["detail"]["datums"]==["A","B","C"] and labels["abc"]["detail"]["zone"]=="Diameter"
    assert labels["thirdDatum"]["view"]=="side" and labels["thirdDatum"]["model_edges"]==1
    print("PASS angular deviations, 3 datum references across views and duplicate rejection",t.log)
    for kind,key,letters in [("circularity",circle,[]),("cylindricity",circle,[]),("parallelism",top,["A"]),
                              ("angularity",bevel,["A"]),("straightness",straight,[]),("position",circle,["A"])]:
        r=await draw("add_geometric_tolerance",ref="extra",view="top",edge=key,position=[310,234],
                     characteristic=kind,datums=letters,tolerance_mm=0.025)
        assert r["detail"]["type"]=="DraftingFcf" and r["detail"]["model_edges"]==1
        f=r["detail"]["detail"]
        assert f["characteristic"].lower()==kind and f["datums"]==letters and f["tolerance_mm"]=="0.025",f
        if kind=="position":
            assert f["zone"]=="Diameter"
        await c("undo",request_id=t.id)
    for removal,kind in [("prohibited","MaterialRemovalProhibited"),("unspecified","Basic")]:
        s=await draw("add_surface_finish",ref="finish2",view="top",edge=top,position=[165,240],
                     parameter="Rz",value_um=6.3,removal=removal)
        assert s["detail"]["model_edges"]==1
        assert s["detail"]["detail"]["finish"]==kind and s["detail"]["detail"]["a1"]=="Rz 6.3"
        await c("undo",request_id=t.id)
    print("PASS major angle, 8 geometric characteristics and 3 surface finish modes",t.log)
    await c("save_as",filename=t.prefix+"_variant.prt")


async def run():
    async with session() as s:
        await drawing(Trial(s))


if __name__=="__main__":
    asyncio.run(run())
