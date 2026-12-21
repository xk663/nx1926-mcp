# NX 1926 多段复合框与材料条件

[真机验收脚本](../tests/material_frames.py)

运行真机验收脚本后，在 NX 制图里打开 `Material` 图纸。A3 样件包含上排四段 Ⓜ 和下排五段 Ⓛ 两个原生位置度复合框，基准 A 来自投影视图，B、C 为定位孔。试验用数值仅用于核对接口、联动和显示。图纸不作为加工或检验依据。

![原生材料条件样件](../examples/material_A3.png)

## 参数

在 `add_geometric_tolerance` 中直接指定下表字段。在 `add_composite_geometric_tolerance` 中为 `segments` 的每一段分别指定。旧调用可以省略这些字段。

| 字段 | 作用 | 示例 |
| --- | --- | --- |
| material_modifier | 公差值后的原生材料条件 | `"MMC"` |
| datums | 主、次、第三基准，按顺序填写 | `["A","B","C"]` |
| datum_modifiers | 每个基准字母后的原生修饰符，提供时与 datums 等长 | `["none","MMC","LMC"]` |

| 代码 | NX 枚举名 | NX 1926 本机显示 |
| --- | --- | --- |
| none 或省略 | None | 无符号 |
| MMC | MaximumMaterialCondition | Ⓜ |
| LMC | LeastMaterialCondition | Ⓛ |
| RFS | RegardlessOfFeatureSize | 显式 Ⓢ |

公差值和基准引用分别写入 NX 的 `FeatureControlFrameDataBuilder.MaterialModifier` 与 `DatumReferenceBuilder.MaterialCondition`。上表按 NX 接口命名。符号在基准引用处的含义应按项目适用的制图标准解释，可参考 [GD&T Basics 对公差框与基准修饰的说明](https://www.gdandtbasics.com/feature-control-frame/)。仅在明确需要圈 S 时指定 RFS，工具不会自动补上圈 S。

## 四段位置度示例

以 `nx_status` 返回的工作件和 `get_dimension_candidates` 返回的目标圆边替换占位符。需先在同一图纸定义 A、B、C，使用本页唯一的 ref。参见[图框设置](templates.md)和[基本复合框用法](composite.md)。

```json
{
  "work": "<nx_status.work>",
  "sheet": "Material",
  "view": "top",
  "ref": "upperFcf",
  "edge": "<candidate.key>",
  "fraction": 0.5,
  "position": [350, 178],
  "characteristic": "position",
  "segments": [
    {"tolerance_mm": 0.40, "material_modifier": "MMC", "datums": ["A","B","C"], "datum_modifiers": ["none","MMC","LMC"]},
    {"tolerance_mm": 0.25, "material_modifier": "MMC", "datums": ["A","B"], "datum_modifiers": ["none","MMC"]},
    {"tolerance_mm": 0.15, "material_modifier": "MMC", "datums": ["A"]},
    {"tolerance_mm": 0.08, "material_modifier": "MMC"}
  ]
}
```

## 支持范围与检查

- 复合位置度、线轮廓度、面轮廓度的输入范围为 2–128 段。128 是本版工具测试过的上限。每段公差从上到下严格递减，基准仅可按上一段的顺序从末尾删减。保留的基准必须保留相同的基准修饰符。
- 公差值后的修饰符适用于本工具能识别的正视完整圆轴线。复合框支持位置度，单框支持位置度、直线度、平行度、垂直度和倾斜度。此时使用直径公差带。轮廓度允许对合适的基准引用指定修饰符，公差值本身不加材料修饰。
- 基准修饰符限于单一完整圆边或直径尺寸关联的基准。可用 `add_datum_symbol` 选择 `circleInView=true` 且 `fullCircle=true` 的候选作为圆形尺寸要素基准。普通平面基准应保持 `none`。识别圆边无法替代对真实尺寸要素和检验要求的设计审核。
- 提交后重新读取一个原生 `DraftingFcf`，逐行核对类型、段数、公差带、公差数值、基准顺序和两类修饰符。使用 `list_drafting_symbols` 读取 `detail.segments` 和首段兼容字段。`detail.bounds` 是 NX 返回的框体边界，按图纸毫米给出左、下、右、上坐标。
- 新建时框体越出净区或覆盖标题表格会返回 `LAYOUT_CONFLICT` 并回滚。在本机样式下 128 段高 812.8 mm，验收采用 A0 图框。引线、标注间的交叉仍需结合导出图纸检查。
- 当前工具创建和回读制图对象，不自动计算奖励公差、实效边界或零件合格性。未覆盖槽宽等非圆形尺寸要素、复合基准及既有框的原位编辑。

## 复验

在独立测试用图形 NX 会话中运行。A0 压力用例需要本机安装目录下的中文 `A0-noviews-template.prt`。脚本复制到输出目录后使用，原件保留。

```powershell
.\.venv\Scripts\python.exe -X utf8 tests\material_frames.py
```

脚本生成的压力测试部件包含两个页面。在 `Material` 页查看孔径改变后的混合修饰符试验，四行依次使用 Ⓜ、Ⓛ、Ⓢ 和无符号。在 `Capacity` 页查看单个具有 128 段的 NX 原生复合框。每段位置度以 0.01 mm 递减。该页专用于接口容量验证。
