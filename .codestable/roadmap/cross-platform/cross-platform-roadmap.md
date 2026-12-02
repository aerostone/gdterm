---
doc_type: roadmap
slug: cross-platform
status: active
created: 2026-11-30
last_reviewed: 2026-12-02
tags: [desktop, compatibility, shared-core]
related_requirements: []
related_architecture: [ARCHITECTURE]
---
# 跨平台客户端：共享逻辑、分别适配界面

用户已同意先验证 SSH 桌面路线，要求 Win7、Win10/11 与其他 OS 的业务逻辑一致。
这里将“仅界面不同”解释为同一产品源码、数据格式与规则；PTY、剪贴板、字体/IME、RDP 嵌入需系统适配。
不将现代 .NET/Avalonia 强加给 Win7。Windows 继续 gdterm.sln / net462；新端独立位于 desktop/。

## 范围和验收

1. **shared-ssh-desktop**：已完成首个验证闭环；net10 桌面、net8/net10 共用核心断言、Linux 原生 SSH/像素与三跳传输通过。不是全部界面迁移。
2. **shared-application-boundaries**：共享凭据/锁定/登录脚本流程，工具执行与面板分离，Windows 凭据/输入适配隔离。本切片已完成，本地编译/共享契约/原生 SSH 回归通过。
3. **desktop-workspace**：连接树、配置导入/回读、KeePass、锁定、完整 SSH/SFTP 工作流。进行中；连接管理、多标签、凭据、锁屏与 SFTP 已接入并通过 Linux 原生回归，新旧密码库互读已通过 Windows CI；现代终端设置、脚本编辑、六工具与缓冲界面已通过完整原生回归及远端 CI。高级连接/完整传输表单和旧库恢复已通过本机回归与 e430f16 的全部五个 CI 任务；宏工作区通过daab353全部五项GitHub CI与AppVeyor验收，日志/输出录制切片通过76d2a01全部五项GitHub CI、AppVeyor及完整原生回归，整体迁移仍进行中。
4. **platform-adapters**：Unix PTY、系统集成、RDP 后端、安装/便携包。本地 PTY 已通过 dc50267 的三平台真实PTY和全部五项CI；三平台自包含包及Linux用户菜单已通过d6a4021的全部CI。RDP、签名/安装器/升级与剩余系统集成尚未完成，整项仍in-progress。
5. **release-parity**：Win7 VM、Win10/11、Linux X11/Wayland、macOS 硬件验收、支持范围与现代 .NET LTS 发布。尚未开始。

首项是研究路线中的最小闭环，不能用其完成替代整个产品支持状态。现代桌面当前为开发验证工程，不替换 Windows 成品。
现代桌面验证端使用受支持的 .NET 10 LTS；net8 仅为既有传输测试宿主保留共享目标。Win7 继续 net462。

## 模块与共享契约

- desktop/Gdterm.Shared 以 Compile Include 直接编译 src 中的 SSH、Transfer、VT、Core、安全和日志源码；禁止复制业务实现。
- 共享应用源码归 Gdterm.Application；六个经典工具面板与 Windows RDP/按键能力归 UI/Tools、UI/Platform。现代端接入共享凭据库、锁定和登录脚本流程，表单和调度由 Avalonia 提供。
- WinForms 与 Avalonia 的输入都使用 XtermKeys、TerminalProfile、TerminalPasteContent、CommandGate。
- SshSessionFactory.Create(TerminalEndpoint) -> TerminalSession；真正连接时传 ConnectionConfig/CredentialPayload。
- SshHostKeyGuard 必须由宿主 Configure(KnownHostsStore, IHostKeyPrompt)；无确认/拒绝必须失败。
- 危险命令共用 DangerousCommandPrompt.ConfirmAsync；宿主只提供 ask/showError，次数来自 GateDecision.ConfirmCount。
- 输出统一 VtTerminalEngine.Feed -> SnapshotVisible；界面只将模型单元映射到像素。
- 上传/下载沿 TerminalSession.PrepareFileTransfer -> LaunchCommand -> RunAsync -> FinishFileTransfer，不新增直连 C 的连接。
- 断线/取消仍由原 TerminalSession、SessionFileTransfer 所有；界面不得自行发布部分文件或跳过远端身份确认。
- 连接配置、主机密钥、凭据与日志格式保持兼容；平台的存储根路径另由宿主选择，不能复制明文密码。

## 变更日志

2026-11-30：按用户确认的渐进路线启动 shared-ssh-desktop。后续各项保持 planned，不提前宣称跨平台功能齐全。

