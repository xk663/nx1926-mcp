using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;
using NXOpen.UF;

namespace NxCad {
    internal static partial class Cad {
        // On NX 1926 a table is part-wide. Its section (or owning TitleBlock)
        // is view-dependent and identifies the actual sheet.
        static bool OnDrawing(Tag tag, DrawingSheet sheet) {
            int dependent; string view;
            U.View.AskViewDependentStatus(tag,out dependent,out view);
            return dependent==1 && Same(view,sheet.View.Name);
        }
        static TitleBlock[] SheetBlocks(DrawingSheet sheet) {
            return P.DraftingManager.TitleBlocks.ToArray().Where(b=>OnDrawing(b.Tag,sheet)).ToArray();
        }
        class TitleTable {
            internal Tag table;
            public string id;
            public int rows,columns;
            public double[] bounds;
            public bool native;
        }
        static TitleTable TableGeometry(Tag table,Tag section,bool native) {
            var tab=U.Tabnot;
            int rows,cols,headers;
            tab.AskNmRows(table,out rows);tab.AskNmColumns(table,out cols);
            tab.AskNmHeaderRows(table,out headers);
            if(rows<0 || cols<1 || headers<0 || (rows+(long)headers)*cols>4096)
                throw new Fault("TABLE_TOO_LARGE","Template exceeds 4096 cells per table","Use a title sheet without a large parts list");
            double w=0,h=0;
            for(int c=0;c<cols;c++) {
                Tag col;double width;
                tab.AskNthColumn(table,c,out col);tab.AskColumnWidth(col,out width);w+=width;
            }
            for(int r=-headers;r<rows;r++) {
                Tag row;double height;
                if(r<0) tab.AskNthHeaderRow(table,-r-1,out row);
                else tab.AskNthRow(table,r,out row);
                tab.AskRowHeight(row,out height);h+=height;
            }
            UFTabnot.SectionPrefs pref;tab.AskSectionPrefs(section,out pref);
            var origin=new double[3];U.Drf.AskOrigin(section,origin);
            // UF_TABNOT_attach_point_t in the 1926 headers: TL, TR, BL, BR.
            int anchor=(int)pref.attach_point;
            double x=origin[0]-((anchor==2 || anchor==4)?w:0),y=origin[1]-(anchor<=2?h:0);
            var bounds=new[]{x,y,x+w,y+h};
            return new TitleTable{table=table,native=native,rows=rows,columns=cols,bounds=bounds,
                id="T"+GeometryKey(string.Join(",",bounds.Select(n=>Dim(Math.Round(n,3))))+"|"+rows+"|"+cols).Substring(0,10)};
        }
        static TitleTable[] SheetTables(DrawingSheet sheet,TitleBlock[] blocks) {
            var result=new List<TitleTable>();
            var seen=new HashSet<Tag>();
            foreach(var block in blocks) {
                var def=P.DraftingManager.TitleBlocks.CreateDefineTitleBlockBuilder(block);
                try {
                    foreach(var section in def.Components.GetArray().OfType<TableSection>()) {
                        Tag table;U.Tabnot.AskTabularNoteOfSection(section.Tag,out table);
                        if(seen.Add(table)) result.Add(TableGeometry(table,section.Tag,true));
                    }
                } finally {def.Destroy();}
            }
            foreach(var table in Tables().Except(seen)) {
                int count;U.Tabnot.AskNmSections(table,out count);
                for(int i=0;i<count;i++) {
                    Tag section;U.Tabnot.AskNthSection(table,i,out section);
                    if(!OnDrawing(section,sheet)) continue;
                    if(count!=1) throw new Fault("SPLIT_TABLE","Multi-section table on "+sheet.Name,"Use a single-section template table");
                    result.Add(TableGeometry(table,section,false));
                }
            }
            return result.OrderBy(t=>t.bounds[0]).ThenBy(t=>t.bounds[1]).ToArray();
        }

