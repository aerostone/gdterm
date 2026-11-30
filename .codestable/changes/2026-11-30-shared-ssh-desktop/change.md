---
doc_type: change
kind: feature
slug: 2026-11-30-shared-ssh-desktop
status: accepted
mode: standard
summary: 保留 Win7 构建并增加同源核心和跨平台 SSH 验证端
tags: [ssh, desktop, cross-platform]
risk:
  level: high
  reasons: [跨模块, 安全确认共用, 新平台界面]
contract:
  include: [desktop/**, tools/cross-platform-smoke/**, tools/zmodem-smoke/**, tools/check-sec-gate.py, tools/check-i18n.py, src/Gdterm.Terminal/SshSessionFactory.cs, src/Gdterm.Terminal/TerminalSessionFactory.cs, src/Gdterm.Terminal/Gdterm.Terminal.csproj, src/Gdterm.UI/Services/DangerousCommandPrompt*, src/Gdterm.UI/Gdterm.UI.csproj, src/Gdterm.Core/L10n/L10n.cs, src/Gdterm.Tests/**, .github/workflows/ci.yml, .codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-11-30-shared-ssh-desktop/**, docs/CROSS-PLATFORM.md]
  exclude: []
  preexisting_changes: [.codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  baseline:
    git_head: 3fed47d445d9a8b9d63c3f037d51d73058c8dd84
    dirty_hashes:
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
  architecture_impact: update
  architecture_reason: 增加独立现代桌面构建；Windows 旧工程和共享源码路径继续有效。
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 第一阶段验证既有终端功能的新界面宿主，完整跨平台发布在 roadmap 后续项验收。
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Terminal/TerminalSession.cs, src/Gdterm.UI/Services/DangerousCommandPrompt.cs]
    impl: [desktop/Gdterm.Shared/Gdterm.Shared.csproj, src/Gdterm.Terminal/Rendering/Vt/VtTerminalEngine.cs]
    accept: [tools/zmodem-smoke/run.py]
  artifacts: []
  evidence_ledger: false
---
# 同源 SSH 桌面验证

## 目标与边界

授权来自用户“可以，请你继续，逻辑要确保一样”：实施上轮建议的首个 SSH 桌面里程碑，保留 Win7、Win10/11 现有 WinForms 构建。现代端与旧端共用实现和测试，不复制协议解析、认证、传输、安全规则。
本包不是全部页面迁移；KeePass/连接树/SFTP 页面、Unix 本地 PTY、RDP 与正式打包在 roadmap 中分别推进。Linux 真窗口/像素测试通过不代表 Wayland IME、Windows/macOS 人工验收通过。

## 行为增量

- ADDED：独立 Avalonia SSH 窗口，密码或私钥、主机指纹、终端输入/显示、当前 SSH 会话双向传输。
- ADDED：现代 .NET 编译同一份 src 源文件，复用已有核心断言；Linux 原生绘制和连接采集。
- MODIFIED：原 DangerousCommandPrompt 拆成相同的异步策略主体与 WinForms 弹窗适配，审计、豁免、拒绝逻辑一致；现代弹窗亦取同一 ConfirmCount。
- UNCHANGED：gdterm.sln/net462 和产品 SSH、VT、传输协议；未配置界面功能不得宣称已与旧端齐全。

## 设计与契约

现状：src/Gdterm.Terminal 同时编译纯逻辑与 WinForms/GDI；协议源码由 net8 测试宿主和 net10 桌面端同源链接。
变化：desktop/Gdterm.Shared 是源码投影构建，业务源码只存在于 src；原程序集保持归属。ZmodemSmoke 引用该产物，消除测试另一份临时源码清单的偏差。

宿主先 Configure 主机指纹 -> 输入凭据 -> SshSessionFactory -> 后台 Connect -> 原 OutputReceived -> VT -> 原生绘制。
输入仅使用统一规则；确认模态返回后再次检查会话身份、连接和忙状态。传输确认取消不写远端文件；关窗释放/断线恢复沿原生命周期。
绘制按模型 UTF-16 cell，包括 CJK filler 与 emoji 两单元；光标坐标来自 VT，禁止依据字符串测量重新推算。

结构评估：新增 desktop 三个职责（构建投影、视图、验证），旧 Windows 主窗不新增业务；公共确认主体保留原 UI Services 命名避免改旧调用方。后续提取公共应用服务时再统一程序集，不引入循环依赖。
可卸载：删除 desktop 与新增 CI 入口、恢复 smoke 工程引用；Windows 继续同一 gdterm.sln。新端为实验验证入口，不注册系统文件类型/不迁移用户数据。

## 执行计划

- [x] S1：共用工程和原测试同源验证，net462 编译回归。
- [x] S2：SSH 窗口、绘制、输入、同一安全确认和文件传输。
- [x] S3：Linux 原生绘制/SSH 连接与失败路径、完整三跳传输回归。
- [x] S4：国际化/安全门覆盖新目录，CI 三平台逻辑矩阵，文档与架构准确回写。

## 验证计划

保持原 Windows 测试。现代目标复用 VT/宽字符/真彩/反色/光标/剪贴板模式/配置/主机密钥/命令规则断言；新增确认策略失败与豁免测试。
Linux 三隔离 sshd 覆盖手动 A→B→C、文件哈希、取消、断线续传、tmux/screen。
原生窗口截图和 JSON 必须来自本次构建，像素/坐标判据非空且有失败退出码；合成事件与真实 OS 键鼠明确区分。无 Win7/macOS 运行时就保留未验证。

## 执行证据

环境：Linux ARM64，.NET SDK 10.0.404 与 8.0.404，Xvfb/Openbox；现代桌面最终目标 net10.0，
Shared 与 ZmodemSmoke 同时编译 net8.0/net10.0。选择 .NET 10 LTS 是因为本轮日期 .NET 8 已结束支持；
net8 目标只保留既有测试宿主兼容。经典工程继续 net462。

| 命令/对象 | 最终退出码 | 实际证据 |
| --- | --- | --- |
| `dotnet build desktop/Gdterm.Desktop/Gdterm.Desktop.csproj --no-restore -v:q` | 0 | net10 桌面及 Shared 构建成功；全量 Shared 编译有既存 CommandHistoryStore 未用字段警告，无错误 |
| `dotnet run --project tools/zmodem-smoke -f net8.0 --no-restore -- --contracts` | 0 | 355 条断言；VT/反色/宽字符/选区/粘贴/配置/主机密钥/命令策略/传输等 |
| `GDT_FRAMEWORK=net10.0 ... python3 tools/zmodem-smoke/run.py` | 0 | `/tmp/gdterm-cross-transfer-net10.log`；含同一批 355 条断言和 real sz CRC32/CRC16、三隔离 sshd、A→B→C、文件哈希、目录、续传、取消、源变化、tmux/screen 双向、sudo、进程回收与断线重新跳转续传 |
| `xvfb-run -a python3 tools/cross-platform-smoke/run.py --evidence-dir /tmp/gdterm-cross-net10-evidence` | 0 | `result.json`、终端截图、连接截图；拒绝密钥不认证/不落盘，私钥登录并保存指纹，实际执行 marker 命令，Critical 1/3 弹窗取消后未执行且恢复输入，退出 0 |
| 原生像素与 JSON 核验 | 0 | 当前构建 SHA256 与 JSON 一致；绿色参考格 171 像素、光标 171 像素且同列；truecolor 585、256 色 534 像素；临时 marker 清理 |
| 启动参数反向验证 | 0 | 未知参数、非法语言、缺 data-dir/语言值均退出 2 |
| `bash tools/csc-check.sh` | 0 | 经典 net462 API 编译 401 个源文件、13 工程清单 0 问题；5 条既存警告，未增加经典构建错误 |
| i18n / sec-gate / encoding / py_compile / diff-check / CI YAML | 0 | 新目录受门禁覆盖，420 个 C# 源文件安全结构检查；CI 三 OS 矩阵解析成功 |

完整传输运行通过环境变量指定本机 sz、screen 和 NuGet 镜像，未改变系统 sshd 配置或用户密钥文件。
首次原生自动化曾因焦点/首帧时序失败；测试现检查可见窗口及真实键盘焦点、等待参考像素，
按键取消在对话框 tunnel 事件中显式处理，最终完整命令退出 0。失败不会写成功 JSON。
Critical 不可被界面回调授予豁免的回归先失败（`/tmp/gdterm-cross-policy-red.log`），
随后由共享策略修复，两个运行时断言通过；WinForms 与现代端均使用该策略。

## 验收结果

首个 SSH 验证里程碑通过：业务源码没有复制，SSH/VT/传输/主机密钥/安全规则同源；
经典工程保持构建边界，新端通过真实 Linux 窗口和传输验证。
accept compliance converge 最终退出 0，无 contract 越界与遗留机器门禁失败。
Windows/macOS CI 配置已写入，本轮没有推送或远端 CI 运行证据，不能写成三 OS 已运行通过。

接口/行为：经典 Confirm 签名不变，现代端调用同一 ConfirmAsync；取消、Critical 不豁免、命中规则范围、
确认次数和审计保持共享。每次现代连接新建 gate，异步确认返回后重新检查会话身份。
源代码布局和现状已回写 ARCHITECTURE.md；需求愿景未变，无需新增需求；后续路线图仍保持 planned。

命中项：跨平台宿主、共享策略、同源构建与原生 UI 验证契约。
留痕位置：`.codestable/architecture/ARCHITECTURE.md` 的“2026-11-30 增量”和 `docs/CROSS-PLATFORM.md`。
不属于纯机械改动；不额外复制一份 compound 记录。

## 遗留事项

- 范围外：完整连接树/多标签、KeePass/锁定、SFTP 页面、本地 PTY、RDP、打包/签名/升级；后续 roadmap 承接。
- 未执行：Win7 VM、Win10/11/macOS 真机、Wayland、真实输入法、DPI/字体矩阵、opencode 全流程。
- 现代 UI 未接目录上传选择器、sudo/保存命令输出完整表单、Sixel/Kitty 图像；核心支持不能代替界面完成度。
- 终端输入行跟踪仍遵循经典 VT 的启发式检查，不能可靠重建所有 shell 历史/编辑/TUI 输入。危险闸门是误操作提醒，不是 shell 安全边界。
- 经典 Windows MSBuild、完整 UI 测试仍由现有 Windows CI 运行，本地 net462 编译不冒充真机验证。