2026-11-30：首项本地验收完成；355 条共享断言、net462 编译检查、Linux 原生窗口及完整多跳传输通过。
三 OS CI 矩阵已配置但未远端运行；Win7/macOS 真机和完整工作区按后续项验收。

2026-11-30：共享应用层切片完成；两运行时各 604 条断言、14 工程 net462 编译检查、Linux 真实 SSH 登录脚本与工作区回归通过。完整工作区和平台真机验收保持未完成。

2026-12-01：会话辅助工作流与 OSC shell 标记修复通过 8b63868 的全部五个 CI 任务；高级路由/完整传输及旧库恢复本地验证通过，后续平台适配与全部工作区保持未完成。

2026-12-01：平台适配按独立切片先接本地 PTY，不等待宏/日志全部迁移；业务规则继续共用。Gdterm.Platform 实现原 ITerminalSession，经典后端独立保留。

主密码修复包 `2026-12-01-master-password-transaction` 已通过121e09c五项CI：两宿主共享修改、附属秘密重包、中断恢复、AI密钥保留以及经典字体/DPI矩阵均验收；不将其完成等同于desktop-workspace全项完成。

2026-12-01：Telnet/串口设备批次已接入同源传输、完整串口持久化和现代新建/编辑/会话入口；真实 TCP/Unix PTY 和原生输入通过，补充表单保存、锁定与重开验证中。对应提交 CI 尚待验证，设备批次保持 in-progress；物理串口、RDP 和剩余工作区不在本次完成声明内。

2026-12-01：OTP与设备终端两切片通过b3798ac的全部五项GitHub CI和AppVeyor 55199193；独立完整原生all、两运行时各1203断言和实际Windows矩阵/像素门通过。shared-otp与desktop-device-terminals标记done；desktop-workspace、platform-adapters及release-parity不提前完成，物理串口/Win7及其他真机保留。

2026-12-01：宏工作区通过daab353的GitHub 46619983172与AppVeyor 55200089，两运行时各1254断言、完整原生all、Windows像素/矩阵及三平台发布通过。desktop-macro-workspace标done；日志/输出录制、RDP、系统集成与目标真机验收仍待后续。

2026-12-01：同源会话录制、文本日志和现代本地回放中心通过76d2a01的GitHub 46642345918与AppVeyor 55200856；三平台共享契约/真实PTY/自包含发布、Windows 1815条单测及显示矩阵、Linux完整原生all通过。desktop-session-recording标done；desktop-workspace、platform-adapters仍in-progress，release-parity仍planned，RDP/系统集成与目标真机继续单列。

2026-12-01：四类终端输入宏切片通过673828e的GitHub 46666185754全部五项与AppVeyor 55201612。公共TerminalView接共享TerminalMacroSession，移除SSH页专有宏生命周期；三平台net8/net10分别Linux 1365、Windows 1349、macOS 1363断言，经典1844/0及界面矩阵、本地和CI完整原生all、三跳传输与自包含发布均通过。desktop-terminal-macro-parity标done。platform-adapters的feature引用仅为已交付PTY切片，整项仍in-progress；RDP、现代图像显示、发布系统集成和目标真机验收继续单列。

2026-12-02：现代终端图像绘制通过b6b73b9的GitHub 46701676288全部五项与AppVeyor 55202925（0.1.634）。两宿主消费同一Sixel/Kitty事件，现代画布补齐RGBA/PNG、透明度、滚动/回看、替换/删除及位图生命周期。本地与Linux CI完整原生all均退出0；三平台net8/net10分别Linux 1365、Windows 1349、macOS 1363断言，经典1844/0、显示矩阵468份dump零失败、三跳和tmux/screen传输均通过。desktop-terminal-images标done；desktop-workspace和platform-adapters仍in-progress，release-parity仍planned。RDP、发布系统集成和Win7/现代Windows/Wayland/macOS目标真机验收尚未完成。

2026-12-02：三平台分发实现9d006d8、菜单兼容修复d6a4021通过GitHub 46774606283全部五项及AppVeyor 55205278（0.1.636）。Windows ZIP、Linux tar.gz、macOS app tar.gz均保留自包含运行时、许可及对应源码，实际解压后启动成功；Linux ARM64本机与x64 CI真实终端/gtk-launch菜单、默认密码库初始化、正常关闭及卸载保留数据通过。首轮Ubuntu26.04发现Exec两层转义缺失，经GLib2.64/2.80实际脚本回归修复；Windows10项/2项Unix跳过、Linux/macOS各12项分发契约，经典1844/0和468份矩阵、完整原生all及三跳传输均通过。desktop-distribution标done；platform-adapters和desktop-workspace仍in-progress，release-parity仍planned，RDP、签名/安装器/升级及目标真机验收继续单列。
