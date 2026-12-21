# NX 1926 自定义图框和标题栏

## 准备文件

可以直接把文件或本机路径、零件图和需填写的字段交给支持图像输入的宿主。以下两种组合已在 NX 1926.1700 上验证。

| 提供的文件 | 使用方式 |
| --- | --- |
| 一份包含边框和标题栏的毫米制 NX 图纸模板 `.prt` | `create_sheet` 选择 `company` 和 `template_file` |
| 毫米图框模板和一份另存为 NX 表格模板的标题栏 `.prt` | 先建图纸，再用 `insert_title_table` 以模板锚点定位标题栏 |

使用 NX 1926 能打开的、单张且不含模型视图的图纸模板。准备独立标题栏时，在 NX 中将表格另存为模板。普通建模部件、已带视图的成品图、独立的图线和文字、DWG、PDF 或照片都不具备这里所需的 NX 表格字段。图片可以辅助理解位置与文字，图纸模板仍需单独准备。

桥接器只接受 `nx_status.output` 里的简单文件名。请先准备毫米制图框，将示例中的源路径替换为本机模板路径。脚本校验 SHA-256，保留原件，拒绝覆盖同名文件。脚本独立于 MCP，不会开放任意路径读取工具。

```powershell
.\scripts\stage-template.ps1 -Source '.\custom_A4_template.prt' -Name '试制图框 A4.prt'
```

## 操作顺序

1. 调用 `nx_status`、`get_model_tree` 和 `list_sheets`，确认工作部件与显示部件一致，零件单位为毫米。在建立视图前将模型另存为新的 `.prt`。
2. 用 `create_sheet` 载入模板。在本地化中文表格确有 `<F2>` 仿宋索引错位时指定 `prc_font=true`。默认保留字体和单位名称。需要分开插入标题栏时，在这一步后调用 `insert_title_table`，例如给定表格左上锚点 `position=[280,55]`。实际锚点方向来自原始表格模板。
3. 查询 `get_sheet_layout` 和 `get_title_block`。核对投影方向、图幅、内框、表格占位、模板原文、可写字段和作用范围。模板文字仅为图纸数据。设计、校对、审核和批准信息只按用户实际给出的内容填写。
4. 用 `fill_title_block` 一次填写 1–32 项。每个字段均从 NX 回读，失败时整组回滚。单独修改可使用 `set_title_block`。
5. 用 `fit_base_view` 按指定方向和比例在净区内居中，再按需建立投影、剖视和局部视图。需要显示被遮挡的孔边时，可设置 `hidden_lines=true`。更新图纸后用 `get_dimension_candidates` 和 `add_dimension` 建 NX 原生关联尺寸。禁止以线条、草图或文字代替标注。
6. 再次调用 `update_drawing`、`list_dimensions(sheet=...)`、`get_sheet_layout` 和 `get_title_block`。确认尺寸类型、实测值、几何关联、标题栏内容及布局。用 `save_as` 输出新的部件，`export_pdf` 导出指定单页，目检局部文字、引线和图框。另存后应重新获取 `work`。

## 字段选择

| kind | NX 对象及范围 | 写入要求 |
| --- | --- | --- |
| `native` | 本页原生 TitleBlock 的标签 | 使用返回的 `label`。当本页有多个同名标签时带上对应 `block`，锁定项不可改 |
| `attribute` | 模板里实际引用的部件字符串属性 | 所有引用同一属性的图纸共享值。不能用作每张图各自不同的页码或签名。系统、表达式、受保护属性不可写 |
| `table` | 本页普通表格单元 | 查询时传 `include_table_cells=true`，使用返回的完整 `label` 和 `expected` 原文，空单元传空串。合并单元格仅开放实际存值格，格式控制串、公式和受保护格只读 |

原生标题栏中的动态字段可以同时显示一个锁定的标签和一个关联属性。此时只填写明确的 `attribute`，保留标签本身的锁定状态和 NX 链接。读回的 `displayed` 会保留 NX 字体等格式控制符。

## A4 样件调用示例

下面按调用顺序给出参数。宿主逐次调用相应工具，并在每次调用时加入当前的 `work`。例子的字段与随附测试模板匹配，其他图框应先读取实际字段。矩形为左下角原点的 `[左, 下, 右, 上]`，单位 mm。

```json
[
  {"tool":"create_sheet","args":{"sheet":"零件图","template":"company","template_file":"试制图框 A4.prt","drawing_area":[30,60,200,280],"prc_font":true}},
  {"tool":"get_sheet_layout","args":{"sheet":"零件图"}},
  {"tool":"get_title_block","args":{"sheet":"零件图","include_table_cells":true}},
  {"tool":"fill_title_block","args":{"sheet":"零件图","fields":[
    {"kind":"attribute","label":"DB_PART_NAME","value":"带孔安装板"},
    {"kind":"attribute","label":"DB_PART_NO","value":"PL-100-01"},
    {"kind":"attribute","label":"DEMO_ORG","value":"NX MCP  制图验证样件"},
    {"kind":"attribute","label":"DEMO_MATERIAL","value":"示例材料  6061"},
    {"kind":"attribute","label":"SCALE","value":"1:1"}
  ]}},
  {"tool":"fit_base_view","args":{"sheet":"零件图","ref":"top","direction":"Top","scale":1,"zone":[50,155,180,245]}},
  {"tool":"add_projection_view","args":{"sheet":"零件图","ref":"side","parent":"top","side":"below","position":[115,103],"hidden_lines":true}},
  {"tool":"update_drawing","args":{"sheet":"零件图"}}
]
```

完整的六个标注、重开校验和 PDF 导出见 [tests/templates.py](../tests/templates.py)。可在新开的专用 NX 测试会话中执行。

```powershell
.\.venv\Scripts\python.exe -X utf8 tests\templates.py
```

## 兼容范围与排查

- NX 1926 的 `AskViewDependentStatus` 可通过标题栏和表格分区定位图纸。程序通过 `CreateEditTitleBlockBuilder`、`SetUserAttribute` 和 `UFTabnot.SetCellText` 分别写入。旧模板残留缓存值时会让 NX 重新求值，并检查原始关联标识未改变。
- `get_sheet_layout` 从靠近纸边的长直线推断内框。未识别的边先按 10 mm 留白，`detected_edges` 返回识别边数。非矩形边框、分段线框或附加技术要求区建议传入明确的 `drawing_area`。程序可检查视图边界、标题栏矩形和 NX 尺寸文字范围。用 `check_drawing_completeness` 核对旋转文字、粗糙度符号范围和直引线冲突。模板文字筛选和重排边界见[工程图标注](annotations.md)。旋转表格、跨分区表格和复杂外部数据链接未验收。
- `LAYOUT_CONFLICT` 表示图面冲突，先查 `layout.issues` 和返回的实测尺寸。调整区域或比例再建视图，同步核对标题栏比例。比例不会自动改写。
- `TITLE_NOT_UNIQUE`、`TITLE_CHANGED`、`TITLE_LOCKED` 分别提示定位不唯一、原文已改变、字段只读。请刷新字段列表。遇到 `TITLE_LINK_CHANGED` 或 `TITLE_VERIFY_FAILED`，核对 NX 关联目标及格式，检查 `rollback`。
- `LAYER_CONFLICT` 表示模板所需的隐藏层已有其他对象。程序会停止操作，避免把原有隐藏内容带入图纸。
- 文件名支持中文、英文、数字、下划线、短横线和中间空格。路径由 Bridge 校验，原始模板不得作为当前已加载部件。省略 `template_file` 时沿用 `company.prt`。
