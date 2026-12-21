# NX 1926 工程图标注

[真机测试](../tests/annotations.py) · [工具参数](tool_catalog.md)

运行真机测试生成样件后进入 NX 制图，查看 `Plate` 图纸。可在尺寸属性里检查上、下偏差，在基准、形位公差框和表面粗糙度符号上查看 NX 原生对象。图纸使用本机中文 A3 模板。模板右上角自带的“其余”符号不计入本次新增的 4 个符号。

![圆角定位板 A3](../examples/native_annotations_A3.png)

## 如何提供要求

示例需求如下。实际公差、基准顺序、粗糙度及材料去除要求由设计方指定。测试值不作为生产依据。

> 在我提供的图框里绘制圆角定位板。主视图右上圆角标 R12，左下倒角标 45° ±30′。孔径为 20 mm，上偏差 +0.025、下偏差 −0.013 mm。下边所示面作为基准 A，右侧面对 A 的垂直度为 0.05 mm，左侧面平面度为 0.03 mm。上边所示面要求去除材料，粗糙度 Ra 1.6 μm。保存 NX 部件并导出 PDF。

## 创建和检查

1. 用 `nx_status` 核对毫米工作件及 `work`，选择目标图纸和视图。使用自己的图框时见[模板说明](templates.md)。视图创建后调用 `update_drawing`。
2. 用 `get_dimension_candidates` 按视图读取候选。比较模型点 `point`、另一端 `other`、图纸投影 `xy` 与 `other_xy`，重合投影还要核对模型深度。视图或拓扑改变后重新查询。图纸坐标均从左下角起算，单位 mm。
3. 用 `add_dimension` 创建尺寸。半径和直径选择 `kind=center` 且 `circleInView=true` 的候选。角度选择两条不平行的投影直边，各取一个端点确定射线。用 `expected` 指定预期值，NX 实测偏差超过 0.02 mm 或 0.02° 会回滚。测错角时复核端点，不能覆盖尺寸文本。
4. 通过 `list_dimensions` 查到本页尺寸的 `ref` 和名义值后，用 `set_dimension_tolerance` 设置公差。使用原生公差属性，禁止用普通注释、线条或草图代替。
5. 按需放置基准、形位公差框和粗糙度符号。更新视图后用 `list_dimensions` 和 `list_drafting_symbols` 校验对象类型、实测值、公差、引线目标和几何关联。导出前检查图框、标题栏、引线交叉和文字遮挡。图纸净区检查不能保证所有标注互不重叠。
6. 通过 `save_as` 另存为新部件，重开并复核，再用 `export_pdf` 输出单页 PDF。模型改变后需再次更新视图并校验关联。

## 文字与引线

`add_note` 可选 `angle_deg`，范围 −360° 至 360°，默认 0°。`check_drawing_completeness` 只读返回尺寸与注释的 `text_components`，含 NX 字体度量、基线、弧度角和四个角点。`text_bounds` 为图纸坐标下的外包范围，`text_overlaps` 用各组件有向矩形判断，容差 0.01 mm。缺少度量时查看 `issues`。由本桥套用模板的图纸会将没有本桥引用、关联原点和几何关联的普通注释排除在文字审查之外，数量见 `excluded_template_notes`。这可能包括手工添加的独立注释。重排时保留其可见文字作为障碍。

`leaders` 列出不同标注间的直引线交叉、接触、共线重叠。确认需要移动后，在当前毫米页单独调用 `rearrange_drawing_leaders`。`max_shift_mm` 限制单个符号的位移，默认 100 mm，可取 0.1–300 mm。操作只尝试移动本桥建立、关联单条模型直边且有一根直引线的符号，保留原箭头侧。成功返回 `before`、`after` 和 `moves`，可按请求 ID 一次撤销。受限搜索无解、读数不全或结果截断时返回 `LAYOUT_CONFLICT`，检查 `rollback`。曲线引线和有意共用箭头的设计要求仍需人工判断。