        static object InsertTitleTable(JObject a) {
            var sheet=Sheet(a);
            var xy=OnSheet(a,"position",sheet);
            string path=TemplateFile(a);
            var hidden=HiddenLayers();
            var existing=Tables();
            var previous=SheetTables(sheet,SheetBlocks(sheet));
            Tag table;
            U.Tabnot.CreateFromTemplate(path,new[]{xy[0],xy[1],0d},out table);
            if(table==Tag.Null || existing.Contains(table))
                throw new Fault("TABLE_IMPORT_FAILED","NX did not create a title table","Use an NX table saved as a template");
            ShowTemplateLayers(sheet,hidden);
            if((bool?)a["prc_font"]==true) BindChineseFonts(existing,false);
            var layout=LayoutFor(sheet);
            var added=layout.tables.SingleOrDefault(t=>t.table==table);
            if(added==null) throw new Fault("TABLE_IMPORT_FAILED","Table did not attach to the intended sheet");
            if(!ContainsBox(layout.frame,added.bounds) ||
               previous.Any(t=>Intersects(t.bounds,added.bounds)) ||
               (layout.source=="specified" && Intersects(layout.area,added.bounds)) || layout.issues.Count>0)
                throw LayoutFault("Table would leave the sheet or overlap reserved geometry");
            sheet.SetUserAttribute("AI_TITLE_TABLE",-1,Path.GetFileName(path),Update.Option.Now);
            return new {sheet=sheet.Name,table=added};
        }

