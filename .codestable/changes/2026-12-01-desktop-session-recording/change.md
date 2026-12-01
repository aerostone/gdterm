---
doc_type: change
kind: feature
slug: 2026-12-01-desktop-session-recording
status: accepted
mode: standard
summary: 两个桌面宿主共用会话录制、文本日志和本地输出回放规则
tags: [desktop, recording, logging, cross-platform]
risk: {level: high, reasons: [cross_module, persistence, sensitive_output, lifecycle]}
contract:
  include: [src/Gdterm.Core/Recording/**, src/Gdterm.Core/Gdterm.Core.csproj, src/Gdterm.Core/L10n/L10n.cs, src/Gdterm.Terminal/TerminalAutoLogger.cs, src/Gdterm.Terminal/TerminalCapture.cs, src/Gdterm.Terminal/Gdterm.Terminal.csproj, src/Gdterm.UI/Controls/TerminalControl*, src/Gdterm.UI/Services/SessionRecordingCoordinator.cs, src/Gdterm.UI/Forms/SessionRecordingsForm.cs, src/Gdterm.UI/Forms/MainForm.cs, src/Gdterm.UI/Forms/LogViewerForm.cs, src/Gdterm.UI/Services/ToolsDialogsLauncher.cs, src/Gdterm.Tests/**, desktop/Gdterm.Shared/Gdterm.Shared.csproj, desktop/Gdterm.Desktop/TerminalView.cs, desktop/Gdterm.Desktop/TerminalCanvas.cs, desktop/Gdterm.Desktop/Workspace/**, tools/zmodem-smoke/**, tools/cross-platform-smoke/**, tools/check-layer-boundaries.py, docs/CROSS-PLATFORM.md, .codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-01-desktop-session-recording/**]
  exclude: []
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  architecture_impact: update
  architecture_reason: 现代端新增输出录制中心，两宿主共用捕获和回放时间轴
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 迁移已有日志和会话录制能力，不改变平台目标
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Core/Recording/SessionRecording.cs, src/Gdterm.UI/Forms/SessionRecordingsForm.cs]
    impl: [src/Gdterm.UI/Controls/TerminalControl.Recording.cs, desktop/Gdterm.Desktop/TerminalView.cs]
    accept: [tools/cross-platform-smoke/run.py, docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: 8e618f5a368b4fd2cbce9ee3ca6c2e7419e1693b
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---

# 同源会话录制与日志

## 目标与边界

继续既有跨平台路线图 desktop-workspace：将经典端会话录制和日志迁入现代端，同时保留 Win7/net462 与现代 Avalonia/net10 各自界面。用户已授权按推荐值持续实施、验证及推送，无待决定选项。

## 0. 术语约定

- 会话录制：`.gtr` v1 带时间的输出/输入帧；回放只显示输出，不能发送到远端。与 MacroRecorder 输入宏及 MultiChannelRecorder 广播时间线不同。
- 文本日志：用户显式开启或连接配置 autoLog=true 后写入的可读 `.log`，不是可还原 TUI 的录制。
- 录制源：启录时固定的终端实例；切签不迁移，锁定/断开/关闭即收尾，不自动恢复。

## 行为增量

- ADDED：现代 SSH、本地 PTY、Telnet/串口共用终端视图提供明确开始/停止录制；录制中心具备列表过滤、导入导出、删除、播放/暂停/重播/变速/跳转及文本日志查看。
- MODIFIED：两宿主共用录制捕获和本地回放时间轴；避免同秒覆盖，文件写入失败有反馈，损坏帧计数可见，畸形/过大文件拒绝。
- MODIFIED：文本日志按实际换行拼接碎片并清除 ANSI；默认关闭，autoLog 配置和显式开关使用同一实现，锁定和断开收尾。

## 设计与契约

## 1. 决策与约束

沿用 Core/Recording 的 GTR1 格式与 VT 引擎，新增同归属的 SessionPlayback 时间轴和 TerminalCapture 捕获组合；不引依赖或独立副本。走桌面能力迁移默认档位，无偏离。

`.gtr` 保留输入帧兼容既有审计；开始前明确提示输入与输出可能含密码且本地明文保存。回放不接 ITerminalSession，VT SendToHost 不挂真实会话。默认不录；文本日志只有明确操作或既有 autoLog 配置开启，目录 data/logs/terminal；录制目录 data/recordings。文件名跨平台净化且唯一，录制文件存在时拒绝覆盖。锁定收尾后解锁不续录。

本切片不改格式版本、增加云同步/加密格式、录制 RDP 或广播时间线、发送回放输入、承诺未验证真机。网格沿用 v1 的起始网格；动态尺寸帧格式另批演进，不将其描述为像素录像。

## 2. 名词与编排

### 2.1 名词层

现状：SessionRecording/Writer 在 Core，经典控件持有 writer/timer；TerminalAutoLogger 按每个输出事件换行且文件可能覆盖，现代端没有这些挂接。经典 SessionRecordingsForm 自行累计定时器时间并筛输出帧。

变化：TerminalCapture 统一拥有 writer/自动日志、刷新和失败/停止清理；SessionPlayback 统一拥有进度、速度、输出筛选、seek 重建，接受宿主输出/重置回调而不依赖 UI。Core Load 保留坏帧跳过语义，但拒绝非法头、超限文件并跳过逆序帧。现代 UI 放 Workspace/Recording，经典适配调用同一业务。经典日志查看器同时枚举历史日志根和新的终端日志根，保留原文件而不做隐式迁移。

接口示例（来源：TerminalControl.StartSessionRecording 与 SessionRecordingsForm.PlaybackTick）：`TerminalCapture.StartRecording(directory, header) → 唯一路径/异常`；`SessionPlayback.Seek(ms)` 从头重建输出，`Advance(elapsedMs)` 按单调时间推进，只调用本地输出回调。

### 2.2 编排层

现状：用户启录 → 控件创建 writer → 输出/输入分别写帧 → 停止收尾；回放 timer 每50ms固定加50ms，堵塞时节奏漂移。

变化：确认 → 重验原终端可用 → 共享捕获创建唯一文件 → 成功输入/输出捕获 → 停止/锁定/断线/关闭统一收尾；录制中心读取 → 创建独立 VT 舞台 → 共享时间轴以 Stopwatch 实际耗时推进 → 输出帧展示，输入帧跳过。跳转先清引擎再从头喂输出，暂停不推进。

错误路径：读坏文件有错误且不能沿用旧文件误播；坏帧可恢复但显示跳过数；写失败停止并提示，不影响会话交互；导出覆盖由文件选择器确认，活跃录制禁止删除；异步选择后重验锁定及源实例。文件加载有体量/帧数/网格边界，阻止失控分配。

### 2.3 挂载点清单

- TerminalView 输出/成功输入/断线事件及宿主 SetLocked：现代捕获生命周期。
- WorkspaceWindow 工具栏与 Ctrl+Shift+Q：现代录制与日志中心；每个终端动作区的录制/日志按钮可发现。
- Gdterm.Shared.csproj 和经典非 SDK Compile 清单：同源实现进入两种构建。
- 经典 TerminalControl 和 SessionRecordingsForm：切换到共用捕获和时间轴。

### 2.4 推进策略

1. 格式与捕获边界：拒绝覆盖/非法文件，碎片日志往返通过。
2. 同源播放：输入帧不输出、暂停/变速/seek/尾时长断言通过。
3. 宿主适配：现代各终端捕获、经典共用流程及锁定/断线收尾通过。
4. 录制中心：真实键盘与文件选择器完成保存重开、本地回放、导入导出/删除及错误状态。
5. 集成：两运行时、经典编译、Linux原生all、三平台CI和文档回写。

### 2.5 结构健康度与微重构

##### 评估

- 文件级：SessionRecording 493行，格式与writer同归属；新增播放放独立文件。TerminalControl.Recording 149行只适配捕获；不往主窗体堆业务。
- 文件级：SessionRecordingsForm约640行已有独立列表/舞台，只替换重复调度；TerminalView约240行承担交互和渲染，捕获委派共享类。
- 目录级：Core/Recording目前1文件，新增同域播放；现代 Workspace 已分功能目录，本次建 Recording 子目录。
- compound 目录组织/命名/归属定向查询无命中。

##### 结论：不做

不安排无关重构；替换捕获/播放是本能力的同源规则迁移。

## 3. 验收契约

- scenario-01：默认 SSH 无录制/日志落盘；取消启录无文件；确认后真实输出/成功输入往返，文件唯一不覆盖；停止后有尾部且重开可加载。
- scenario-02：本地播放显示 ANSI/中文输出，输入中的危险内容不执行；暂停、继续、0.5–8x、重播和前后跳转遵守同源时间轴。
- scenario-03：现代文件管理过滤、导入/导出、删除取消/确认、坏文件拒绝、坏帧警告、日志查看有真实界面证据；窄窗按钮可达。
- scenario-04：切签源固定；锁定/断线/关闭收尾，无后续写入，解锁不自动续录；配置 autoLog 仅在开启时启用，显式停止有效，碎片输出不多空行。
- scenario-05：两运行时共享断言、经典独立编译、现代桌面构建、原生SSH/PT Y及完整all、对应提交CI通过。Win7、Wayland、macOS硬件边界单列。
- 范围守护：回放不引用远端会话或宏发送；没有新UI依赖进入共享业务，不默认录制，不宣称动态尺寸v1可完整重现。

## 4. 与项目级架构文档的关系

回写 TerminalCapture 与 SessionPlayback 的职责、明文/显式录制边界和宿主清理次序；跨平台说明列出现代入口、路径及实际验证平台。路线图仅更新本切片，保留 RDP/系统集成与真机发布验收未完成状态。

## 执行计划

- [x] S1：格式、唯一文件、文本日志分块与共享捕获（退出：边界断言通过）。
- [x] S2：同源输出时间轴（退出：暂停/变速/seek/输入隔离断言通过）。
- [x] S3：双宿主捕获和回放适配（退出：双构建与生命周期测试通过）。
- [x] S4：现代录制/日志中心与真实操作（退出：原生SSH及本地终端往返通过）。
- [x] S5：完整回归、发布、CI及事实回写（退出：本次产物证据完备）。

## 执行证据

- S1 RED：新增覆盖/头信息/逆序帧/流式日志测试，net10专项46 pass / 11 fail，`/tmp/gdterm-recording-red.log`。修正后57/0；捕获与播放契约接入后76/0，增加失败启动、Dispose及轮转隔离后81/0。测试与产品格式共同在两运行时编译执行。
- S2 RED：原生首轮输出暂停通过、重播未重建初始VT，补正列表Enter路由及快捷键状态；后续真实红/绿像素断言通过。记录 `/tmp/gdterm-recordings-native-04`。删除后空列表失焦已补恢复，过滤值由真实剪贴板核对。
- S3：现代桌面build退出0；经典csc-check退出0；独立14工程编译发现Core缺System.Xml引用后补齐并重跑退出0。两运行时全量各1330断言退出0（后续最终增补断言再跑）。
- S4：原生专项第4轮退出0，真实SSH ANSI/中文录制、文件重开/导入导出/删除、非法头拒绝、暂停/重播/seek像素、输入绝不执行、碎片日志预览导出、锁定/断线收尾、560×480窄窗已验证。扩展本地PTY、autoLog配置及表单save/cancel往返后继续最终验证；夹具使用utf-8-sig读取已有带BOM的连接库。
- 分层/security/i18n/encoding/UI静态门、tokens/feature-map与许可14条测试退出0。

- 最终专项net8/net10各82 pass / 0 fail、退出0（`/tmp/gdterm-recording-final3-*contracts.log`），原始输入字节不经过UTF-8往返。最终全量待远端同提交再核验。
- 原生第7轮通过完整扩展专项：本地PTY记录、autoLog启用与手动停止、终端设置实际保存/取消回读。第6轮末尾退出操作仍停留连接树焦点，夹具改为先切回会话并核验SSH退出副作用；第5轮夹具读取带BOM连接库改utf-8-sig，均未降低产品断言。
- 完整all第2轮通过渲染、工作区、SSH、凭据、路由、脚本、本地、设备、锁定、OTP/密码，最后新增速度UI测试发现组合框需展开后选项才实际变化；修正夹具为Alt+Down→End/Home→Enter，未改速度实现或放宽像素要求。首次all与专项同时运行时关闭窗口超时，已顺序重跑。
- 最终自包含linux-x64发布退出0、55组件/147文件许可及对应源码验证通过，`/tmp/gdterm-recording-publish-final2.log`。发布--no-restore因构建更改assets缺RID而失败后，显式镜像restore重跑通过。

- 原生最终专项第8轮退出0，新增录制源切签固定、取消导出、下拉0.5/8倍速实选后VT像素断言全部通过，`/tmp/gdterm-recordings-native-08/result.json`。完整all最终顺序重跑中，远端CI待提交后验证。

- 产品提交df2f07e已推送，GitHub Actions 46638207936、AppVeyor 55200683开始验证；不以宏切片的CI代替。本地完整all第3轮正在执行。
- 独立工作树`/tmp/gdterm-recording-accept-df2f07e`按该提交重新构建现代桌面并运行录制专项：两命令退出0、82/0断言，`/tmp/gdterm-recording-independent.log`。许可14项测试最终重跑退出0。

- 复核路径发现经典日志查看器仅枚举旧logs根；本批将自动终端日志收敛data/logs/terminal后，查看器必须同时接入新根。扩展同包适配范围为LogViewerForm/ToolsDialogsLauncher，并补实际窗口列表包含旧/新两根的Windows UI断言，避免新日志写入后无法从原入口找到。

- 完整原生all最终第3轮退出0，包含新增recordings与既有宏、密码、OTP、锁定、设备、本地PTY、脚本、恢复、路由、SFTP/SSH和renderer；证据同步native-validation.json。损坏帧可恢复提示和0.5/8x实际选项也有截图。

- df2f07e远端三平台共享构建/契约均通过（Linux net8/net10各1336条，其他平台按各自专属测试计数）；verify在经典MainForm录制冒烟失败，ssh-jump随后取消。旧夹具在刻意锁定的布局场景中直接ToggleRecording，未提供新敏感确认决策。改为独立已连接会话场景，仅通过internal测试入口注入确认决策，保留生产MessageBox与前后两次访问/连接检查；新增锁定、断线、取消无落盘、启停重开实际输出、确认期间锁定七项断言。现代真实确认对话框操作证据仍由原生专项覆盖；经典原生MessageBox点击未在该夹具中执行。
- 本次补丁经典14工程独立编译退出0（`/tmp/gdterm-recording-ci-fix-compile.log`）；i18n、encoding、UI lint与diff检查通过。补丁推送后以最终SHA重新核验全部CI，不以df2f07e失败批次收尾。

- 推送前追加检查发现ui-tree-check将根目录所有JSON视作布局树，录制工作流结果需放入workflows子目录。提交76d2a01仅修正证据路径，未改变产品行为；最终经典14工程再次编译退出0，日志`/tmp/gdterm-recording-final-classic-compile.log`。最终GitHub 46642345918和AppVeyor 55200856验证中。

- 最终76d2a01的GitHub 46642345918全部五项success；三平台两个运行时分别Linux 1336、Windows 1320、macOS 1334条断言，真实PTY、自包含发布与55组件/147许可及对应源码均通过。平台计数差异来自Linux串口PTY、Unix符号链接和权限等专属场景，按原始日志分别记账。
- 已下载并核验最终远端产物：原生suite=all、passed=true，session_recordings 15项行为为true/退出0及14张截图；Windows单测1815/0、UI冒烟10/0、录制工作流7项和双日志根列表断言通过、128张像素、6格×78页矩阵且字号/DPI各156/156点、主题各78/78页生效。结果同步ci-native-validation.json、ci-build-validation.json、ci-windows-validation.json；人工查看远端窄窗与文本日志、经典回放截图。AppVeyor仍待最终结果，不提前accepted。


## 验收结果

- accepted：提交`76d2a01`的GitHub Actions `46642345918`全部5项success；AppVeyor `55200856`（0.1.629）success。最终提交未借用先前失败/取消批次的结果，完整状态保存于`ci-validation.json`。
- 接口与行为：两宿主共用GTR1读写、捕获收尾和本地输出时间轴；录制默认关闭、明确敏感提示、文件唯一不覆盖。输入审计帧只保存而不回放到主机；锁定、自然断线和关闭收尾，解锁不续录。v1仍为起始网格，未宣称动态尺寸或像素录像。
- 构建与验证：经典14工程独立编译通过；三平台net8/net10共享断言分别为Linux 1336/1336、Windows 1320/1320、macOS 1334/1334，平台专属测试造成计数差异。实际PTY、三平台自包含发布、55组件/147许可及对应源码核验通过。独立df2f07e工作树重新构建与82条录制专项通过，最终补丁未改变现代/共享录制源码；最终SHA的完整CI再次验证它们。
- 界面与文件：本机专项及完整all、最终CI的原生all均通过；15项录制行为与14张远端截图已复核，包含实际文件选择器、导入导出取消/确认、坏文件、VT暂停/重播/seek/0.5–8x、切签固定、锁定/断线、本地PTY与autoLog保存/取消。Windows最终1815条单测/0失败、UI冒烟10/0、7项录制流程及双日志根列表通过；128张像素、6格×78页显示矩阵通过，字号/DPI各156/156点和两个主题各78/78页实际生效。详见`ci-native-validation.json`、`ci-windows-validation.json`、`ci-build-validation.json`及本机三个validation文件。
- 场景结论：scenario-01至scenario-05均pass；范围守护通过。架构回写共用捕获/回放职责、明文与发送边界；需求愿景未改变，baseline_mode=off无需入队。路线图仅将desktop-session-recording标done，整体desktop-workspace/platform-adapters仍in-progress、release-parity仍planned。
- 命中项：跨宿主业务、敏感输入/输出持久化、文件兼容和异步生命周期，为非平凡变更。
- 留痕位置：本Change Package与`.codestable/architecture/ARCHITECTURE.md`“同源会话录制与本地回放”；分块日志、唯一文件、确认后重验原会话和本地播放隔离是可复用约束。
- 纯机械，无留痕：不适用，已保留必要的架构和验证事实。

## 遗留事项

- 无本切片阻断项。Windows经典录制工作流只注入确认决策，未在该夹具中点击原生MessageBox；现代真实确认操作已由原生专项覆盖。
- GTR1仍为明文，保留起始网格；动态窗口尺寸帧、加密格式、RDP录制不在本切片范围。
- RDP、系统发布集成、现代Telnet/串口宏入口等后续迁移及Win7 VM、Windows实桌、Wayland、macOS硬件、物理串口验收仍未完成；CI和Linux X11不能替代目标真机。

- 最终验收门：accept --converge退出0；最终文档/证据编码检查与diff检查退出0。


| 设计场景 | 结果 | 可复核证据 |
| --- | --- | --- |
| scenario-01 默认关闭与录制往返 | pass | ci-native-validation.json：default_off_and_consent_cancel、real_ssh_ansi_utf8_recording、stop_finalizes_and_reopens；共享覆盖/唯一文件断言 |
| scenario-02 输出隔离与播放时间轴 | pass | 同文件local_vt_pixels_pause_restart_seek、recorded_input_never_executes、native_speed_half_and_eight；82条录制专项 |
| scenario-03 文件管理及窄窗 | pass | 同文件native_import_export_delete_roundtrip、export_cancel_no_write、invalid_header_rejected、text_log_chunks_ansi_preview_export、560×480截图 |
| scenario-04 生命周期及自动日志 | pass | 同文件record_source_fixed_across_tabs、lock_disconnect_finalize_no_resume、local_pty_capture、persisted_auto_log_and_explicit_stop、auto_log_setting_save_cancel_roundtrip；经典7项流程 |
| scenario-05 跨运行时与集成 | pass | ci-validation.json五项GitHub与AppVeyor成功；ci-build-validation.json、ci-windows-validation.json和本机独立编译/构建证据 |

- accept --archive退出0且ready=true；架构合并目标已在产品提交中更新。AppVeyor最终日志以Build success结束，便携包gdterm-portable.zip（22,990,428字节）上传完成。
