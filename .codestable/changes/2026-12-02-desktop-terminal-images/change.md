---
doc_type: change
kind: feature
slug: 2026-12-02-desktop-terminal-images
status: in-progress
mode: standard
summary: 现代 Avalonia 终端显示共享 VT 引擎解码的 Sixel 与 Kitty 图像
tags: [cross-platform, terminal, rendering]
risk:
  level: medium
  reasons: [远端图像数据进入桌面绘制, UI 线程调度与图像资源释放]
contract:
  include: [desktop/Gdterm.Desktop/TerminalCanvas.cs, desktop/Gdterm.Desktop/TerminalView.cs, desktop/Gdterm.Desktop/Workspace/Recording/RecordingsWindow.cs, desktop/Gdterm.Desktop/Program.cs, tools/cross-platform-smoke/run.py, tools/cross-platform-smoke/terminal_macros.py, docs/CROSS-PLATFORM.md, .codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-02-desktop-terminal-images/**]
  exclude: [src/Gdterm.Terminal/Rendering/Vt/**, src/Gdterm.UI/Controls/TerminalControl.cs, desktop/Gdterm.Shared/**]
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  architecture_impact: update
  architecture_reason: Avalonia 终端画布开始消费共享 VT 图像事件，补齐现代宿主的终端绘制职责
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 复用现有 Sixel/Kitty 解码能力，不改变产品支持目标与协议规则
  requirement_refs: []
  context_refs:
    design: [desktop/Gdterm.Desktop/TerminalCanvas.cs, src/Gdterm.Terminal/Rendering/CellGdiRenderer.cs]
    impl:
      - path: desktop/Gdterm.Desktop/TerminalCanvas.cs
        symbols: [TerminalCanvas.Render, TerminalCanvas.Dispose]
      - path: tools/cross-platform-smoke/run.py
        symbols: [capture_renderer]
    accept: [tools/cross-platform-smoke/run.py, .codestable/architecture/ARCHITECTURE.md]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: 01bcbd9215234d2233ed40c6bd1db57a5867d0bb
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---

# 现代终端图像绘制

## 目标与边界

现代 Avalonia 终端已经使用与 Win7/WinForms 相同的 `VtTerminalEngine`。共享预处理器会解码 Sixel 和 Kitty 图像并发送图像添加/删除事件；经典 `CellGdiRenderer` 已显示这些图像，现代 `TerminalCanvas` 目前只画文字、颜色、光标和选区。补齐现代画布的图像绘制，使跨平台用户在终端程序输出图像时能直接看到内容。

本 feature 只接入现有共享模型，不改协议解码、终端业务、WinForms 行为、连接配置或图像数据格式。iTerm 图像协议、视频/动画、图片复制导出和真机平台验收不在范围内。

## 0. 术语约定

- 图像：`VtTerminalEngine.ImageReceived` 发送的 `TerminalImage`，像素为 RGBA；PNG 格式保留压缩数据。
- 放置：图像在终端历史中的绝对行、列和像素偏移，以及可选的单元格宽高。
- 可视行：`Engine.ViewportTopRow` 到当前可视终端区域的相对行。

## 行为增量

- ADDED：现代终端显示共享引擎已解码的 Sixel 像素、Kitty RGB/RGBA 像素和 Kitty PNG 图像。
- MODIFIED：现代图像随终端滚动内容定位；按 `ImageDeleted` 清除指定 ID 或全部图像；重复图像/放置被替换，超过 24 个覆盖层或 64 MiB 解码像素缓存上限时释放并移除最旧项。
- MODIFIED：远端图像事件可从会话输出线程到达；Avalonia bitmap 的创建、列表变更、删除和释放在 UI 线程执行。无效尺寸、数据长度不符或解码失败时跳过图像并记录诊断，不阻断终端文字显示。

## 设计与契约

### 1. 决策与约束

`TerminalCanvas` 是现代 VT 快照的像素适配层，图像显示应留在该层。它订阅已有的 `ImageReceived`/`ImageDeleted`，使用线程安全的 `ViewportTopRow` 和 `TerminalImage.AbsoluteRow` 定位，不在 Avalonia 端复制 Sixel/Kitty 解析器，不增加 NuGet 依赖或新的共享 API。

普通 RGBA 图像用 Avalonia 可写位图承载；Kitty PNG 使用 Avalonia 已有 PNG 解码。保留 PNG alpha 与 RGBA alpha。绘制尺寸优先采用 `Columns`/`Rows` 换算为终端格尺寸，为零时采用图像像素尺寸；按终端裁剪区绘制。图像叠加次序沿用经典 renderer 的接收次序，并在文字/底色之上绘制。

资源表按经典 renderer 的 24 个覆盖层上限管理，并限制解码像素缓存最多 64 MiB，单张最大 4096×4096。相同非零 `(ImageId, PlacementId)` 更新时先释放旧位图；ID 删除和全部删除按现有删除事件语义执行。关闭终端视图时解除订阅并释放全部位图。关闭或移除单个标签页不影响其他会话图像。录制回放 seek 重建 VT 时先清空该画布图像，销毁播放舞台时释放画布。

### 2. 名词与编排

现状：会话输出 → 共享引擎解码/定位 → 图像事件无人订阅 → Avalonia 画布仅绘制 `SnapshotVisible()` 的文字。

变化：会话输出 → 共享引擎解码/定位 → 画布将图像事件投递到 UI dispatcher → 有界图像表管理位图 → `Render` 按绝对行和视口顶行绘制；删除事件释放命中的图像，视图关闭清理全部资源。

### 3. 结构健康度与微重构

##### 评估

- 文件级 — `desktop/Gdterm.Desktop/TerminalCanvas.cs`：当前 126 行，职责是 Avalonia 终端快照绘制；本次只补充其已有绘制职责，不引入跨域状态机。
- 文件级 — `src/Gdterm.Terminal/Rendering/CellGdiRenderer.cs`：约 1509 行且承担多项 WinForms 绘制职责。本次只引用其图像生命周期和尺寸行为作为兼容依据，不改该文件。
- 目录级 — `desktop/Gdterm.Desktop/`：现代 UI 页面按宿主职责分文件；本次无需新增源文件。
- 目录级 — `tools/cross-platform-smoke/`：按 UI 场景分模块；现有 renderer 冒烟函数直接扩展，不另造验证框架。
- convention 搜索 — `.codestable/compound` 中未找到相关目录/命名约定。

##### 结论：不做

### 4. 验收契约

- scenario-01：原生 UI 冒烟实际绘制 Kitty RGBA、Kitty PNG 与 Sixel 样例；截图中每种图像的目标色像素均超过阈值，现有文字、真彩、256 色、光标和 CJK 检查仍通过。
- scenario-02：视口滚动时同一图像相对于 `ViewportTopRow` 移动；Kitty 指定 ID 删除及删除全部都会从下一帧消失。
- scenario-03：相同图像/放置重复接收只保留最新项，覆盖层总数不超过 24；关闭画布释放所有位图且不再接收事件。
- scenario-04：Linux 桌面项目构建、跨平台共享契约、完整原生 `all` UI 冒烟通过；WinForms/net462 相关全量构建与测试通过。截图来自当前构建，不以静态检查代替绘制证据。
- 反向核对：共享 VT 项目没有新增 Avalonia/GDI 依赖或协议实现；WinForms 文件和 net462 项目不被修改。
- 未覆盖：Windows Avalonia、Wayland 和 macOS 实机绘制在 CI 后续真机矩阵验收，本 feature 不宣称其已实测。

### 5. 与项目级架构文档的关系

更新 `ARCHITECTURE.md` 中的现代终端画布职责，说明两种宿主都消费同一图像事件、但位图绘制分别由 GDI 和 Avalonia 承担；跨平台路线图新增已完成的现代终端图像绘制切片，RDP 和系统打包仍保持未完成状态。

## 执行计划

- [x] S1：现代终端图像事件、解码缓存、滚动定位、删除和资源释放（退出：代码审查确认边界与生命周期；图片格式输入经过可绘制位图转换）。
- [ ] S2：原生截图冒烟覆盖 Sixel/Kitty 颜色、滚动定位和删除；运行现代构建、共享契约、原生 `all` 与经典 Windows 回归（退出：当前提交证据齐全，架构和路线图回写完成）。

## 执行证据

- RED：在未实现画布图像前，扩展已有 `--ui-smoke` 窗口的原生像素测试。运行 `capture_renderer`，退出 1；RGBA/PNG/Sixel 三类目标像素均为 0，失败明确命中缺失的图像绘制，证据目录 `/tmp/gdterm-images-red`。
- GREEN：画布接入后原生专项退出 0，`/tmp/gdterm-images-green-02/result.json`：RGBA 1406、PNG 1444、Sixel 138、透明像素 1406；滚动两行移动 38px，回看恢复、同放置替换、ID/全部删除、坏 PNG 后恢复、后台线程输出、25张淘汰及30次重复放置均通过。复核截图含真实图像内容。
- 生命周期：`ClearImages` 推进事件代次，回放重建前清空；`TerminalView.Dispose` 和录制舞台清理释放画布。原生专项验证 reset 后旧事件不再显现、Dispose 后输出被忽略；完整原生 `all` 对最终场景继续验证。
- 现代 `dotnet build tools/desktop-contracts/DesktopContracts.csproj` 退出 0、0警告/0错误；共享 smoke 构建退出 0，net8现有3个警告保持不变。两套 `--contracts` 退出 0，各1365断言。`bash tools/csc-check.sh` 退出0，446源文件、14工程清单无错误。
- 分层反例门、编码、i18n、安全闸门、UI静态门、token、feature-map均退出0；许可回归14项通过。细节在 `local-validation.json`。
- 实现提交 `65cf51d` 已推送，GitHub 46699091153 与 AppVeyor 正在运行；验收保持 in-progress 至当前提交门完成。

- RED：扩展 `--ui-smoke` 的原生键盘夹具与截图判据后，现代构建退出 0；原生 renderer 退出 1，报 `rgba=0, png=0, sixel=0`，`/tmp/gdterm-images-red/terminal-images-formats.png`。证明判据能抓到原功能缺口。
- S1 GREEN：现代项目及 DesktopContracts 构建退出 0。原生 `/tmp/gdterm-images-green-02/result.json` 显示 RGBA 1406、PNG 1444、Sixel 138、半透明像素 1406；滚动两行移动38像素且回看复位；替换、按ID删除、全部删除、后台输出、坏PNG恢复、24项缓存淘汰、30次重复放置不挤掉其他项、回放清理和Dispose后忽略输出均通过。已直接审查当前生成的图像，不以像素数代替截图来源核实。
- S2本地：net8/net10 全量共享契约各1365条，退出0；`tools/csc-check.sh`退出0、446源文件和14工程清单通过，现有5项经典编译告警保持原样。分层门及反例通过、Python语法和`git diff --check`通过。完整原生all和对应提交CI待完成后补录。

- 回归失败及夹具修复：Linux CI首轮在图像替换场景窗口消失、ImageMagick找不到窗口，前三种图像和滚动/回看截图已存在且renderer日志无异常；把专用场景从F键改为普通键，增加场景/退出日志并使用明确十六进制XID。完整本地all首轮在串口宏缺少Enter失败，记录只有粘贴和控制字符；夹具固定睡眠未等待异步粘贴送达，改为等待实际设备收到粘贴后再发Enter，并等待Enter到达才切换窗口保存，生产宏行为不变。
