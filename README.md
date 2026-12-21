# NX 1926 MCP 辅助建模

在 Windows x64 上，MCP 宿主通过 Python 3.12 的 FastMCP 服务调用 Siemens NX 1926。服务使用 stdio 接收请求，经回环 TCP 交给 NX 进程内的 C# Bridge。NX Open 操作在 NX UI 线程执行。

[185 个工具](docs/tool_catalog.md) · [参数 Schema](docs/tools.json) · [真机验证与限制](docs/verified.md) · [建模组合拒绝矩阵](docs/unverified_matrix.md) · [工程图预览](examples)

## 安装与启动

1. 准备 NX 1926、CPython 3.12 x64 和兼容 .NET Framework 的 C# 编译器。设置 `NX1926_ROOT` 时只检查该目录，未设置时按 `UGII_BASE_DIR`、`UGII_ROOT_DIR` 和常见安装目录查找。可用 `NX_CSC` 指定编译器。重新部署前先保存工作件并正常退出已加载旧 DLL 的 NX。
2. 在项目根目录的 PowerShell 中安装并启动 NX。

   ```powershell
   .\scripts\install.ps1
   .\scripts\start-nx.ps1
   ```

   若本机会话的脚本执行策略阻止运行，可仅在当前进程执行 `Set-ExecutionPolicy -Scope Process Bypass`。安装脚本按 [requirements.lock](requirements.lock) 校验 wheel 哈希，准备 `.venv`、当前用户专用令牌及 `userdir\startup\NxCad.dll`。离线安装可传 `-Wheelhouse`。重复安装保留原有令牌，重新生成宿主配置样例。
3. 选择下表中的一个配置。Codex 用户将对应的 `[mcp_servers.nx1926]` 段合并到 `%USERPROFILE%\.codex\config.toml`，保留其他服务配置。安装脚本不会修改全局配置。待图形 NX 就绪后启动或重启宿主。
4. 调用 `nx_status` 核对 `release=1926`、`work`、当前部件及单位。默认地址为 `127.0.0.1:49527`。自定义端口时保持 `install.ps1 -Port`、`start-nx.ps1 -Port` 与宿主 `NX_BRIDGE_PORT` 一致。

| 配置样例 | 适用场景 |
|---|---|
| `build\codex.toml` | 默认 `full` 模式，直接列出 185 个工具 |
| `build\codex-compact.toml` | `compact` 模式，公开 `nx_status`、`request_status`、`cancel_request`、`nx_find`、`nx_call`。按名称查询参数后用 `nx_call` 调用 |
| `build\mcp.json` | 接受 `mcpServers` 配置的宿主。`install.ps1 -ToolMode compact` 可同时将此文件与 `codex.toml` 设为精简模式 |

## 能力与使用边界

- **建模与交换**　支持参数化零件、草图、实体与曲面、B-Rep 指纹比对和 STEP AP214 往返。STL、IGES、三维 DXF、制图 DXF 和 PDF 输出依赖本机 Translator 与许可。长度用 mm，角度用度。读图与尺寸推断由宿主负责，MCP 只接收结构化参数，缺少关键尺寸时先确认。
- **装配与工程图**　支持实例路径、约束、间隙与干涉、BOM、视图、原生关联尺寸、符号和引线检查。企业图框需按原件核对字体、字段与绘图区。用 `scripts\stage-template.ps1` 将模板副本放入 `nx_status.output`，照下表专题操作。公差、粗糙度和审批信息只采用明确给出的要求。
- **设计检查、CAM 与 CAE**　设计意图和孔加工检查按建议、风险、需人工确认分组。单工序刀路、刀柄与夹具筛查、矩形块原生 FEM/SIM 静力分析均有样件范围限制。建立 FEM 或原生研究前须确认清空撤销历史。结果不得直接用于上机、安全判定或工程签发。

| 工程图专题 | 预览 | NX 复验脚本 |
|---|---|---|
| [自定义图框和标题栏](docs/templates.md) | [A4 带孔板](examples/custom_A4_plate.png) | [templates.py](tests/templates.py) |
| [尺寸、公差、粗糙度及引线](docs/annotations.md) | [A3 标注板](examples/native_annotations_A3.png) | [annotations.py](tests/annotations.py) |
| [复合形位公差框](docs/composite.md) | [A3 复合框](examples/composite_A3.png) | [composite.py](tests/composite.py) |
| [材料条件](docs/materials.md) | [A3 多段框](examples/material_A3.png) | [material_frames.py](tests/material_frames.py) |

源码包附工程图预览。原生零件、交换文件和 PDF 可按用例在本机生成。自定义图框请使用自己的 NX 模板。

## 验证与维护

| 目的 | 在项目根目录执行 |
|---|---|
| 离线检查目录、C# 规则、历史证据、Python 协议与路径 | `.\scripts\verify.ps1` |
| 最短真机验收，建块、撤销、改孔、失败回滚、重开及 STEP 往返 | `.\.venv\Scripts\python.exe -B -X utf8 tests\acceptance.py` |
| 常规图形 NX 回归与性能测试 | `.\scripts\verify.ps1 -Real -Performance` |
| 原生 FEM/SIM 与库刀具专项，需许可和独立空会话 | `.\scripts\verify.ps1 -NativeStudy` |
| Codex 本地宿主发现与调用 | `.\.venv\Scripts\python.exe -B -X utf8 tests\codex_smoke.py` |

真机用例使用专用 NX 和新测试件，默认输出到 `%LOCALAPPDATA%\nx-ai-bridge\parts`。`-Real` 与 `-NativeStudy` 各需一个初始未加载任何部件的会话，建网会清空撤销历史。故障注入单独使用端口 `49528`，在一个窗口运行 `.\scripts\harness.ps1`，另一个窗口运行 `.\.venv\Scripts\python.exe -B -X utf8 tests\faults.py`。有 CAM 许可且要复验 IPW 时，在第二个窗口先设 `$env:NX_TEST_CAM='1'`。完成后移除本次 Harness 的 `build\test-49528.active` 以结束测试会话。

- 修改 [工具注册](mcp_server/server.py) 或 [时间预算](mcp_server/timeouts.json) 后，运行 `.\.venv\Scripts\python.exe -B scripts\catalog.py` 同步 `bridge/Operations.g.cs`、`docs/tool_catalog.md` 和 `docs/tools.json`。构建与离线检查会拒绝过期的生成文件。
- `bridge/` 存放 C# 源码，`build/` 存放编译输出与配置。只改 Python 服务时重启 MCP 即可。`artifacts/` 是 NX 启动工作目录和默认测试日志目录。历史证据见 [180 项基线](docs/evidence-20261219.zip) 和 [七阶段增量](docs/evidence-20261220.zip)。
- 连接失败时检查 NX、端口、当前用户的 `%APPDATA%\nx-ai-bridge\token` 和 `%LOCALAPPDATA%\nx-ai-bridge\bridge.log`。收到 `WORK_CHANGED` 后重新读取 `work`。收到 `PATH_DENIED` 或 `FILE_EXISTS` 时在 `nx_status.output` 选用新的简单文件名。**超时或丢失回执先用原请求 ID 查询 `request_status`，不要重发状态未知的写操作。**
