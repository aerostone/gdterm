---
doc_type: change
kind: feature
slug: 2026-12-01-desktop-macro-workspace
status: accepted
mode: standard
summary: 将终端宏录制、文件管理和安全回放接入现代工作区并共用业务流程
tags: [desktop, workspace, macro, security, cross-platform]
risk: {level: high, reasons: [remote_commands, cross_module, lifecycle, persistence]}
contract:
  include: [src/Gdterm.Terminal/MacroRecorder.cs, src/Gdterm.Application/**, src/Gdterm.UI/Controls/MacroPanel.cs, src/Gdterm.UI/Controls/TerminalControl.cs, src/Gdterm.UI/Services/SidePanelFactory.cs, src/Gdterm.Core/L10n/L10n.cs, src/Gdterm.Tests/**, desktop/Gdterm.Shared/Gdterm.Shared.csproj, desktop/Gdterm.Desktop/TerminalView.cs, desktop/Gdterm.Desktop/Workspace/**, tools/cross-platform-smoke/**, tools/zmodem-smoke/Program.cs, tools/zmodem-smoke/ZmodemSmoke.csproj, tools/check-layer-boundaries.py, docs/CROSS-PLATFORM.md, .codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-01-desktop-macro-workspace/**]
  exclude: []
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  baseline:
    git_head: 3b2120043ccf843c1e6f2dd10f53617e9d279669
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
  architecture_impact: update
  architecture_reason: 现代宿主新增宏录制与管理入口，并把安全回放控制流收敛到共享应用服务
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 迁移既有宏能力，不改变其用户价值和平台边界
  requirement_refs: []
  context_refs:
    design: [desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs, desktop/Gdterm.Desktop/TerminalView.cs, src/Gdterm.UI/Controls/MacroPanel.cs]
    impl: [src/Gdterm.Terminal/MacroRecorder.cs, src/Gdterm.Application/LogonScriptWorkflow.cs]
    accept: [tools/cross-platform-smoke/run.py, docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
---

# 现代终端宏工作区

## 目标与边界

将经典端已经存在的终端宏能力迁入现代 Avalonia 工作区，保证录制、保存、重载、删除和安全回放在两宿主中使用同一业务模型与文件格式。宏属于当前终端工作区能力，日志/录制工作区中的终端输出录制仍留给后续切片。

## 0. 术语约定

- **宏**：按时间间隔保存的终端输入序列；不是终端输出录屏，也不是远端文件。
- **录制源**：开始录制时选中的已连接 SSH 终端；录制期间切换标签不改变源。
- **回放目标**：回放动作开始时选中的已连接 SSH 终端；允许与录制源不同。

## 行为增量

- ADDED：现代宏管理入口、明确启停的原始输入录制、保存重载、导入/导出、删除与变速/取消回放。
- MODIFIED：两宿主的回放使用同一 MacroWorkflow 和 InputSource.Macro 全文预检；锁定/断开阻止后续步骤。
- MODIFIED：v1 宏文件严格读取，方括号及控制序列可完整往返；损坏文件拒绝且不清空当前录制。

## 设计与契约

以下决策、名词与编排和验收场景组成同一功能契约。用户先前已授权按推荐值完成跨平台改造，无待确认选项；日志和终端输出录制作为后续独立切片。

## 1. 决策与约束

把经典端已有能力完整迁入现代 Avalonia 工作区，WinForms 与 Avalonia 使用同一个 `MacroRecorder` 和共享 `MacroWorkflow`。录制只在用户明确启动后采集成功发送到会话的输入，数据沿用 `<data-root>/macros/*.json` v1；不自动录制，也不改变旧文件格式。

回放先把宏中所有输入合并后以 `InputSource.Macro` 经过当前会话的共用危险命令判定。确认返回后以及每个延时/输入步骤前，都重新检查应用未锁定、原目标会话仍为当前可交互会话且连接有效。拒绝、取消、锁定、断开或目标失效均停止后续输入。录制源锁定到启动时的终端；回放目标在开始时快照，不能因切换标签而改投其他主机。

开始录制前提示用户：远端输入可能含密码，宏文件按现有格式本地明文保存。主密码锁定或终端断开时停止录制并清除未保存内容；不会自动保存或在解锁后恢复录制。文件的导入、导出、覆盖和删除由宿主界面适配，步骤、时间间隔、校验和回放行为由共享实现负责。

明确不做：录制屏幕输出、自动录制、加密宏文件格式迁移、远程/云同步、在锁定时继续回放、Telnet/串口宏入口。拒绝项可通过源码和平台行为验证。

## 2. 名词与编排

### 2.1 名词层

**现状**：`src/Gdterm.Terminal/MacroRecorder.cs` 实现输入步骤、时间间隔、v1 JSON 保存/加载和 `ITerminalSession` 回放；经典 `TerminalControl` 记录成功发送的原始输入，`MacroPanel` 提供录制、保存、加载、导入、导出、删除、变速回放。现代 `TerminalView` 目前只把提交的整行命令交给审计回调，不记录原始输入；现代 `WorkspaceWindow` 没有宏管理入口。经典面板在回放前做危险命令确认，但会话失效和锁定没有逐步骤的共享检查。

**变化**：宏数据和发送时序继续归 `MacroRecorder`；新增 `Gdterm.ApplicationServices.MacroWorkflow` 编排完整宏回放、`InputSource.Macro` 确认与逐步会话校验。现代输入视图在发送成功后调用录制回调，SshPane 对每个连接拥有自己的录制器。两宿主均调用该共享回放工作流；界面只管理文件选择、列表和用户确认。

接口示例（来源：`src/Gdterm.Application/LogonScriptWorkflow.cs` 的异步确认/会话校验约定）：

```csharp
Task<bool> ReplayAsync(MacroRecorder macro, ITerminalSession session,
    Func<string, InputSource, Task<bool>> confirm,
    Func<bool> canSend, double speed, CancellationToken cancellationToken);
```

正常完成返回 `true`；用户拒绝、会话不可用或中途失效返回/抛出可观察的取消结果，任何失效步骤之后不得再发送。非法速度或损坏宏作为错误拒绝，不部分执行。

### 2.2 编排层

```mermaid
sequenceDiagram
  participant UI as 宿主宏窗口
  participant Pane as 当前 SSH 终端
  participant Recorder as MacroRecorder
  participant Flow as MacroWorkflow
  participant Gate as CommandGate / DangerousCommandPrompt
  UI->>Pane: 明确开始录制
  loop 每次终端输入
    Pane->>Recorder: 仅在 Send 成功后记录原始输入
  end
  UI->>Pane: 停止并取得待保存宏
  UI->>Recorder: 保存/加载 v1 JSON
  UI->>Flow: 回放(宏, 目标会话, 确认回调, canSend)
  Flow->>Gate: 合并输入 + InputSource.Macro
  Gate-->>Flow: 确认/拒绝
  loop 每个步骤
    Flow->>Flow: 重新检查锁屏、会话身份及连接
    Flow->>Recorder: 按速度/延迟发送一步
  end
```

**现状**：经典控件旁录原始发送，面板直接管理文件和回放；现代端只有行级审计回调。当前回放工作流由经典面板自行串起预检与异步发送。

**变化**：两个宿主都保留各自控件和文件对话框，但回放控制顺序统一为“加载校验 → 目标快照 → 全文安全确认 → 确认后重验 → 每步延时与发送前重验”。输入只在底层发送成功后记录。中断时不再发送后续步骤，当前已发送内容不可回滚。

**流程级约束**：速度必须有限且大于零，负延迟或不支持步骤类型拒绝加载；回放取消 token 在延时中生效；会话切换/锁定/断开在下一次发送前终止；危险判定、审计和豁免仍使用原 `CommandGate` 及 `DangerousCommandPrompt`；文件损坏不执行；格式 v1 与旧端保持往返兼容。已发送到远端的输入不尝试撤销。

### 2.3 挂载点清单

- `WorkspaceWindow` 工具栏与 `Ctrl+Shift+M`：新增现代宏工作区入口。
- `Gdterm.Shared.csproj`：直接编译同一 `MacroRecorder` 和 `Gdterm.Application` 源码。
- 现代 `SshPane`/`TerminalView`：接入会话级录制与回放安全工作流。
- 经典 `MacroPanel`：切换到共享回放编排，保留现有面板、回收站和文件体验。

### 2.4 推进策略

1. 共享回放控制流和模型边界：先通过拒绝、取消、锁定和会话变化的契约测试。
2. 输入录制：现代终端成功发送的原始键盘/粘贴输入进入同源录制器，经典路径保持一致。
3. 现代宏工作区：录制、停止、保存、列表、导入、导出、删除和速度选择完成真实往返。
4. 宿主安全与生命周期：危险命令预检、切换/锁定/断开中止、窗口关闭清理。
5. 集成验收：两运行时断言、经典编译、现代原生界面往返、架构和路线图回写。

### 2.5 结构健康度与微重构

##### 评估

- 文件级 — `MacroRecorder.cs`（约 219 行）：单一宏状态/持久化/回放职责；修改范围控制在参数校验和安全回调。
- 文件级 — `TerminalView.cs`（约 198 行）和 `SshPane.cs`（约 490 行）：前者适配输入，后者持有终端会话；只增加成功输入回调和会话生命周期入口，不迁移其它职责。
- 文件级 — `MacroPanel.cs`（约 524 行）：已承担完整 WinForms 面板与列表操作；只替换回放编排调用，不做旁路拆分。
- 目录级 — `src/Gdterm.Application/`（现有少量应用服务文件）：增加独立宏 workflow 属于该模块职责。
- 目录级 — `desktop/Gdterm.Desktop/Workspace/`：已有按功能分组的子目录，新建 `Macros/` 而非继续摊平根目录。

##### 结论：不做

本次不引入行为不变的微重构。若宏文件解析需要局部校验，属于本能力的失败语义，不改变模块边界。

### 2.6 验收分层

共享业务断言验证每步拒绝发送；原生 X11 真实 UI 完成录制输入、保存、重新加载和播放到隔离 SSH 主机；Windows/Linux/macOS CI 跑共享源码构建，经典端保持原 WinForms/net462 工程。

## 3. 验收契约

- 键盘、控制键与粘贴在会话发送成功后被记录；发送失败、未连接或锁屏不增加宏步骤。
- 录制源由启动时标签固定；切换标签不会迁移录制；断开或锁定会停止并清除未保存录制。
- 保存、关闭后重开、导入、导出和覆盖都使用 v1 JSON；损坏文件显示错误且不能作为空宏回放。
- 速度正常值保持节奏；零、负值、NaN、Infinity 拒绝；取消和断连不会发送后续步骤。
- 危险命令全文以 `InputSource.Macro` 进入共用确认；拒绝/检测错误发送数为零。确认过程中锁定或目标会话更改时发送数仍为零。
- 回放期间锁定、断开或目标失活时，后续输入不再发送；切换到另一个标签不会把余下宏发送给另一个主机。
- 宏开始前 UI 明示输入可能包含密码且文件未加密；锁定窗口关闭后不得留下可操作的宏窗口。
- 现代端不得引入 WinForms 依赖、第二份宏模型、命令闸门旁路、录屏或自动录制入口。
- `MacroRecorder` v1 文件在经典端和现代端双向加载；共享目标构建、测试和经典工程清单检查通过；Linux 原生 UI/真实 SSH 回归有证据。Win7/macOS 真机仍按路线图单独标明未验证。

## 4. 与项目级架构文档的关系

把宏的共享名词和 `MacroWorkflow` 回放顺序回写到 `.codestable/architecture/ARCHITECTURE.md`，在 `docs/CROSS-PLATFORM.md` 标明两宿主的宏入口、数据路径、安全边界与当前验证平台。路线图 `desktop-workspace` 从“宏和日志等仍需迁移”更新为宏完成、日志仍待迁移；整体工作区仍为进行中。

## 执行计划

- [x] S1：共享宏文件校验、快照、安全回放和中止契约。
- [x] S2：现代终端输入捕获与会话级录制/锁定/断连生命周期。
- [x] S3：现代宏文件列表与录制、保存、导入、导出、删除、回放完整界面。
- [x] S4：经典端使用相同回放工作流，锁定清理和读取兼容。
- [x] S5：真实界面与 SSH 往返、两目标断言、经典编译、发布门和 CI。

## 执行证据

- 严格读取 RED：`dotnet run --project tools/zmodem-smoke -f net10.0 -- --macro-contracts` 实际断言 22 pass / 4 fail，日志 `/tmp/gdterm-macro-red.log`。非对象步骤、小数延迟、版本整型溢出和字符串代替数组均未正确拒绝；后续改用模块已采用的 DataContractJsonSerializer（标准库，无第三方依赖）。JSON语法/转义和保存仍复用 JsonText。
- 首次共享 net8/net10 与现代桌面构建均成功；经典 csproj 直接 dotnet build 缺 net462 targeting pack，后续使用仓库 csc-check 和逐项目编译工具验证，Windows CI 再运行原 MSBuild。

- 最终共享回归：`dotnet run --project tools/zmodem-smoke -f net8.0/net10.0 -- --contracts` 各 1254 条断言、退出 0；宏专项 51 条、退出 0。包含预检与执行快照一致、确认期间锁定/取消、延迟取消、断连/传输冲突、畸形文件拒绝及失败保存清理。
- `bash tools/csc-check.sh` 与 `python3 /tmp/gdterm-project-compile.py` 退出 0，14 个经典 net462 工程按独立引用图编译通过；实际 Windows MSBuild/运行由本轮 CI 再验。
- `check-layer-boundaries.py --self-test`、`check-sec-gate.py`、`check-i18n.py`、`check-encoding.py`、`ui-ux-lint.py`、`gen-tokens.py --check`、`feature-map.py --check --ascii` 全部退出 0；新增业务无 UI 依赖、无闸门旁路。
- Linux X11 原生宏专项 `--suite macros --evidence-dir /tmp/gdterm-macros-native-08` 退出 0：真实键盘/控制键/箭头/剪贴板、保存重开/远端回放、导入导出/覆盖取消及确认、坏文件拒绝、删除取消/确认、危险确认拒绝零发送、两标签录制源与回放目标固定、取消/锁定/自然断线阻止后续输入、锁定丢弃未保存录制。结果 `/tmp/gdterm-macros-native-08/result.json`；截图审查 760×560 与 520×420，按钮自动换行、名称可编辑、警告及状态可见。
- 原生验证发现并修复：空 ListBox 不可获得焦点导致快捷键无响应；断线宿主抢占敏感子窗口焦点；导入后原 v1 duration 丢尾部时长。测试夹具修正 shell 的 Ctrl+U 光标语义、粘贴异步完成等待及远端文件写入完成后再比较，未放宽产品安全断言。
- 发布首次遇 NuGet 直连 restore 挂起/子节点退出；改用已配置镜像后发布退出 0，55 组件/147 文件的许可及对应源码打包核验通过。日志 `/tmp/gdterm-macro-publish3.log`。完整原生 all 与本轮远端 CI 待补。

- 完整原生回归：`xvfb-run -a dbus-run-session -- python3 tools/cross-platform-smoke/run.py --suite all --evidence-dir /tmp/gdterm-macro-all3` 最终退出 0，renderer、连接/SSH、脚本、凭据/SFTP、路由/传输、恢复、本地PTY、设备、锁定、密码、OTP与宏工作区均通过；结果同步 `native-validation.json`。回归同时修正连接失败返回表单的焦点恢复，后台自然断线不再抢宏窗口焦点。
- 独立工作树 `/tmp/gdterm-macro-accept-daab353` 在提交 daab353 上重新构建现代桌面并运行宏专项：构建退出 0（仅4条既有警告），51 pass/0 fail；日志 `/tmp/gdterm-macro-independent.log`。
- 已推送 daab353；GitHub 46619983172 与 AppVeyor 55200089 正在验证，不以较早批次CI代替本次结果。


## 验收结果

- accepted：本次宏切片的接口、行为、原生界面、安全边界、文件互通和分层契约通过。提交 `daab353` 的 GitHub Actions `46619983172` 全部5项 success；AppVeyor `55200089`（0.1.626）success，未使用旧批次结果代替。
- 远端证据：三平台 net8/net10 契约、真实 PTY 和自包含发布通过；Windows 权威 MSBuild、单测、UI冒烟、L3像素与DPI/字号/主题矩阵、静态门通过；Linux原生完整all（含macro_workspace）及多跳SSH/SFTP/端口转发/多会话/ZMODEM通过。详见 `ci-validation.json`，本地最终完整原生证据 `native-validation.json`。
- 本地证据：两运行时各1254断言；经典14工程独立编译；实际自包含linux-x64发布与55组件/147许可文件及对应源码核验；独立daab353工作树构建和51条宏专项退出0。
- 架构与路线图回写：记录同源宏模型、快照安全编排、宿主生命周期；只将desktop-macro-workspace标done，desktop-workspace与platform-adapters继续in-progress，release-parity继续planned。
- 命中项：跨宿主业务、远端输入安全、持久化和异步生命周期，属于非平凡变更。
- 留痕位置：本Change Package及`.codestable/architecture/ARCHITECTURE.md`的“同源终端宏与宿主生命周期”；固定同一快照预检和执行的可复用约束。
- 纯机械，无留痕：不适用，已记录必要的架构与验证事实。

## 遗留事项

- 无本宏切片阻断项。宏保持v1明文格式，录制前显式提示；此处不宣称加密或可撤销已发送命令。
- 后续迁移：终端输出录制/日志工作区、RDP和系统发布集成。现代Telnet/串口宏入口不在本批范围。
- 仍未执行Win7 VM、Windows真实桌面长期使用、Linux Wayland、macOS硬件及物理串口验收；CI矩阵与Linux X11不替代这些目标真机验证。

- 已下载并复核本提交远端产物：`ssh-jump-evidence` 的原生 `result.json` 为 suite=all、passed=true，12项宏行为断言为true且退出0（同步`ci-native-validation.json`）；`ci-evidence` 的Windows单测、ui-tree、像素及矩阵报告成功。保留远端构建摘要，区分本地及CI证据。


| 场景 | 结果 | 直接证据 |
| --- | --- | --- |
| scenario-01 现代宏全流程 | pass | ci-native-validation.json 的 macro_workspace；本机与远端真实文件选择器及SSH副作用 |
| scenario-02 同源安全与中止 | pass | 两运行时1254断言、Windows1778/0；原生拒绝/切签/取消/锁定/断线 |
| scenario-03 v1严格读取及往返 | pass | 51条宏专项、坏文件拒绝/保留旧录制、原生导入导出/覆盖、控制序列与时长往返 |

Windows产物复核数：单测1778通过/0失败；ui-tree全过；像素128张全过；UI矩阵6格×78页全过，DPI/字号轴各156/156点生效，主题轴各78/78页生效。这些结论限本次CI镜像，不替代Win7或macOS硬件验收。
