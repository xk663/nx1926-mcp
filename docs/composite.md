# NX 1926 复合形位公差框

[真机用例](../tests/composite.py) · [标注工具说明](annotations.md)

运行真机用例后进入 NX 制图，打开样件的 `Composite` 图纸。右侧孔旁为三段位置度，上侧为两段面轮廓度，左侧为两段线轮廓度。每个框均为一个 `DraftingFcf` 对象，共用一个特征符号和一条引线。样件用于验收接口，公差、基准和尺寸由测试用例指定，图纸未按企业生产图审核。

![四孔板上的三个复合公差框](../examples/composite_A3.png)

## 调用步骤

1. 读取 `nx_status`，确认是预期的毫米工作件。在指定图框建立视图后调用 `update_drawing`。用 `list_drafting_symbols` 查看本页已有基准，按需用 `add_datum_symbol` 创建基准。
2. 调用 `get_dimension_candidates`，从目标视图选择 `edge`。位置度选择 `circleInView` 和 `fullCircle` 均为真的边。轮廓度可选投影直边或正视圆弧。以模型点、投影位置和半径区分投影重合的边。
3. 用 `add_composite_geometric_tolerance` 一次提交同一框的所有段。按设计要求从上到下给出 `segments`。普通单框仍用 `add_geometric_tolerance`。不要用多个单框、草图或文字拼接复合符号。
4. 更新视图，回读 `list_drafting_symbols`。在 `symbols` 中按 `ref` 找到目标，检查 `type=DraftingFcf`、`detail.style=CompositeFrame`、`detail.segments`、引线关联数、视图和模型拾取点。确认排布后另存并重开，再导出 PDF。

### 三段位置度示例

以下参数来自四孔板测试。调用时将 `work` 和 `edge` 替换成当前会话及视图返回的实际值。为同页新框分配唯一 `ref`，避免在成品上重复创建。

```json
{
  "work": "<nx_status.work>",
  "sheet": "Composite",
  "view": "top",
  "ref": "location",
  "characteristic": "position",
  "edge": "<candidate.key>",
  "fraction": 0.5,
  "position": [342, 168],
  "segments": [
    {"tolerance_mm": 0.30, "datums": ["A", "B", "C"]},
    {"tolerance_mm": 0.15, "datums": ["A", "B"]},
    {"tolerance_mm": 0.05, "datums": ["A"]}
  ]
}
```

图纸坐标从左下角起算，单位 mm。沿所选边的拾取比例 `fraction` 取 0.001–0.999，默认 0.5。圆边按 NX 曲线参数方向计算。视图或拓扑改变后要重新查询候选。

| characteristic | NX 原生特征 | 公差带 | 样件自上而下各段，单位 mm |
| --- | --- | --- | --- |
| position | Position | Diameter | ⌀0.30 A B C，⌀0.15 A B，⌀0.05 A |
| line_profile | ProfileOfALine | None，无直径前缀 | 0.18 A B，0.06 A |
| surface_profile | ProfileOfASurface | None，无直径前缀 | 0.20 A B C，0.08 无基准 |

### 本版参数约束

- 每框支持 2–128 段，提交后按 NX 实际外框检查图纸净区与标题栏。本版要求公差自上而下严格减小，每段为 0.0001–100 mm，最多 12 位小数。NX 显示时可能省略末尾零。
- 每段最多 3 个不同的单字母基准，必须在本页唯一存在。位置度第一段至少给一个基准。下段可省略基准、完整沿用上一段或从末尾删减。上一段为 A、B、C 时，下段可以是 A、B，不能跳过 B 写 A、C。省略 `datums` 表示该段不引用基准。
- 回读时 `detail.segments` 依次给出 NX 的 `tolerance_mm` 字符串、`zone` 和 `datums`。旧版顶层公差字段仍返回首段。NX 1926 单框对象可能保留额外的数据行，接口按原生 `SingleFrame` 样式只返回一段。
- 这些限制是当前工具的输入范围。公差和基准的材料条件可单独指定，见[四段、五段及 128 段样件](materials.md)。同一基准在下一段保留时必须沿用对应修饰符。未实现共同基准、自动分配整组孔的检验规则或已有复合框的原位编辑。设计人员仍需确认适用标准、标注对象与基准体系。

## 真机复验

在本项目专用图形 NX 会话中运行，当前工作件应为空或为项目输出目录中 nx 前缀的测试部件。

```powershell
.\.venv\Scripts\python.exe -X utf8 tests\composite.py
```

用例新建四孔板并验证 3 个原生复合框和 7 段数据。保存重开后，检查每段公差、区域、基准顺序和引线几何。将孔径从 16 改成 20 mm，检查右侧孔边的模型拾取点从 [148,40,16] 移到 [150,40,16]。另测整框撤销、重复引用、选错边、无效公差和错误基准的回滚行为。
