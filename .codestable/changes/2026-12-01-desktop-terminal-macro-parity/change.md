---
doc_type: change
kind: feature
slug: 2026-12-01-desktop-terminal-macro-parity
status: accepted
mode: standard
summary: SSH、本地PTY、Telnet和串口共用输入宏生命周期
tags: [cross-platform, terminal, macro]
risk:
  level: high
  reasons: [远端输入, 异步锁定和断开, 跨宿主共享规则]
contract:
  include: [src/Gdterm.Application/MacroWorkflow.cs, src/Gdterm.Application/TerminalMacroSession.cs, src/Gdterm.Application/Gdterm.Application.csproj, src/Gdterm.Tests/Terminal/MacroRecorderTests.cs, desktop/Gdterm.Desktop/TerminalView.cs, desktop/Gdterm.Desktop/Workspace/SshPane.cs, desktop/Gdterm.Desktop/Workspace/LocalPane.cs, desktop/Gdterm.Desktop/Workspace/Macros/MacroWindow.cs, desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs, tools/cross-platform-smoke/**, .github/workflows/ci.yml, docs/CROSS-PLATFORM.md, .codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-01-desktop-terminal-macro-parity/**]
  exclude: []
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  architecture_impact: update
  architecture_reason: 共享宏会话生命周期，现代公共终端接入四种会话
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 补齐既有终端宏跨平台迁移，不改变产品目标
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Application/MacroWorkflow.cs, desktop/Gdterm.Desktop/Workspace/Macros/MacroWindow.cs]
    impl: [desktop/Gdterm.Desktop/TerminalView.cs, src/Gdterm.Tests/Terminal/MacroRecorderTests.cs]
    accept: [tools/cross-platform-smoke/run.py, docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: d7d11a8a1736ad2df1641c6a9a89bcb771b41701
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---

# 四类终端共用宏

## 目标与边界

继续既有跨平台路线图desktop-workspace，补齐现代本地PTY、Telnet和串口宏入口。用户已授权按推荐方案持续实现、验证和推送，无需再次确认。Win7/net462和现代Avalonia/net10继续编译同一业务源码。本包只收束终端输入宏；RDP、图像显示和平台发布集成另行推进。

## 0. 术语约定

- 输入宏：MacroRecorder的v1输入步骤；会话输出录制仍由TerminalCapture负责。
- 宏会话：固定ITerminalSession的录制和回放生命周期，不跟随活动标签。
- 暂停访问：锁定、断线或关闭立即取消回放并清除未保存录制；解锁不恢复旧回放。

## 行为增量

- ADDED：现代宏管理可在SSH、本地PTY、Telnet、串口录制和回放；文件格式、确认和速度共用。
- MODIFIED：宏生命周期从SSH页面迁到公共终端适配和共享应用类；切签不改变源或目标，延迟中锁定/断线/关闭取消后续发送，重连不能复用旧宏。
- MODIFIED：宏回放成功发送的输入进入既有会话录制审计；失败发送不记成功输入。协议自动回复不进入用户输入宏，回放期间禁止手工输入交错。

## 设计与契约

## 1. 决策与约束

复用MacroRecorder、MacroWorkflow、ITerminalSession、TerminalView及现有宏窗口，不新增协议实现、配置格式或依赖。新增TerminalMacroSession归属Application，只管理固定会话的宏状态和取消，UI负责提示和焦点。走桌面迁移默认档位，无模型切换或代理下放。

显式开始并提示本机明文，回放整个快照先经既有CommandGate/InputSource.Macro；每次延迟及确认后重验会话、锁定、传输与取消。锁定后即使迅速解锁也不能恢复等待中的旧回放。回放期间协议回复保持可用，手工键盘、粘贴和报告鼠标不能与宏交错。自动协议回复只写会话输入审计，不当成用户宏步骤。

不改变经典宏界面的行为、不增加输出录像、宏加密、广播或RDP输入宏。移除公共终端宏挂接即可撤销现代新入口；v1文件仍可由经典端读取。

## 2. 名词与编排

### 2.1 名词层

现状：MacroWindow持有SshPane，后者拥有MacroRecorder和CancellationTokenSource；LocalPane/DevicePane共享TerminalView却没有宏入口。

变化：TerminalMacroSession固定ITerminalSession，接受确认、访问判定及成功发送回调，暴露StartRecording/StopRecording/ReplayAsync/Suspend/Resume/Dispose。TerminalView持有它，MacroWindow通过当前页的CaptureTerminal访问；源与目标固定为视图实例。MacroWorkflow保留旧重载，并增加成功发送回调重载。

接口示例（来源：SshPane.ReplayMacroAsync）：`TerminalMacroSession.ReplayAsync(macro, speed, cancellation) -> bool`；拒绝确认返回false，取消抛OperationCanceledException，失败发送抛原异常且不调用成功回调。

### 2.2 编排层

现状：管理窗口→SSH页面→整批确认→延迟逐步发送；锁定清理只在SSH页面。

变化：管理窗口→公共终端的宏会话→整批确认→重验固定会话→每步延迟/重验/发送→成功输入审计。锁定/断线/Dispose在同一宏会话取消令牌并清除录制；解锁只恢复新操作资格。回放的状态与数据仍由共享应用和终端实现拥有。

同一会话只允许录制或回放之一；启动第二个回放返回false。失败发送中止并显示原因。确认期间录制源变化不启动，保存前沿用既有源身份检查。成功回调不重新录宏，避免自我录制。

### 2.3 挂载点清单

- TerminalView成功发送、会话Disconnected和Dispose：公共输入宏挂接。
- LocalPane/SshPane.SetLocked及DevicePane断开释放：暂停访问生命周期。
- WorkspaceWindow.OpenMacros与MacroWindow：从活动页取公共终端，沿用原按钮和快捷键。
- Application经典Compile清单与现有Shared通配：同源生命周期进入net462/net8/net10。

### 2.4 推进策略

1. 共享宏会话与成功发送观察：确认/取消/失败/锁定快速解锁断言通过。
2. 现代公共终端接入并删除SSH重复状态：构建与既有SSH宏专项通过。
3. 本地PTY/Telnet/串口真实输入：录制保存重开、回放字节与取消、锁定、断线证据完整。
4. 完整回归和CI：双运行时、经典编译、原生all与远端同提交结果通过，文档事实回写。

### 2.5 结构健康度与微重构

##### 评估

- SshPane超过500行，宏为独立生命周期；本包删除其宏字段和方法，不往该文件增加业务。
- TerminalView约300行，已有成功发送与访问判定，新挂接委派共享TerminalMacroSession。
- MacroWindow约270行，仍只负责文件管理、对话框和焦点；替换目标类型，不复制协议分支。
- Application已有多个按流程命名的共享类，本包新增一个同域生命周期；不增加通用目录层或多文件摊平。compound目录组织/命名/归属定向查询无命中。

##### 结论：不做

不安排前置纯搬运；抽取宏状态是本包四类终端共享契约的一部分。

## 3. 验收契约

- scenario-01：四类真实终端从同一宏窗口开始录制，键盘/控制键/粘贴成功发送后记录，保存重开可回放，v1兼容。
- scenario-02：宏在开始时固定源/目标，切签不串；协议自动回复不进入用户宏，回放期间手工输入不交错。
- scenario-03：本地/设备危险宏拒绝零发送；延迟取消、锁定再解锁、断线/重连或关页后无后续输入且不恢复未保存录制。
- scenario-04：成功回放输入进入会话捕获，失败发送不调用成功观察；共享断言、经典编译、现代构建、原生专项/all和对应提交CI通过。
- 范围守护：共享Application不引用UI/绘图；不改v1文件、默认录制行为，不宣称物理串口或其他OS真机已验证。

## 4. 与项目级架构文档的关系

回写宏会话的固定实例、成功输入观察、暂停/恢复边界及现代四类终端挂接；更新跨平台说明和路线图切片状态。完整工作区、RDP、发布与真机状态继续按实际证据保留。

## 执行计划

- [x] S1：共享宏会话与成功发送回调（退出：生命周期边界断言通过）。
- [x] S2：公共终端与现代宏管理接入（退出：构建和既有SSH宏专项通过）。
- [x] S3：本地和设备原生宏场景（退出：真实PTY/TCP/串口PTY字节与取消证据通过）。
- [x] S4：完整回归、CI与事实回写（退出：对应提交构建/运行证据完整）。

## 执行证据

- S1 RED：共享生命周期测试首次编译失败，TerminalMacroSession尚不存在；`/tmp/gdterm-macro-parity-red.log`。实现后net10宏专项80 pass / 0 fail、退出0，`/tmp/gdterm-macro-parity-green.log`。
- S2首轮构建发现删除SSH宏字段时误移除工具窗口仍使用的TargetLabel；恢复该只读属性后重跑构建。

- 共享net8/net10宏专项各80/0；经典14工程独立编译通过，现代构建最终退出0。静态分层/security/i18n/encoding/UI/tokens/feature-map均通过。
- 原生terminal-macros第1轮发现夹具点击被置顶的owned宏窗口截获，截图显示录制0步；改为依照产品已有焦点激活主窗口，不再向被遮住坐标点击。第2轮本地PTY/TCP Telnet/串口PTY录制/回放、危险宏拒绝、回放中手工输入抑制、取消/锁定和Telnet断线重连均通过、退出0，`/tmp/gdterm-terminal-macros-02/result.json`。
- 第3轮扩展为实际已保存宏重开回放（不以生成宏替代）、本地回放GTR输入审计、真实CPR自动回复和未保存录制锁定清理；与既有SSH宏专项顺序一起执行中。

- 原生第3轮既有SSH宏在GTK选择器路径回读断言失败，保留失败截图和日志，未放宽成功条件；第4轮新增专项最终通过：实际录制文件重开回放、本地GTR输入审计、Telnet真实CPR回复及协议回复不入宏、三类终端未保存录制锁定清理均有证据，`/tmp/gdterm-terminal-macros-04/result.json`，退出0。完整all另用独立目录顺序重跑。
- 全量共享契约net8/net10均1365断言、退出0，分别`/tmp/gdterm-macro-parity-contracts-net8.log`和`net10.log`。许可回归14项通过。路线图校验发现既有platform-adapters的in-progress+feature:null不满足schema；补其已交付的首个本地PTY切片引用并注明整项未完成，无产品范围扩张。

- 最终专项第4轮过程退出0已收集；完整all正在运行，并追加跨Telnet→本地PTY标签切换仍固定录制源的真实操作断言。

- 完整all第1轮既有SSH宏与此前全部页面通过，新增串口取消场景失败。旧夹具仅给2.2秒延迟，却在其间执行多个真实窗口焦点切换，且未用远端副作用确认回放已经开始。加强夹具为立即发送可观测ready步骤、等待真实接收后再操作、6秒交互预算并记录实际取消耗时；仍等待完整延迟后严格断言零后续输入，失败保留接收原始字节。产品实现未变，专项重跑中。

- 加强后的第5轮专项退出0，三类终端实际取消耗时在6秒预算内，跨协议切签源固定通过，`/tmp/gdterm-terminal-macros-05/result.json`。
- fadd54c的GitHub 46658334659原生任务失败在GTR输入审计断言：夹具假设粘贴正文紧邻Enter，未考虑较新bash启用的bracketed-paste结束标记。改为逐步匹配实际已保存宏的完整输入帧（含控制和粘贴包装），且按顺序严格核对；失败前也保存GTR及宏文件。产品源码未改，最终提交CI将重跑全部。

- 最终0b4df7a的本地完整原生all第2轮退出0、passed=true；原SSH宏全部路径与新增本地PTY/TCP Telnet/串口PTY均通过，取消交互分别1.571/1.620/1.568秒，随后等待完整6秒预算仍无剩余输入。跨协议切签源固定、协议回复不入宏且回放期间可用、逐帧GTR成功输入审计通过。完整结果已归档native-validation.json，人工复核本地与串口宏窗口截图，按钮和文案可读。
- 最终0b4df7a三平台共享构建、两个运行时契约、真实PTY及自包含发布均通过；net8/net10各自计数为Linux 1365/1365、Windows 1349/1349、macOS 1363/1363。55组件/147许可文件及对应源码快照均核验通过，已归档ci-build-validation.json；平台差异来自各自专属用例，不假设计数相同。其余最终CI任务和AppVeyor仍待完整结果。
- 0b4df7a的AppVeyor 55201458成功；GitHub三平台及经典verify成功（1844/0单测、10/0 UI冒烟、128张像素和显示矩阵通过），Linux原生完整all也通过。ssh-jump整项在后续ZMODEM集成阶段触发既有15分钟任务上限，GitHub annotation明确为“The job has exceeded the maximum execution time of 15m0s”；不能将该取消批次当作全部通过。扩展本包最小契约至ci.yml，将此任务预算设为30分钟，保留全部场景和失败条件；重新推送后核验最终提交的全部CI。

- 本地补充真实ZMODEM/三跳全套：首次缺sz前置而未执行；显式使用此前解包的lrzsz实程序后，net10整套退出0。覆盖CRC16/32、已有sz与临时Python、tmux/screen、目录/命令输出、源变化/64位续传、取消清理/终端属性恢复和重新两次跳转续传，日志`/tmp/gdterm-macro-parity-zmodem-final2.log`；不是以桩替代真实发送器。

- 673828e的AppVeyor 55201612（0.1.632）success；GitHub Windows/Linux共享与经典verify成功，最终Windows制品重新下载核验1844/0、10/0 UI冒烟、7项录制流程、128张像素和6格×78页矩阵，证据ci-windows-validation.json。macOS ARM64任务因GitHub容量不足、未分配执行器而取消（annotation: The job was not acquired by Runner of type hosted even after multiple attempts；steps为空）；Linux集成仍运行，GitHub暂不允许在该run完成前重跑macOS，待其结束后针对同一SHA重试。

- 673828e的Linux集成任务142708642954最终success：原生all 12分03秒，随后工具、SSH跳板、SFTP、端口转发、多会话48/0和ZMODEM三跳4分14秒均成功、临时资源清理正常。完整任务包含本轮慢依赖安装共约26分45秒，30分钟预算使全部既有门执行完毕。macOS同SHA已提交job rerun（HTTP 201，attempt 2），等待执行器；不得借用0b4df7a的macOS通过结果替代最终SHA。

- 最终673828e的原生制品独立核验：suite=all、passed=true、各应用退出0，SSH旧宏与新增三类终端所有行为通过；本地、Telnet、串口实际保存宏均10步，控制键/粘贴/回车齐全且无CPR自动回复。独立逐帧核对最终GTR完整输入顺序与尾标记通过，ci-native-validation.json已归档；人工查看最终本地和串口宏截图。

## 验收结果

- accepted：scenario-01至scenario-04均pass；最终提交673828e的五项GitHub任务和AppVeyor均success。accept --converge退出0；standards.required_commands为空，适用构建、测试和静态门已通过，无本切片阻断缺口。
- 接口和行为：Application新增的TerminalMacroSession固定ITerminalSession，经典/现代直接编译同源MacroWorkflow，保留原公开重载和v1文件。发送成功后观察、失败不记成功输入、快速锁定再解锁不恢复旧确认均由共享断言验证。
- 结构：现代宏窗口只依赖公共TerminalView，不再依赖SshPane；SSH重复录制/取消状态已删除，工具窗口仍使用的TargetLabel保留。Application没有引入UI或绘图依赖，分层门通过。
- 本地构建和原生证据：经典14工程分别编译、现代构建和自包含发布通过；双运行时各1365条全量断言、80条宏专项通过。本机完整all和最终CI完整all均通过，真实文件、操作系统输入、远端副作用及控制字节已复核；不把机器生成的场景列表当作通过证据。
- Windows：最终673828e的1844/0单测、10/0 UI冒烟、7项录制流程、128张像素与6格×78页矩阵通过；字号/DPI各156/156点，OLED/Darker各78/78页生效。每个组合的combo.json为轴元数据，468页计数按targets.json声明页面逐一验证。
- CI最终门：提交673828e的GitHub 46666185754五项任务和AppVeyor 55201612（0.1.632）全部success；同SHA的macOS执行器容量取消在attempt 2重试后成功。未借用旧提交结果，最终状态保存ci-validation.json，三平台实际日志计数保存ci-build-validation.json。
- 回写：架构已记录固定宏会话、暂停/恢复和成功输入审计职责；需求愿景未改变，无需回写；baseline_mode=off无需入队。路线图仅更新本切片，不将整体跨平台迁移标为完成。
- 命中项：跨宿主业务、远端输入、异步取消、敏感输入持久化和CI完整验证，为非平凡变更。
- 留痕位置：本Change Package及`.codestable/architecture/ARCHITECTURE.md`“同源终端宏与宿主生命周期”；快照确认、会话固定、锁定取消不可复活和协议回复隔离可供后续复用。
- 纯机械，无留痕：不适用，已保留必要架构和证据。

| 设计场景 | 当前结果 | 可复核证据 |
| --- | --- | --- |
| scenario-01 四类真实终端录制和回放 | pass | native-validation.json、ci-native-validation.json：macro_workspace与terminal_macro_parity；实际v1文件各10步及真实接收/副作用 |
| scenario-02 源/目标固定与输入隔离 | pass | 同文件record_source_fixed_across_protocol_tabs、recording_source_fixed_across_tabs、replay_target_fixed_across_tabs、protocol_replies_excluded_from_macro_and_live_during_replay |
| scenario-03 危险拒绝、取消与会话生命周期 | pass | 同文件三类终端dangerous_macro_denied、cancel_and_lock_stop_delayed_input、lock_discards_unsaved_recording、disconnect_reconnect_does_not_retarget；共享快速解锁和Dispose断言 |
| scenario-04 成功输入审计与完整验证 | pass | 最终GTR逐步骤完整帧核验、失败发送观察断言、local-build-validation.json、ci-windows-validation.json、ci-build-validation.json与ci-validation.json全部通过 |

## 遗留事项

- 无本切片阻断项。最终673828e的macOS重试已成功，GitHub五项与AppVeyor均通过。
- 串口原生测试使用Unix PTY，不代表物理串口硬件或驱动验收。Win7 VM、Windows实桌、Wayland、macOS硬件及真实输入法仍未执行，本切片不宣称已验证。
- 整体迁移剩余RDP、现代Sixel/Kitty图像显示、系统发布集成与目标真机验收；本轮只完成四类终端输入宏，不将其描述为整个产品功能已齐全。