        class TitleField {
            public string kind,label,text,scope,block;
            public bool locked;
            internal TitleBlock owner;
            internal Tag cell;
            internal List<Tag> links=new List<Tag>();
        }
        static readonly Regex LinkedField=new Regex(@"<W(?:ID[0-9]+\*0)?@([\p{L}_][\p{L}\p{Nd}_ .-]{0,63})>",RegexOptions.CultureInvariant);
        static bool ProtectedAttribute(string key) {
            if(key.StartsWith("AI_",StringComparison.OrdinalIgnoreCase) ||
               key.StartsWith("NX_",StringComparison.OrdinalIgnoreCase) || key.Trim()!=key) return true;
            return P.GetUserAttributes().Any(x=>Same(x.Title,key) &&
                (x.Type!=NXObject.AttributeType.String || x.Locked || x.OwnedBySystem || x.Inherited ||
                 x.Array || x.PdmBased || x.Expression!=null || x.Title!=key));
        }
        static List<TitleField> DiscoverFields(TitleBlock[] blocks,TitleTable[] tables,bool includePlain) {
            var fields=new List<TitleField>();
            var attributes=new Dictionary<string,TitleField>(StringComparer.Ordinal);
            var tab=U.Tabnot;
            foreach(var block in blocks) {
                var origin=new double[3];U.Drf.AskOrigin(block.Tag,origin);
                string key="B"+GeometryKey(string.Join(",",origin.Select(n=>Dim(Math.Round(n,3))))).Substring(0,10);
                var def=P.DraftingManager.TitleBlocks.CreateDefineTitleBlockBuilder(block);
                try {
                    foreach(var c in def.Cells.GetContents())
                        fields.Add(new TitleField{kind="native",label=c.Label,text=c.Text,locked=c.Lock,
                            block=key,scope="sheet",owner=block,cell=c.Cell.Tag});
                } finally {def.Destroy();}
            }
            int budget=8192;
            var linkedTables=new HashSet<Tag>(P.Annotations.HoleTables.ToArray().Select(t=>t.Tag).Concat(P.Annotations.PartsLists.ToArray().Select(t=>t.Tag)));
            foreach(var t in tables) {
                if(linkedTables.Contains(t.table)) continue;
                budget-=t.rows*t.columns;
                if(budget<0) throw new Fault("TABLE_TOO_LARGE","Over 8192 cells","Use a smaller template");
                var rows=new Tag[t.rows];var cols=new Tag[t.columns];
                for(int r=0;r<t.rows;r++) tab.AskNthRow(t.table,r,out rows[r]);
                for(int c=0;c<t.columns;c++) tab.AskNthColumn(t.table,c,out cols[c]);
                // In 1926 a merged range reports itself only at its owning cell,
                // which can be anywhere in the rectangle. Resolve all owners first.
                var cells=new Tag[t.rows,t.columns];
                var covered=new bool[t.rows,t.columns];
                for(int r=0;r<t.rows;r++) for(int c=0;c<t.columns;c++) {
                    tab.AskCellAtRowCol(rows[r],cols[c],out cells[r,c]);
                    Tag r0,c0,r1,c1;tab.AskMergeInfo(cells[r,c],out r0,out c0,out r1,out c1);
                    if(r0==Tag.Null) continue;
                    int rmin=Array.IndexOf(rows,r0),cmin=Array.IndexOf(cols,c0);
                    int rmax=Array.IndexOf(rows,r1),cmax=Array.IndexOf(cols,c1);
                    if(rmin<0 || cmin<0 || rmin>r || cmin>c || rmax<r || cmax<c)
                        throw new Fault("UNSUPPORTED_MERGE","Cannot resolve merged title cell");
                    for(int i=rmin;i<=rmax;i++) for(int j=cmin;j<=cmax;j++)
                        covered[i,j]=(i!=r || j!=c);
                }
                for(int r=0;r<t.rows;r++) {
                    for(int c=0;c<t.columns;c++) {
                        if(covered[r,c]) continue;
                        Tag cell=cells[r,c];
                        string raw;tab.AskCellText(cell,out raw);raw=raw??"";
                        foreach(Match m in LinkedField.Matches(raw)) {
                            string name=m.Groups[1].Value;
                            TitleField attr;
                            if(!attributes.TryGetValue(name,out attr)) {
                                bool locked=ProtectedAttribute(name);
                                attr=new TitleField{kind="attribute",scope="part",label=name,locked=locked,text=locked?null:Attr(P,name)};
                                attributes.Add(name,attr);
                            }
                            attr.links.Add(cell);
                        }
                        if(!includePlain || t.native) continue;
                        UFTabnot.CellPrefs pref;tab.AskCellPrefs(cell,out pref);
                        bool readOnly=pref.is_protected || pref.is_a_formula || pref.is_hidden ||
                            pref.referenced_spreadsheet!=Tag.Null || raw.IndexOfAny(new[]{'<','>','\r','\n'})>=0 ||
                            raw.StartsWith("=") || raw.Length>120;
                        fields.Add(new TitleField{kind="table",scope="sheet",label=t.id+"_R"+(r+1)+"C"+(c+1),
                            text=raw,locked=readOnly,cell=cell});
                    }
                }
            }
            fields.AddRange(attributes.Values);
            return fields;
        }
        static string Evaluated(Tag cell) {
            string value;U.Tabnot.AskEvaluatedCellText(cell,out value);
            return value??"";
        }
        static bool LinkDisplays(Tag cell,string label,string value) {
            string raw;U.Tabnot.AskCellText(cell,out raw);
            var text=Evaluated(cell);
            var links=LinkedField.Matches(raw);
            if(links.Count==1 && links[0].Groups[1].Value==label) {
                // Compare the complete formatted string, including any literal prefix/suffix.
                string expected=LinkedField.Replace(raw,m=>value);
                if(expected==text) return true;
                if(!expected.Contains("<W")) return false;
            }
            // Mixed NX system tokens are expanded independently.
            return text.Contains(value);
        }
        static void WriteLinkedAttribute(TitleField field,string value) {
            // 1926 can cache a placeholder or a previously evaluated template value.
            // Refresh stale links only. NX must resolve the exact same stored ID.
            P.SetUserAttribute(field.label,-1,value,Update.Option.Now);
            foreach(var cell in field.links.Distinct()) {
                if(LinkDisplays(cell,field.label,value)) continue;
                string raw,after;
                U.Tabnot.AskCellText(cell,out raw);
                string link=LinkedField.Replace(raw,m=>m.Groups[1].Value==field.label?"<W@"+field.label+">":m.Value);
                U.Tabnot.SetCellText(cell,link);
                U.Tabnot.AskCellText(cell,out after);
                if(raw!=after) throw new Fault("TITLE_LINK_CHANGED",field.label,"Check the original attribute target in NX");
            }
        }
        static object ReadTitle(JObject a) {
            var sheet=Sheet(a);
            var blocks=SheetBlocks(sheet);
            var tables=SheetTables(sheet,blocks);
            var fields=DiscoverFields(blocks,tables,(bool?)a["include_table_cells"]==true);
            return new {sheet=sheet.Name,count=blocks.Length,tables=tables,
                scope=fields.Select(f=>f.scope).Distinct().Count()==1?fields[0].scope:"mixed",
                cells=fields.Select(f=>new {f.kind,f.label,f.block,f.text,f.locked,f.scope,
                    displayed=f.links.Take(8).Select(Evaluated).ToArray()}).ToArray()};
        }

