"""NX 1926 journal. Customize a disposable copy, never edit the installed template."""
import os
import re
import NXOpen as N
import NXOpen.UF

source = os.environ["NX_FIXTURE_NAME"]
assert re.match(r"\Anx[0-9a-f]{10}_fixture\.prt\Z", source)
folder = os.path.join(os.environ["LOCALAPPDATA"],"nx-ai-bridge","parts")
s=N.Session.GetSession()
p,st=s.Parts.OpenDisplay(os.path.join(folder,source))
u=N.UF.UFSession.GetUFSession()
tab=u.Tabnot
count=0
obj=0
while True:
    obj=u.Obj.CycleObjsInPart(p.Tag,N.UF.UFConstants.UF_tabular_note_type,obj)
    if obj==0: break
    if u.Obj.AskTypeAndSubtype(obj)[1]!=N.UF.UFConstants.UF_tabular_note_subtype: continue
    if (tab.AskNmRows(obj),tab.AskNmColumns(obj))!=(5,7): continue
    def cell(r,c):
        return tab.AskCellAtRowCol(tab.AskNthRow(obj,r),tab.AskNthColumn(obj,c))
    tab.SetCellText(cell(4,1),"<C1.350><F2><W@DEMO_ORG><F><C>")
    tab.SetCellText(cell(3,0),"<C1.500><F2><W@DEMO_MATERIAL><F><C>")
    tab.Update(obj)
    table=next(o for o in p.Layers.GetAllObjectsOnLayer(170) if o.Tag==obj)
    title_file=os.path.join(folder,source.replace("_fixture","_table"))
    assert not os.path.exists(title_file)
    table.SaveAsTemplate(title_file)
    count+=1
assert count==1
status=p.Save(N.BasePart.SaveComponents.FalseValue,N.BasePart.CloseAfterSave.FalseValue)
assert status.NumberUnsavedParts==0
status.Dispose()