## 尺寸公差

以下为 `set_dimension_tolerance` 的参数示例。每次另传当前 `work`、`sheet` 和表中列出的 `dimension`、`expected`。上下偏差均相对名义值输入。

| dimension | expected | style | 附加参数 | 图面结果 |
| --- | ---: | --- | --- | --- |
| width | 140 | symmetric | upper=0.05，decimals=2 | 140 ±0.05 mm |
| holeD | 20 | deviation | upper=0.025，lower=-0.013，decimals=3 | ⌀20，上 +0.025，下 −0.013 mm |
| height | 80 | limits | upper=0.1，lower=-0.05，decimals=2 | 上限 80.10，下限 79.95 mm |
| thickness | 20 | deviation | upper=0，lower=-0.1，decimals=2 | 上 0，下 −0.1 mm |
| slope | 45 | symmetric | upper=0.5 | 45° ±30′ |
| cornerR | 12 | none | 省略偏差和精度 | 清除公差，保留 R12 |

长度公差支持 0–4 位小数，默认 3 位。精度不足导致偏差舍入时拒绝写入。角度公差按度传入，须为整角分的倍数，支持对称、上下偏差和清除，不传 `decimals`。例如 +15′/−30′ 输入 +0.25 和 −0.5。图纸的十进制分隔符和末尾零受 NX 制图样式影响。

## 形位公差与表面粗糙度

以下四个创建工具共用 `work`、`sheet`、`view`、`ref`、`edge`、`position`。其中 `edge` 是候选 key，`position` 是图纸 XY。可选 `fraction` 范围为 0.001–0.999，默认 0.5。直边从所选端点量起，圆弧沿曲线参数计算。

| 工具 | NX 对象 | 使用条件 |
| --- | --- | --- |
| add_datum_symbol | DraftingDatum | 选择投影直边或正视完整圆，letter 取本页唯一的大写字母 A–Z |
| add_geometric_tolerance | DraftingFcf | 单框，tolerance_mm 为 mm。按下表填写 characteristic 和 datums |
| add_composite_geometric_tolerance | DraftingFcf | 复合框，位置度、线轮廓度和面轮廓度支持 2–128 段。详见[分段参数及样件](composite.md) |
| add_surface_finish | DraftingSurfaceFinish | GB 样式，parameter 取 Ra 或 Rz，value_um 为 μm。removal 可取 required、prohibited、unspecified，分别表示要求去除材料、禁止去除材料、未指定 |

| 类别 | characteristic | 基准要求 |
| --- | --- | --- |
| 形状 | 直线度 straightness、平面度 flatness、圆度 circularity、圆柱度 cylindricity | 不填基准 |
| 方向 | 平行度 parallelism、垂直度 perpendicularity、倾斜度 angularity | 按主次顺序传 1–3 个本页已有且不重复的基准字母 |
| 位置 | 位置度 position | 同上，选择正视圆，使用直径公差带 |

符号的引线可能关联模型边 `Edge` 或制图曲线 `DraftingCurve`。后一种情况还会查询父模型边。回读包含关联数、首个引线目标、视图和拾取点。形位公差按原生样式读取全部有效段，首段还保留原接口字段。可分别设置公差值和基准的[材料条件修饰符](materials.md)。粗糙度支持 GB 的 Ra 和 Rz。工具不自动判定制造要求是否合理。

## 真机复验

在启动了本项目 Bridge 的专用 NX 1926 会话中运行，当前工作件应为空或为输出目录里的 nx 前缀测试件。

```powershell
.\.venv\Scripts\python.exe -X utf8 tests\annotations.py
.\.venv\Scripts\python.exe -X utf8 tests\leader_layout.py
```

脚本生成新样件，保存并重开后检查 9 个尺寸及 4 个新增符号。修改孔径、圆角和其他公差的试验使用后续副本，初始样件保留原始 ⌀20 和 R12。详见[真机记录](verified.md)。
