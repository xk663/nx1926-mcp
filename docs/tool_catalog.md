# 工具目录

共 185 个工具。参数后加 ? 表示可省略。精确类型和可枚举值见 [JSON Schema](tools.json)。

### `nx_status()`

首先调用。返回连接、NX 版本、work、单位、工具、输出目录和最近撤销 id。断开请运行 start-nx.ps1。

### `list_parts()`

列出本会话已加载部件、路径、工作及显示状态。

### `request_status(request_id)`

按原始请求 id 返回 queued/running/completed/unknown 与已有结果。未知时核对模型，勿重发。

### `cancel_request(request_id)`

请求在安全边界停止，返回状态。不会中断执行中的 NX 调用或自动撤销已完成操作。

### `get_model_tree(work)`

查询工作部件特征序列、类型、引用、表达式和错误。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `get_expressions(work)`

查询表达式名、单位、类型和右侧公式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_bodies(work)`

查询实体及其特征引用。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `check_update_status(work)`

查询特征错误、更新错误数量与 healthy。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_edges(work, target)`

按单实体特征引用查询直边世界中点、长度 mm 和 entity_ref。全部边用 query_geometry(kind=edge)。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `measure_distance(work, first, second)`

按两个独立实体的特征引用返回最小距离和最近点，单位 mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `get_feature(work, ref)`

按持久 AI_REF 查唯一特征、抑制与错误状态。歧义时重新查树。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `get_attr(work, ref, key)`

按特征引用和属性键读取字符串，缺失返回 null。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `bbox(work, ref?)`

量取世界轴向 min、max 和 size，单位 mm，WCS 须与绝对轴对齐。 省略 ref 汇总所有实体，指定 ref 时须为单个实体。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `mass_props(work, ref?)`

按 NX 实体密度实测 area_mm2、volume_mm3 和 mass_kg。 省略 ref 汇总所有实体，指定 ref 时须为单个实体。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_oriented_drilled_hole(work, ref, target, entry, direction, thickness, diameter, expression, drill)`

平行端面板件的法向盲孔、圆柱沉孔或锥形沉头。entry 为世界坐标入口，direction 为朝内单位向量，thickness 为板厚。盲孔 depth 指直壁深，角度为全角，tip_angle=180 表示平底。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_oriented_cylinder(work, ref, origin, direction, diameter, height)`

指定底面圆心和任意单位轴向建立独立参数化圆柱。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_oriented_hole(work, ref, target, entry, direction, depth, diameter, expression)`

两平行端面之间的法向通孔。entry 为世界坐标入口，direction 为指向内部的单位向量，depth 为端面间距。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_datum_plane(work, ref, origin, normal)`

用世界坐标点和单位法向创建独立 NX 基准面，按 list_datum_planes 回读。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_datum_axis(work, ref, origin, direction)`

用世界坐标点和单位方向创建独立 NX 基准轴，按 list_axes 回读。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_rectangle_sketch(work, ref, origin, x_axis, y_axis, width, height, width_expression, height_expression)`

任意正交单位轴定义工作平面，固定起点，宽高由两个新的毫米表达式驱动。要求 NX 解算后自由度为零。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_plate_draft(work, ref, target, angle)`

对未修改的 BLOCK 或局部矩形草图拉伸体的四个侧面沿毛坯轴向内拔模，底面不动，输入角度 °。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_internal_thread(work, ref, target, size, depth)`

在具有完整同轴圆边的任意方向 Ø5 SIMPLE HOLE 创建右旋公制粗牙 M6 x 1.0 原生符号螺纹。depth 为螺纹长度 mm，回读实际规格和关联。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_drilled_hole(work, ref, target, center, diameter, expression, drill)`

在水平顶面向 -Z 建盲孔、通孔带圆柱沉孔或锥形沉头。盲孔 depth 指直壁深，tip_angle 与 included_angle 均为全角 °，tip_angle=180 表示平底。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_plane_sketch(work, ref, origin, x_axis, y_axis, points, constrain_axes)`

用原点与两条正交单位轴定义右手平面，局部 XY 点构成闭合折线。constrain_axes 为真时给局部水平和垂直边添加原生约束。回读实际剩余自由度。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_sketch(work, ref, points, z)`

在 Z=z 的 XY 平面建闭合折线草图，points 为 4–65 个 XY 点，首尾相同，不得自交或连续共线。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_extrude(work, ref, sketch, height)`

按闭合 sketch 引用拉伸新实体。create_plane_sketch 沿局部正法向，其他草图沿世界 +Z。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_revolve(work, ref, sketch, axis_origin, angle)`

将闭合 XY 草图绕过 axis_origin 的 +X 轴回转 0.1–360°，轮廓应在轴同一侧。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_fillet(work, ref, target, midpoint, size)`

按 list_edges 返回的唯一直边中点倒圆角，size 为半径。拓扑变化后重新选边。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_chamfer(work, ref, target, midpoint, size)`

按 list_edges 返回的唯一直边中点作等距倒角，size 为偏置量。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `pattern_linear(work, ref, seed, count, pitch)`

沿世界 +X 阵列简单孔 seed，count 含种子 2–50，pitch 为节距。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `pattern_circular(work, ref, seed, count, center, angle)`

绕过 center 的 +Z 轴阵列简单孔 seed，count 含种子 2–50，angle 为步进角 0.1–180°，总跨度小于 360°。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `boolean(work, ref, target, tool, mode)`

指定两个不同实体的特征引用做并、减或交，工具体会被消耗。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_sphere(work, ref, center, diameter)`