        static TitleField ResolveField(List<TitleField> fields,JObject item) {
            string key=Text(item,"label"),kind=(string)item["kind"],block=(string)item["block"];
            var matches=fields.Where(f=>f.label==key && (kind==null || kind==f.kind) &&
                (block==null || f.block==block)).ToArray();
            if(matches.Length!=1) throw new Fault("TITLE_NOT_UNIQUE",key,"Refresh get_title_block and specify kind, label and block if needed");
            return matches[0];
        }
        static object FillTitle(JObject a,bool single) {
            var sheet=Sheet(a);
            var items=single?new JArray(a.DeepClone()):a["fields"] as JArray;
            if(items==null || items.Count<1 || items.Count>32 || items.Any(i=>!(i is JObject))) throw Invalid("fields");
            var blocks=SheetBlocks(sheet);
            var tables=SheetTables(sheet,blocks);
            bool includePlain=items.Any(i=>(string)i["kind"]=="table");
            var fields=DiscoverFields(blocks,tables,includePlain);
            var edits=new Dictionary<TitleField,string>();
            foreach(JObject item in items) {
                var f=ResolveField(fields,item);
                if(f.locked) throw new Fault("TITLE_LOCKED",f.label,"Choose an editable label or a linked attribute");
                if(edits.ContainsKey(f)) throw Invalid("duplicate field");
                var value=Text(item,"value",100);
                if(value.Any(char.IsControl) || value.IndexOfAny(new[]{'<','>'})>=0 || value.TrimStart().StartsWith("=")) throw Invalid("plain title text");
                if((f.kind=="table" || item["expected"]!=null) &&
                   (item["expected"]==null || item["expected"].Type!=JTokenType.String || (string)item["expected"]!=(f.text??"")))
                    throw new Fault("TITLE_CHANGED",f.label,"Read get_title_block and supply exact expected text");
                edits.Add(f,value);
            }
            foreach(var group in edits.Where(e=>e.Key.kind=="native").GroupBy(e=>e.Key.owner)) {
                var edit=P.DraftingManager.TitleBlocks.CreateEditTitleBlockBuilder(new[]{group.Key});
                try {
                    foreach(var e in group) {
                        if(edit.Cells.GetContents().Count(c=>!c.Lock && c.Label==e.Key.label && c.Cell.Tag==e.Key.cell)!=1)
                            throw new Fault("TITLE_CHANGED",e.Key.label,"Refresh get_title_block");
                        edit.SetCellValueForLabel(e.Key.label,e.Value);
                    }
                    edit.Commit();
                } finally {edit.Destroy();}
            }
            foreach(var e in edits) {
                if(e.Key.kind=="attribute") WriteLinkedAttribute(e.Key,e.Value);
                if(e.Key.kind=="table") U.Tabnot.SetCellText(e.Key.cell,e.Value);
            }
            foreach(var t in tables.Where(t=>!t.native)) U.Tabnot.Update(t.table);
            foreach(var b in blocks) b.DoUpdate();
            var refreshed=DiscoverFields(blocks,SheetTables(sheet,blocks),includePlain);
            var result=new JArray();
            foreach(JObject item in items) {
                var f=ResolveField(refreshed,item);
                var value=(string)item["value"];
                if(f.text!=value || f.links.Any(c=>!LinkDisplays(c,f.label,value)))
                    throw new Fault("TITLE_VERIFY_FAILED",f.label,"NX did not display the requested value. Check link target and formatting");
                result.Add(new JObject{{"label",f.label},{"value",f.text},{"kind",f.kind},{"scope",f.scope}});
            }
            CheckLayout(sheet);
            if(single) return result[0];
            return new {sheet=sheet.Name,verified=result};
        }
    }
}