按球心和直径建立球体。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_cone(work, ref, origin, base_diameter, top_diameter, height)`

从 origin 底面圆心沿 +Z 建圆锥或锥台，顶径可为 0。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_block(work, ref, origin, size)`

建独立长方体，origin 为最小角 XYZ，size 为 XYZ 边长。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_hole(work, ref, target, center, diameter, expression)`

在 target 单实体的水平顶面向 -Z 打独立贯穿孔。center 为绝对 XY，expression 为新孔径表达式名，孔须位于上下平面内。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_cylinder(work, ref, origin, diameter, height)`

以底面圆心 origin 沿 +Z 建独立圆柱，给出直径和高度。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `set_expression(work, name, value)`

将现有可编辑长度表达式改为指定毫米数，返回实际表达式。先查 get_expressions。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_expression(work, name, value)`

创建独立毫米长度表达式，名称必须唯一，返回实际表达式。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `rename_feature(work, ref, name)`

修改特征显示名，保留 AI_REF。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `set_attr(work, ref, key, value)`

设置特征字符串属性，键不得以 AI_ 开头。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `suppress_ref(work, ref, suppressed)`

按引用抑制或恢复特征，先核对依赖。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `delete_ref(work, ref)`

删除指定无子特征的特征，仅在明确需要删除时使用。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `update_model(work)`

执行 NX 更新，返回 updated。 毫米部件，世界坐标 ±100000 mm，尺寸 0.1–10000 mm，返回请求 id、更新状态与受影响特征或表达式。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `batch(work, ops, atomic?)`

按顺序原子执行 1–32 个建模编辑 {op,params}，共用 work，单位 mm，返回每步结果。失败查从 0 开始的 step 和 rollback。禁止文件、装配、工程图和查询操作。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `undo(work, request_id)`

仅撤销当前部件最新一次 Bridge 建模请求，提供其返回的 id。用户有后续操作时拒绝并提示人工检查。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `set_work(work, filename)`

切换到输出目录内唯一已加载的 .prt，含本会话尚未保存的新件。按 list_parts 的文件名匹配，不打开或保存文件，返回新 work。工作流内仍须校验已保存文件。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `new_part(work, filename)`

新建空白毫米 .prt 并激活，返回新 work。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `open_part(work, filename)`

打开已存在 .prt，返回新 work。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `save_as(work, filename)`

将工作部件另存为全新 .prt，活动路径及 work 随之改变。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `reopen_part(work, filename)`

仅关闭并重开当前已保存且无修改的同名 .prt，返回新 work。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `export_step(work, filename)`

将已另存的实体导出为 STEP AP214 .stp。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `export_iges(work, filename)`

将已另存的实体导出为 IGES .igs。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `export_stl(work, filename)`

将当前所有实体导出为二进制 STL .stl，弦高 0.05 mm。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `export_dxf(work, filename)`

将已另存的建模几何导出为三维 .dxf。 仅限输出目录内简单文件名，返回路径或部件状态，禁止覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `import_step(work, source, filename)`

将输出目录内 AP214 source .stp 翻译为新的 filename .prt，返回路径，随后检查 list_parts。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `screenshot(work, filename, view?)`

保存当前显示部件 PNG，返回文件路径和 MCP 图像。用新 .png 名称，iso 等轴测、top 顶视、current 保留当前视角。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_components(work)`

列出一级组件的实例引用、位置 mm、固定状态与约束求解状态。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_component(work, ref, filename, origin)`

把输出目录内已保存毫米 .prt 作为一级组件加入。origin 为绝对坐标 mm，朝向与装配一致，返回实例信息。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `remove_component(work, ref)`

按唯一组件引用移除无约束的直接实例。后代受当前装配约束时拒绝，不删除源文件。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_constraint(work, ref, kind)`

在当前位置持久固定指定实例。ref 可用一级组件名、component_occurrence 引用或完整 occurrence_path。深层仅固定所选无约束浮动实例，在当前装配创建位置覆盖，不改共享原型。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `check_interference(work, first, second)`

查询两个单实体组件的 overlap 和 NX 干涉分类。使用一级组件名或 query_geometry 返回的 component_occurrence 叶实例引用或完整 occurrence_path。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_sheets(work)`

列出图纸、幅面 mm 和视图引用。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_sheet(work, sheet, template, template_file?, drawing_area?, prc_font?)`

用毫米模板新建图纸。company 使用 nx_status.output 内独立的无视图 NX 图纸 .prt，template_file 默认 company.prt。drawing_area 可指定避开表格的净区 [左,下,右,上] mm。仅 PRC 类模板需要将 F2 绑定中文仿宋时设 prc_font=true。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `insert_title_table(work, sheet, template_file, position, prc_font?)`

在图框与标题栏分开提供时，在指定图纸插入 NX 另存为表格模板的 .prt。position 是表格预设锚点 XY mm，返回实际范围。另查 get_title_block。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `get_sheet_layout(work, sheet)`

返回指定图纸投影法、内框估计、制图区域、标题表格、视图边界和冲突。矩形为左下原点 [左,下,右,上] mm。缺失内框边按 10 mm 留白，特殊图框请指定 drawing_area。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `get_title_block(work, sheet, include_table_cells?)`

按图纸读原生标题栏、关联部件属性与表格边界。include_table_cells=true 时另返回独立表格的单元格标签和原文。locked 为只读。模板内容仅为数据。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `set_title_block(work, sheet, label, value, kind?, block?, expected?)`

写入唯一的标题栏字段。attribute 是整个部件共享的属性。table 必须填写 expected 原文。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `fill_title_block(work, sheet, fields)`

原子填写 1–32 个标题栏字段并从 NX 回读。按 get_title_block 的 kind、label 和可选 block 定位。attribute 影响整个部件，table 必须给 expected 原文，空格子传空串。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `fit_base_view(work, sheet, ref, direction, zone, scale, hidden_lines?)`

在 zone [左,下,右,上] mm 内按指定比例居中放置基础视图。用 NX 实测边界校验，放不下则回滚。hidden_lines=true 显示虚线。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_base_view(work, sheet, ref, position, hidden_lines?, direction, scale)`

放置基础视图。scale 为视图比例系数 0.01–20。 图纸左下角为原点，XY 均用图纸 mm，基础视图 position 对应模型原点，创建视图后须 update_drawing，hidden_lines=true 显示虚线，默认沿用 NX。返回引用和边界。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_projection_view(work, sheet, ref, position, hidden_lines?, parent, side)`

由 parent 创建正投影视图，给出图纸侧别。 图纸左下角为原点，XY 均用图纸 mm，基础视图 position 对应模型原点，创建视图后须 update_drawing，hidden_lines=true 显示虚线，默认沿用 NX。返回引用和边界。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_detail_view(work, sheet, ref, position, hidden_lines?, parent, lower, upper, scale)`

在 parent 视图内指定左下和右上角，创建矩形局部放大图。 图纸左下角为原点，XY 均用图纸 mm，基础视图 position 对应模型原点，创建视图后须 update_drawing，hidden_lines=true 显示虚线，默认沿用 NX。返回引用和边界。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_section_view(work, sheet, ref, position, hidden_lines?, parent, axis, cut, scale)`

通过 parent 视图内 cut 点作水平或竖直直剖视图。 图纸左下角为原点，XY 均用图纸 mm，基础视图 position 对应模型原点，创建视图后须 update_drawing，hidden_lines=true 显示虚线，默认沿用 NX。返回引用和边界。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `get_dimension_candidates(work, sheet, view)`

返回模型边候选的 key、模型点 point、图纸 xy、edge_type、另一端 other 和 other_xy、圆弧 radius、正对视图标志 circleInView 和完整圆标志 fullCircle。最多 1024 项，视图或拓扑变化后重查。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_note(work, sheet, position, text, angle_deg?)`

在图纸指定 XY mm 位置创建单行纯文本注释，最长 80 字符。angle_deg 为相对图纸横轴的逆时针角度。返回注释引用和 NX 实测范围。禁止代替尺寸、公差和粗糙度符号。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_dimension(work, sheet, view, first, second?, direction, position, expected, ref?)`

创建 NX 原生关联尺寸。水平、垂直以两点定位，半径与直径选正对视图的圆心 key。angular 选两条直边的端点 key，换端点可改变测量方向。expected 为实际 mm 或角度 °，误差超过 0.02 回滚。返回持久 ref、类型、实测值和关联数。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_dimensions(work, sheet?)`

列出部件或指定图纸的尺寸 ref、实际值、单位、NX 公差、类型、关联数和图纸位置 mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `set_dimension_tolerance(work, sheet, dimension, expected, style, upper?, lower?, decimals?)`

按本页尺寸 ref 和名义值 expected 设置原生尺寸公差。symmetric 给正 upper，deviation 或 limits 给带符号的 upper 和 lower 偏差，none 清除。毫米默认 3 位，decimals 可选 0–4。角度以度输入整角分偏差，仅支持对称、偏差及清除，不传 decimals。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_datum_symbol(work, sheet, view, ref, edge, position, fraction?, letter)`

在投影直边或正视完整圆创建带关联引线的 NX DraftingDatum，letter 为本页唯一大写字母。 edge 取 get_dimension_candidates 的 key，fraction 从该端点到另一端点或沿圆弧参数的比例，默认中点。position 是图纸 XY mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_composite_geometric_tolerance(work, sheet, view, ref, edge, position, fraction?, characteristic, segments)`

在 NX 1926 创建一个原生复合形位公差框。position 选正视完整圆，首段须有基准。line_profile 线轮廓度和 surface_profile 面轮廓度可选投影直边或正视圆弧。segments 自上而下 2–128 段，框体须在图纸净区内，每段 tolerance_mm 严格递减，datums 给本页已有的 0–3 个基准字母。下段只能沿用上一段从首项起的基准顺序和修饰符或省略。每段独立指定公差值修饰符。禁止叠放单框。 公差值后用 material_modifier，基准字母后用与 datums 一一对应的 datum_modifiers。可选 none 无符号、MMC 最大实体、LMC 最小实体、RFS 显式圈 S。默认不标，按设计要求选用。公差值修饰仅用于正视完整圆的轴线位置度、方向公差及直线度，基准修饰仅用于可识别的圆形尺寸要素。 edge 取 get_dimension_candidates 的 key，fraction 从该端点到另一端点或沿圆弧参数的比例，默认中点。position 是图纸 XY mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_geometric_tolerance(work, sheet, view, ref, edge, position, fraction?, characteristic, tolerance_mm, datums?, material_modifier?, datum_modifiers?)`

创建 NX 单格形位公差框。形状公差不传基准，方向、位置公差按顺序给 1–3 个已有基准字母，位置度选正视圆并使用直径公差带。数值取用户要求，单位 mm。 公差值后用 material_modifier，基准字母后用与 datums 一一对应的 datum_modifiers。可选 none 无符号、MMC 最大实体、LMC 最小实体、RFS 显式圈 S。默认不标，按设计要求选用。公差值修饰仅用于正视完整圆的轴线位置度、方向公差及直线度，基准修饰仅用于可识别的圆形尺寸要素。 edge 取 get_dimension_candidates 的 key，fraction 从该端点到另一端点或沿圆弧参数的比例，默认中点。position 是图纸 XY mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_surface_finish(work, sheet, view, ref, edge, position, fraction?, parameter, value_um, removal)`

创建关联模型边的 NX GB 表面粗糙度符号，参数 Ra 或 Rz，value_um 单位微米。removal 指定要求去除、禁止去除或未指定加工方式。 edge 取 get_dimension_candidates 的 key，fraction 从该端点到另一端点或沿圆弧参数的比例，默认中点。position 是图纸 XY mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_drafting_symbols(work, sheet)`

从指定图纸回读 NX 原生基准、形位公差框的 style 和全部有效 segments（公差值、区域、有序基准、各自材料条件修饰符）及框体 bounds、粗糙度符号和引线的对象类型、目标边拾取点、关联数。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `update_drawing(work, sheet)`

更新指定图纸全部视图并返回图幅及视图引用。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `export_pdf(work, sheet, filename)`

将指定图纸单页导出到新 .pdf，返回路径及字节数。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_drawing_plan(work, sheet, reserve_bottom?, include_isometric?)`

依据包围盒、孔轴和主要平面推荐主视方向及是否补充轴测图。在当前无视图页避让表格，默认三视图，include_isometric=true 增加同尺度轴测图。reserve_bottom 从净区底部预留 mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `preview_drawing_plan(work, sheet, reserve_bottom?, include_isometric?, plan_id)`

在不可见撤销标记内试排并撤回 Front 基础视图、两幅关联投影和可选同尺度轴测图。输入原 plan_id 与相同 reserve_bottom、include_isometric。回读 title_scale，不自动修改标题栏。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `apply_drawing_plan(work, sheet, reserve_bottom?, include_isometric?, plan_id)`

在一个事务内创建并复核 Front 基础视图、两幅关联投影和可选同尺度轴测图。输入原 plan_id 与相同 reserve_bottom、include_isometric。回读 title_scale，不自动修改标题栏。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_weld_symbol(work, sheet, view, ref, edge, position, fraction?, weld, size_mm, size_code)`

在投影直边创建 NX 箭头侧角焊缝符号。A 表示焊喉厚度，Z 表示焊脚尺寸。仅使用明确给出的焊接要求。 edge 取 get_dimension_candidates 的 key，fraction 从该端点到另一端点或沿圆弧参数的比例，默认中点。position 是图纸 XY mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_symmetry_centerline(work, sheet, view, ref, first, second)`

在同一视图选择两个不同正视圆心，创建原生对称中心线。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_thread_callout(work, sheet, view, ref, first, thread, position)`

在本桥 M6 x 1.0 符号内螺纹的正视入口圆处，直接关联 Thread 特征，按 NX 原生孔标注显示规格、螺距和深度。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_center_mark(work, sheet, view, ref, first)`

在当前页用正视完整圆的候选 key 创建原生中心标记。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_centerline(work, sheet, view, ref, first, second)`

在当前页用两条平行直边的候选 key 创建原生二维中心线。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_chamfer_dimension(work, sheet, view, ref, first, second, position, expected)`

当前页创建原生 45° 倒角尺寸。first 选投影上的倒角边，second 选相邻直边，使用同一端点的候选 key。expected 为直角边长 mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_hole_callout(work, sheet, view, ref, first, position, expected)`

当前页使用正视圆孔的候选 key 创建原生 HoleDimension，回读孔径 mm 和关联数。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_balloon(work, sheet, table, view, ref, edge, position)`

按当前页明细表和装配视图选取实例边添加原生序号气泡，返回实际关联。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_parts_list(work, sheet, ref, position)`

在当前页创建关联装配的 NX 原生明细表，返回单元格、行列数和实际边界。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_hole_table(work, sheet, view, ref, origin, circles, position)`

当前页从投影直边端点 origin 和正视完整圆 circles 的候选 key 创建原生坐标原点与孔表，返回行列数、关联数和边界。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `check_drawing_completeness(work, sheet, required_fields?, required_dimensions?)`

只读复核当前页图框、视图、尺寸及注释的 NX 文字组件有向框、符号范围、形位框基准关联。报告直引线交叉、共线重叠和接触，可另用 rearrange_drawing_leaders。曲线引线与共用箭头意图需人工复核。按基础视图检查比例与指定标题字段。required_dimensions 按 ref、单位、名义值和最大误差核对漏标和错标。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `rearrange_drawing_leaders(work, sheet, max_shift_mm?)`

在当前毫米图纸上自动避让直引线交叉、重叠和接触。仅移动本桥创建的单边关联符号，尺寸、注释和视图不动。每个符号最多移动 max_shift_mm，回读关联及全页直引线。无解或读数不完整返回 LAYOUT_CONFLICT 并回滚。曲线引线不在核对范围内。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `export_drawing_dxf(work, sheet, filename)`

将已保存的指定工程图页导出为新的二维 DXF。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `export_multi_sheet_pdf(work, sheets, filename)`

按给定顺序将 2–32 个不同图纸页导出到全新 PDF。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `nx_capabilities()`

读取当前 NX 和 UF 版本、会话类型、可用引用、事务和批处理边界。许可未检测时不推断可用。

### `get_brep_fingerprint(work, ref?)`

只读单个实体的 B-Rep 指纹。省略 ref 时要求唯一实体，也可用特征 AI_REF 指定。返回面、边、顶点数、曲面类型分布、逐边相邻面索引对（从 0 起）、各面包围盒及圆柱直径 mm。限 512 面、1024 边，WCS 与绝对轴对齐。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `query_geometry(work, kind, offset?, limit?, generation?)`

按 kind 分页读取当前毫米部件，返回 entities、generation 和 next_offset。翻页传原 generation。occurrence_hole 按原型孔特征和完整实例路径返回装配入口中心、孔轴和实际孔径。CAM/CAE 未验证时拒绝。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_faces(work, offset?, limit?, generation?)`

按实体列出面、平面法向、柱面轴向及 UF 包围范围。 返回 entities，翻页传原 generation。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_holes(work, offset?, limit?, generation?)`

列出活动 SIMPLE HOLE 及本桥创建的沉孔和沉头孔。返回入口中心、方向、实测孔径和圆柱壁范围。专用钻孔的 geometric_size.profile 按完整圆边与锥面回读深度、大径及全角，无法核实时为空。不推断阵列副本或导入孔。 返回 entities，翻页传原 generation。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_axes(work, offset?, limit?, generation?)`

列出基准轴和可识别孔的轴线。 返回 entities，翻页传原 generation。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_datum_planes(work, offset?, limit?, generation?)`

列出原生基准面原点和法向。 返回 entities，翻页传原 generation。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `list_coordinate_systems(work, offset?, limit?, generation?)`

列出坐标系与 WCS 的原点、XYZ 方向。 返回 entities，翻页传原 generation。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `resolve_entity(work, ref)`

优先核对原生对象，再按精确签名唯一匹配。过期或歧义时停止。 ref 用 NX1 引用或旧特征 AI_REF。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `get_entity_signature(work, ref)`

返回当前几何签名、匹配方式和引用。 ref 用 NX1 引用或旧特征 AI_REF。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `measure_entity(work, ref)`

返回实测面积、周长、边长、孔径或结果实体包围盒与质量属性，按对象种类选择。 ref 用 NX1 引用或旧特征 AI_REF。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `preview_operation(work, ops)`

在不可见 UndoMark 中试算 1–32 个建模编辑，回读实测值后整体撤回。检查 rollback。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `collect_model_evidence(work)`

同一次 UI 调用读取部件、模型树、表达式、实体、孔、测量和更新状态、装配、图纸及检查点。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `validate_model_spec(spec)`

检查结构化图纸、单位、尺寸来源及未确认项。unknown、assumed 或待确认项均禁止建模。

### `create_model_plan(spec)`

生成特征顺序、父子关系、基准、表达式、几何预期与整批回滚范围。板件、圆柱和独立通孔可推导拓扑，完整 B-Rep 指纹与质量在 NX 试算中确定。

### `preview_model_plan(work, spec)`

在空白毫米部件试算并撤回。成功返回预期质量、实测 B-Rep 指纹和仅适用于该部件与规格的 preview_id。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `apply_model_plan(work, spec, preview_id)`

给出相同规格与预演 ID，按单事务提交，提交前核对 B-Rep 指纹、几何与更新状态，提交后读取证据和 PNG。仅确认 PNG 缺失且检查点一致时另取一次新图，返回 recovered_from。证据失败时检查 committed，禁止重发。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `compare_model_to_spec(work, spec)`

按规格比较 B-Rep 指纹、包围盒、特征、体积、孔中心、孔径与健康状态。逐孔检查盲孔直壁深和钻尖角、沉孔及沉头孔大径和深度、沉头全角。返回差异及指纹基准来源，复杂组合需保留对应预演记录。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_capabilities()`

检查本机 cam_base、NXOpen.CAM、毫米铣削模板和 CAM 会话。

### `cae_capabilities()`

检查本机 CAE 建模许可、NXOpen.CAE、材料库和 Nastran 安装状态。求解许可独立标明。

### `cam_create_setup(work, template)`

在无加工设置的毫米工作件创建 NX 原生 mill_planar 设置，回读组。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_create_tool(work, ref, diameter_mm, flute_length_mm, length_mm)`

按毫米创建 MILL 立铣刀，回读直径、刃长和总长。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_load_library_tool(work, ref, tool_id, holder_id)`

从当前 NX 公制库调入 NXT0201 系列立铣刀，要求原配 HLD001 刀柄编号一致。回读刃长、刀长与刀柄各段尺寸，用于本桥三轴铣削和碰撞检查。装夹伸出量需现场复核。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `check_design_intent(work)`

只读当前工作件特征顺序、父子及表达式依赖。levels 按建议（已抑制特征）、风险（NX 更新错误）、需人工确认（抑制父项、体签名相同或无体）分组。finding_index 从 0 索引原 findings，新增提示为 null。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `check_manufacturability(work, min_edge_mm, max_depth_diameter, min_web_mm, min_bottom_mm?)`

只读检查矩形板或圆柱毛坯同一端面的法向孔，支持旋转放置。按用户阈值检查孔口边距、圆柱段轴向跨度与小径比、投影孔间净距和可选盲孔底厚 min_bottom_mm。levels 按建议（阈值边界）、风险（超限）、需人工确认（缺底厚阈值或无孔块）分组。finding_index 从 0 索引原 findings，新增提示为 null。复杂拓扑返回 API_UNVERIFIED。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `analyze_change_impact(work, expression)`

按表达式名称追踪直接使用者和后代，列出图纸、装配、加工与仿真复核候选。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `compare_parts(work, baseline_id?)`

只读比较特征、实体签名和测量。首次省略 baseline_id，后续传同一 NX 会话本工具返回的 snapshot_id。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `compare_drawings(work, baseline_id?)`

只读比较图纸视图、尺寸、符号、标题和孔表。首次省略 baseline_id，后续传同一 NX 会话本工具返回的 snapshot_id。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `compare_assemblies(work, baseline_id?)`

只读比较装配实例与约束。首次省略 baseline_id，后续传同一 NX 会话本工具返回的 snapshot_id。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `check_planar_walls(work, ref, pull_direction, min_draft_deg, tool_radius_mm)`

只读检查单个全平面直边实体，最多 128 面、256 边。pull_direction 为单位向量。按外法向与该方向点积的反正弦检查有符号拔模角，跳过垂直于该方向的端面。检查平行于该方向的直角内棱，按刀具半径提示可能残留。不能证明整体可脱模或可加工。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_create_chamfer_tool(work, ref, diameter_mm, flute_length_mm, length_mm, chamfer_length_mm)`

创建 45° 平底倒角铣刀 CHAMFER_MILL 并回读尺寸。倒角刃轴向长度须小于刀具半径且不超过刃长。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_create_chamfer_milling(work, ref, tool, target, stock, hole, rpm, feed_mm_min, clearance_mm, tolerance_mm)`

限本桥空设置。目标为矩形板上的单个沿 −Z 的 90° 沉头通孔，stock 需引用同位置、同孔径的独立预钻毛坯实体。按沉头锥面生成 NX 孔口倒角刀路，校核刀心圆及进退刀。两实体均保留在工作件中。未验证机床或夹具，不输出 NC。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_create_drill_tool(work, ref, diameter_mm, flute_length_mm, length_mm, point_angle_deg)`

在毫米 CAM 设置创建 NX STD_DRILL，回读直径、总长、刃长、钻尖夹角和计算尖端长度。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_create_drilling(work, ref, tool, target, hole, rpm, feed_mm_min, clearance_mm, approach_mm, breakthrough_mm, tolerance_mm)`

本桥空设置和等径标准钻头。对矩形板上唯一沿 -Z 的通孔或本桥锥底盲孔生成 NX DRILLING。盲孔要求钻尖全角匹配、breakthrough_mm 为 0。按 NX 行程校核钻尖深度，回读盲孔底厚。须另查夹具及孔底净空，不输出 NC。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_create_pocket_milling(work, ref, tool, target, stock_top_mm, depth_mm, rpm, feed_mm_min, allowance_mm, tolerance_mm, clearance_mm)`

对本桥全新 mill_planar 设置的唯一实体建立自动包容块毛坯、上方安全平面与三轴型腔铣，生成 NX 刀路。仅限模板 MCS，未验碰撞，不输出 NC。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_query_toolpath(work, ref)`

回读本桥钻孔、孔口倒角铣、型腔铣、轮廓铣或面铣操作的 NX 状态、事件数、长度和 NX 原始时间。检查 CAD 指纹。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_check_remaining_stock(work, ref, threshold_mm)`

仅限本桥单工序设置。在临时事务中生成 NX 3D IPW，回读加工前后体积并撤回。按 threshold_mm 检查各三角面片中心到目标实体的距离。超限可能包含预留余量和未加工面，净体积差与采样均不能证明无欠切或过切。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_verify_toolpath(work, ref, fixtures?)`

运行 NX 过切和刀柄碰撞检查。库刀具复核原配刀柄。可选 fixtures 引用输出目录中另行加载的已保存公制夹具件及 SHA256，按模板坐标平移，单独筛查运动包围盒及轴线上落入夹具实体的采样点。未验证机床，零计数不能授权上机。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cae_solve(work, ref, material, nx, ny, force_z_n)`

仅限轴对齐矩形 XY 薄板。X 最小端全固定，最大端中点施加非零 Z 向集中力 N。按给定材料和 nx×ny 网格调用本机 Simcenter Nastran SOL 101，返回 F06 位移、应力、反力及报告。非原生 SIM 文件。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cae_solve_distributed(work, ref, material, nx, ny, load)`

X 最小端固定的轴对齐 XY 矩形薄板。输入有符号 Z 向均布压力 MPa 或加速度 mm/s²，合力绝对值 1e-5 至 1e7 N。调用本机 Nastran SOL 101，回读自由端中点位移、应力、反力和平衡误差。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cae_create_mesh(work, ref, size_mm, max_elements, undo_history)`

在仅加载一个已保存且未修改的轴对齐矩形块时，新建并重开 NX 原生 CTETRA(4) FEM。切换 FEM 会清空 NX 撤销历史，即使失败也无法恢复，需明确同意。size_mm 不超过最小边，超出 max_elements 则在保存前撤销。未施加载荷或求解。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cae_query_mesh_quality(work, ref)`

读取本会话已重开并校验的 FEM 网格质量快照，复核 CAD 代际和两份文件哈希。返回节点、单元、体积、连通性和边长比，不作强度判定。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cae_query_status(work, solution_id)`

复核当前工作件、模型代际和相关文件，读取本次 NX 会话的悬臂板或原生网格研究结果。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cae_solve_native(work, mesh_refs, fixed_face, load, material_name, relative_tolerance, undo_history)`

用原生 FEM 副本、SIM 和 NX 材料库求解 SOL 101。固定 Xmin，选 Xmax 顶点 Z 力、端面 Z 位移、Zmax 面有符号 Z 压力或整体 Z 重力。mesh_refs 为 1 至 5 级由粗至细的同体 CTETRA 网格。比较位移与峰值应力相对变化，输出 von Mises 屈服参考比。须单独加载源件，切换部件会清空撤销历史。点载荷可产生应力奇异，结果不能用于强度签发。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cae_solve_mesh(work, ref, fixed_face, material, load)`

原生四面体网格固定 X 最小端。任选 X 最大端顶点 Z 力、端面 Z 位移、Z 最大面的有符号均布 Z 压力 MPa（按三角面等效节点力）或整体 Z 加速度 mm/s²。正值朝 +Z。分布载荷合力绝对值 1e-5 至 1e7 N，位移取自由端节点平均。调用本机 SOL 101 回读 F06，未生成 SIM，需另查网格收敛。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_create_contour_milling(work, ref, tool, target, stock_top_mm, depth_mm, rpm, feed_mm_min, allowance_mm, tolerance_mm, clearance_mm, faces, stock_side_mm)`

对单一轴对齐矩形块四个竖直外壁，按面引用创建三轴等高轮廓刀路。输入每侧毛坯量，切深须等分高度为 1–128 层，按每层直线切削端点检查 XY 极值，返回层高。限本桥全新设置，未验证夹具和机床，不输出 NC。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `cam_create_face_milling(work, ref, tool, target, stock_top_mm, depth_mm, rpm, feed_mm_min, allowance_mm, tolerance_mm, clearance_mm, face)`

对单一轴对齐矩形块水平顶面建立 NX FLOOR_FACING，含顶面毛坯、安全平面和刀路。使用本桥新建空设置，按 face 引用选择顶面，未校验夹具和机床，不输出 NC。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `analyze_surface_gap(work, first, second, samples?, gap_mm)`

独立片体两条边界之间的双向最近距离，含端点，按输入阈值 mm 逐点审查。仅覆盖采样点。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `analyze_continuity(work, edge, samples?, gap_mm, angle_deg, curvature_per_mm)`

沿双面共边的完整参数域等距采样，点数含两个端点，默认 129。返回每点参数、间隙、切平面夹角和法曲率差，汇总最大值。G0/G1/G2 仅覆盖采样点，奇异导数会拒绝。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_mesh_surface(work, ref, primary, cross)`

从两组各 2–16 条有序相交样条特征创建 NX 网格曲面，回读片体。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `offset_surface(work, ref, target, offset_mm)`

对片体的全部面作有符号偏置，单位 mm，负值反向。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `replace_face(work, ref, target, replacement)`

用一个片体面替换实体上的一个面。要求两个当前面引用，回读实体健康和质量属性。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `extend_surface(work, ref, edge, distance_mm)`

沿片体的一条开放边作相切延伸，给定毫米距离。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `trim_surface(work, ref, target, boundary, keep_point, direction)`

沿单位向量 direction 投影样条修剪平面或弯曲片体。keep_point 选在保留区域的曲面上，单位 mm。回读面积变化和保留点距离，面积未减或距离超过 0.001 mm 时回滚。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_spline_curve(work, ref, poles, closed?)`

按 4–32 个不同极点建立三次样条，回读控制点和长度。closed=true 建立周期闭合样条，极点须按严格凸平面多边形排列，末尾不重复第一点。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `edit_spline_curve(work, ref, poles)`

编辑样条极点，保持点数与开闭类型。重新核对直接关联的三导轨扫掠和周期截面实体放样。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_lofted_body(work, ref, sections)`

创建 NX 关联放样实体。可用两条闭合周期样条，极点顺序对应，两组极点仅相差正比例缩放和整体平移，截面平面须分离。另支持两个或三个同向平行、完全约束的矩形草图，按法向严格排序，三截面由两段放样求和。复核体积和实体一致性。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_through_curves_surface(work, ref, sections)`

按 2–16 个有序样条特征引用创建多截面片体。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_swept_surface(work, ref, profile, guide, second_guide?, third_guide?)`

按开放样条截面和一至三条开放样条导轨创建扫掠片体。guide、second_guide 起点依次对应截面首尾。third_guide 需同时给出前两轨，起点在截面内部且三起点不共线。三轨逐条取 33 点核对片体偏差。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `sew_surfaces(work, ref, sheets, tolerance_mm)`

按顺序缝合相接片体，给出 2–16 个片体或对应特征引用和容差 mm。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `thicken_surface(work, ref, target, thickness_mm)`

对给定片体或对应特征单侧加厚，回读实体健康状态和质量。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `analyze_surface(work, ref, u?, v?)`

按面引用和归一化 UV 取点、法向、主曲率半径 mm、面积及边界。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `check_solid_validity(work, ref)`

按 body 引用检查体一致性和各面自交。一致性通过后用 NX 原生面间求交检查同一体并返回异常面引用。片体不计为有效实体。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `analyze_face_intersections(work, first, second, tolerance_mm?)`

只读遍历两个不同片体或实体之间的面组合，最多 4096 对。返回限差内的面引用、最近点和边界接触点，区分内部横穿、接触待复核及近距。每条边最多取一处接触，单对最多 64 处，命中超过 256 对拒绝。仅查表面，不判定实体包含，不创建交线。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `transform_component(work, ref, translation, axis?, angle_deg?)`

无约束实例绕装配原点按单位向量右手旋转 °，再平移 mm。ref 可用一级名、component_occurrence 引用或完整 occurrence_path。深层浮动实例使用顶层位置覆盖，回读位置与方向矩阵。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `replace_component(work, ref, filename)`

替换一级无约束活动组件，限定已保存毫米件，仅当前实例。后代受当前装配约束时拒绝。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `align_component_frames(work, ref, component_a, component_b, planes_a, planes_b)`

按 XYZ 顺序传入两组件的三张实例基准面，法向须为正交右手系。一次事务创建 ref_x、ref_y、ref_z 三个持久对齐约束并复核同向和间距。限一级组件。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `add_assembly_constraint(work, ref, component_a, entity_a, component_b, entity_b, kind, offset_mm, angle_deg, direction, reference_coordinate_system, fix_reference?)`

持久约束。component_a/b 可用一级名、component_occurrence 引用或完整 occurrence_path，与各自的实体引用配对。深层支持相向平面 distance、mate 和同向平面 align。fix_reference=true 先在当前装配持久固定 A 侧最近可动实例，再求解 B，返回固定约束 ref。深层浮动使用顶层位置覆盖，不改共享原型。一级另支持直边平行、基准面对齐或距离、基准轴同轴、圆柱面或 occurrence_hole 小径同轴。tangent 限轴对齐圆柱面与平面外切且 direction=opposite。仅 distance 给非零 offset_mm，仅 angle 给 angle_deg。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `suppress_assembly_constraint(work, ref, suppressed)`

按约束 ref 抑制或恢复本桥建立的装配约束，包括当前装配定位器持有的深层约束。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `delete_assembly_constraint(work, ref)`

用户明确选择后按唯一 ref 删除本桥创建的单条装配约束。深层约束与 reference_fix 分别删除，保留位置覆盖。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `solve_assembly(work)`

重新求解当前装配，核对约束状态、深层引用的平面间距和法向，冲突则回滚。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `analyze_degrees_of_freedom(work)`

回读一级活动组件的平移、转动自由度和原生求解结果。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `analyze_constraint_conflicts(work)`

只读当前装配定位器持有的约束及其冲突，包括深层位置覆盖上的约束，按 occurrence_paths 区分重复实例。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `check_clearance(work, first, second)`

查询单实体组件间隙 mm 和面干涉原始结果。使用一级组件名或 component_occurrence 叶实例引用或完整 occurrence_path。uf_interference 为 1 重叠、2 分离、3 接触。external_contact 额外要求轴向边界相接。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `create_bom(work)`

只读汇总原生装配树中活动叶实例，按原型路径计数，附 occurrence path。不会插入图纸表格。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `preview_workflow(work, steps)`

校验并保存 1–32 步计划及 NX 上下文。save_as 和 new_part 指定全新 .prt，set_work 仅切回本计划已保存的部件。截图、PDF 和 STEP 自动命名。每步独立提交，文件不随撤销删除。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `rebind_workflow(work, workflow_id)`

重开已保存的独立部件后，核对路径、文件 SHA256 和模型读数。可在另存、切回已存件及后续测量、采证或导出后绑定。只绑定上下文，另用 resume_workflow 继续。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `execute_workflow(work, workflow_id, max_steps?)`

执行已预览计划，可用 max_steps 在检查点暂停。 单步失败不撤销以前的成功步骤。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `resume_workflow(work, workflow_id, max_steps?)`

核对原请求 ID 和 NX 实时状态，恢复已暂停或中断的任务，禁止重发未知写入。 单步失败不撤销以前的成功步骤。 先用 nx_status 核对 work，失败按 error.hint 处理。

### `get_workflow_status(workflow_id)`

按 workflow_id 查看任务进度、检查点、原请求 ID、失败及回滚状态。

### `cancel_workflow(workflow_id)`

请求停止后续步骤并尝试取消在途请求，已完成的事务保留。

### `collect_workflow_evidence(workflow_id)`

核对检查点并读取当前模型证据、已保存的输入输出、实体引用与截图或 PDF 路径。
