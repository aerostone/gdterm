---
doc_type: architecture
slug: architecture
scope: "gdterm 全系统架构总入口：模块划分、依赖方向、代码锚点与边界索引"
summary: "Windows 便携客户端与共用 SSH 核心的实验性跨平台桌面入口"
status: current
last_reviewed: 2026-11-30
tags: [architecture, overview]
depends_on: []
implements: []
---

# gdterm 架构总入口

> 状态：已回填（2026-11-30 共享应用层增量更新）
> 创建日期：2026-07-24  
> 回填日期：2026-07-25  
> 依据：`src/` 14 个 csproj（13 个生产项目 + `Gdterm.Tests`）、`Program.cs` 组合根、近期 audit 修复

## 1. 项目简介

gdterm 是 **Windows 绿色便携** 运维客户端，目标环境含 **Win7 / Server 2008**。  
技术栈：**.NET Framework 4.6.2 + WinForms**，单文件夹部署，常驻内存目标约 **30–80MB**（纯 SSH 多标签场景）。

核心能力：

- SSH 终端（懒连接、GDI 轻量渲染、危险命令闸、快捷栏/多通道）
- 跳板隧道（SSH.NET，手动 hop 链）
- RDP（AxMsRdpClient8 / ActiveX，CredWrite 注入 TERMSRV 凭据）
- 串口 / 本地 shell
- SFTP 浏览
- KeePass 密码库（主密码与库密码合一）
- 审计日志 / 崩溃落盘 / 闲时锁定
- 内置运维工具箱（证书、时间同步、仓库、端口/网络扫描）
- 扫描中心插件体系（2026-08 起）：manifest+脚本目录加载、RSA 签名信任链、SSH/WMI/本地三通道

**不做**：插件 DLL 热加载、第三方 JSON 库、高 GPU 依赖渲染。

## 2. 核心概念 / 术语表

| 术语 | 含义 |
|------|------|
| ConnectionConfig | 连接配置 POCO（主机/协议/隧道/Metadata），无明文密码字段 |
| CredentialPayload | 运行时凭据（用户名/密码/SSH 私钥字节+口令），来自 KeePass 解析 |
| CredentialRefId | 连接到 KeePass 条目的引用；1 凭据可服务多主机 |
| Folder credential inheritance | `folder-credentials.json` 沿 GroupPath 向上解析 |
| TunnelManager | 按 `connectionId` 管理跳板会话；同 Id 复用活跃隧道 |
| TunnelEndpoint | 本地转发后的 `127.0.0.1:port` 端点 |
| ITerminalSession | SSH / Serial / Local 统一会话面（Connect / SendInput / OutputReceived） |
| Lazy connect | 标签创建时才真正 Connect；非活动标签 Pause 渲染 |
| LightweightRenderer | GDI+ 终端渲染，300 行缓冲、16ms 节流、Pause 停表 |
| DangerousCommandDetector | 可配置黑/白名单；确认次数随危险等级 |
| Local line buffer | 有 detector 时键入先本地缓冲，Enter 确认后再整行下发 |
| data/ | 便携数据根：connections、kdbx、config、logs 同目录可拷走 |
| 组合根 | `Gdterm.UI/Program.cs`：创建目录、构造服务、装进 `UiDependencies` 注入 MainForm |
| CrashLog | `data/logs/crash.jsonl`，全局未处理异常落盘 |

## 3. 子系统 / 模块索引

依赖方向：**只允许向下**。`Gdterm.Core` 零依赖；`Gdterm.UI` 可引用全部库，**库不得引用 UI**。

```
                    ┌─────────────┐
                    │  Gdterm.UI  │  WinForms 壳 / 组合消费
                    └──────┬──────┘
       ┌───────────┬───────┼───────┬───────────┬──────────┐
       ▼           ▼       ▼       ▼           ▼          ▼
  Connections  Terminal  Tunnel  Sftp/Rdp   KeePass   Tools/AI
  Logging      Security    │       │          │
       │           │       │       │          │
       └───────────┴───────┴───────┴──────────┘
                           │
                     Gdterm.Core
```

| 项目 | 职责 | 主要对外表面 | 依赖 |
|------|------|--------------|------|
| **Gdterm.Core** | 纯数据模型与枚举 | `ConnectionConfig`, `CredentialPayload`, `ProtocolType`, `TerminalProfile`, `HighlightRule`, … | 无 |
| **Gdterm.Connections** | 连接/书签/模板/高亮/键位/登录脚本 持久化 | `IConnectionStore`, `IBookmarkStore`, `*Store` JSON 手写（转义统一走 `Core.JsonText`） | Core |
| **Gdterm.Tunnel** | SSH 跳板、本地/远程/SOCKS5 转发；SSH.NET `ConnectionInfo` 构建 | `TunnelManager`, `TunnelSession`, `PortForwardManager`, `SshConnectionInfoFactory`（唯一实现） | Core, SSH.NET |
| **Gdterm.Terminal** | 会话、渲染、多通道、健康、重连、宏 | `ITerminalSession`, `TerminalSessionFactory`, `MultiChannelManager`, `AutoReconnectWatchdog`, `LightweightRenderer` | Core, Tunnel（`SshConnectionInfoFactory` 在 Tunnel） |
| **Gdterm.Sftp** | SFTP 传输与增强 | `ISftpService`, `SftpServiceFactory`, `SftpEnhancements` | Core, Tunnel |
| **Gdterm.Rdp** | RDP ActiveX 封装 | `IRdpClient`, `RdpClient`, `RdpOptions` | Core, Tunnel |
| **Gdterm.KeePass** | .kdbx、健康分析（系统凭据操作已移入 UI/Platform） | `IKeePassService`, `PasswordStrengthValidator` | Core, KeePassLib |
| **Gdterm.Logging** | 审计 JSONL、命令历史、脱敏 | `IAuditLogger`, `AuditLogger`, `CommandHistoryStore` | Core |
| **Gdterm.Security** | 主密码、闲锁、危险命令、密文扫描；OTP 领域（生成 + 条目存储） | `ISecurityManager`, `DangerousCommandDetector`, `SecretScanner`, `Otp/*`（含 `IOtpStore`/`OtpStoreJson`） | Core |
| **Gdterm.AI** | OpenAI 兼容对话/流式/多模型 | `IAiAssistantService`, `AiModelStore` | Core, Terminal |
| **Gdterm.Tools** | 内置运维工具模块 | `IToolModule`, `IRemoteToolModule`, `ISshRemoteSession`, `ToolRegistry`, 6 个 Modules | Core（远程面经 `ISshRemoteSession`，不再直接暴露给 UI） |
| **Gdterm.Application** | 凭据解析/构造、锁定副作用、主密码事务与恢复、登录脚本编排、Auto-Type 序列 | `CredentialResolver`, `SessionLockWorkflow`, `MasterPasswordChange`, `LogonScriptWorkflow`, `IRdpCredentialStore`, `AutoTypeSequence` | Core, Connections, KeePass 契约, Logging, Terminal 会话契约/引擎 |
| **Gdterm.UI** | 壳、菜单、标签、对话框、诊断 | `Program`, `MainForm`, `TabContainerControl`, `TerminalControl`, `Services/*`, panels/forms | 全部库 |

### 3.1 组合根（`Program.cs`）

启动顺序（简化）：

1. 创建 `data/`、`data/config/`、`data/logs/`…
2. `CrashLog.Initialize` + 全局异常钩子
3. 主密码首次向导 / `SecurityManager`
4. `new` 各 Store / Manager / Detector / `ToolRegistry.Register(...)`
5. `MainForm(new UiDependencies{ ... })` 一次性注入（`Services/UiDependencies.cs`；MainForm 只收这一个对象，
   TabContainer 收 `TabDependencies` 子集——2026-11-11 架构审计 F4）
6. `FormClosed` / `ProcessExit`：存配置、Dispose watchdog/scanner、清理 RDP 凭据

**约定**：新服务优先在 `Program` 构造并注入；加一个服务 = 在 `UiDependencies` 加一个属性 + Program.cs 一行，
**不要**给 MainForm/TabContainer 追加位置参数，也**不要**用 `SetXxx` 事后补注（那是 F4 之前的两种形态并存问题）。
长生命周期服务由应用持有：`SidePanelFactory` 创建一个 `PortForwardWorkspace`，持有 `PortForwardRuleStore` 和 `PortForwardManager`；面板只订阅。规则原子保存到 `data/config/port-forwards.json`，重启不自动启动。应用关闭时先撤销转发，再关闭 SSH 标签。

### 3.2 会话与标签生命周期

```
ConnectionTree 双击
    → TabContainerControl.OpenConnection
        → ProtocolTabOpener.CreateForConnection
            → CredentialResolver（RefId → 文件夹继承 → smart match）
            → CreateSsh / CreateRdp / CreateSerial（返回 OpenedTab）
        → 挂入 TabControl + _sessions[TabSessionState]
            → 懒连接：选中标签 ResumeRendering / PendingConnect
            → OnTerminalConnected → TabSessionLifecycle.WireHealthAndReconnect + TryRunLogonScript
    → CloseTab
        → Unwatch + HealthMonitor.Dispose
        → TabSessionLifecycle.CloseTunnelIfLastUser(connectionId)
        → RDP：CleanupRdpCredential + RdpClient.Dispose
        → SessionClosed → MultiChannelManager.Unregister
```

### 3.2.1 UI Services 层（`Gdterm.UI/Services`）

| 类型 | 职责 |
|------|------|
| `ProtocolTabOpener` | 按协议建造 `TabPage` + `TabSessionState`（SSH/RDP/Serial/Local/SFTP/分屏终端） |
| `TabSessionLifecycle` | 登录脚本 UI 预审适配、健康监控/Watch、隧道最后用户关闭、Close 审计 |
| `TabSessionState` / `OpenedTab` | 标签会话状态模型 |
| `TabCloseService` | 关签编排 / 隧道最后用户 / RDP 清理 |
| `TabReconnectService` | 重连后凭据回填 + 懒连接就绪轮询 |
| `TabSplitService` | 水平/垂直分屏 |
| `TabChromePainter` | 标签绘制与关闭按钮命中 |
| `TabSelectionCoordinator` | 选中切换：渲染暂停/恢复、RDP 懒连 |
| `TabActiveSessionQuery` | 活动标签/SSH 宿主查询 |
| `SidePanelFactory` | 侧栏/终端工具面板创建 + 多通道同步/广播闸 |
| `SidePanelHost` | 右侧工具宿主 Show/Hide |
| `SessionStateCoordinator` | `session-state.json` 中打开标签、活动标签、视图模式和连接树宽度的保存/恢复 |
| `SessionRecordingCoordinator` | 活动终端录制启停、录制中心打开、终端缓冲导出 |
| `WelcomePanelCoordinator` | 欢迎页构建、动作路由、按标签数切换空态可见性 |
| `MainWindowLifecycleCoordinator` | 托盘/退出确认、`appearance.ini` 窗口几何和侧栏宽度恢复/保存 |
| `MainFormMenuBuilder` | 菜单树构建（回调由 MainForm 提供） |
| `MainFormCommandRouter` | Ctrl+R/W/F/P、Esc 快捷键路由 |
| `ViewModeController` | Standard/Focus/Compact 与连接树显隐 |
| `ToolsDialogsLauncher` | KeePass/AI/密码健康等对话框 |
| `GlobalHotkeyController` | Ctrl+` 全局显隐 |
| `ActiveSessionBridge` | 活动会话 → Toolbox 绑定；按规则 ConnectionId 查询当前 SSH 转发宿主 |
| `AiCommandGateBinder` | AI Run-this → 危险命令确认 |
| `ConnectionOpenCoordinator` | 双击打开/新建连接/SFTP + 最近记录 |
| `LockStateCoordinator` | 锁屏 UI/线程适配，共用 SessionLockWorkflow；解锁成功才开放遮罩/会话 |
| `AppShutdownCoordinator` | 窗体关闭有序释放 |
| `MasterPasswordPrompt` | 敏感操作主密码再验证 |
| `ConnectionImportExportUi` | 连接导入/导出文件对话框与 merge |

**约定**：新业务逻辑优先进 Services。`MainForm` 主要承担依赖组合、布局创建、事件接线和菜单命令路由；录制/缓冲导出、欢迎页路由、托盘与窗口几何由独立 coordinator 管理。`TabContainerControl` 负责标签/会话交互和 Tab chrome，并将关闭、重连、分屏、选中切换等流程委托给 Services。早期按固定行数描述职责的记录已过期。

终端选区本地保存（2026-11-29）：`TerminalControl` 右键“保存选中文本到本机”先快照 `GetSelection()`，再通过原生保存对话框调用 `TerminalBufferExport.SaveToFile` 写 UTF-8。只需选区，不要求连接存活；支持交互 SSH 多次跳转后可见输出。内容是渲染后的选中文字，不含额外导出头，不保证等同远端原文件；整体历史导出仍归 `SessionRecordingCoordinator`。该操作不调用远程命令、SFTP 或剪贴板。`CellGdiRenderer.Clear` 同步清除选区状态，防止清屏后残留空白选区。

### 3.3 凭据与安全边界

- **落盘**：密码只进 `gdterm.kdbx`；`connections.json` 仅 `CredentialRefId` / 元数据
- **内存**：解锁后 `SecurityManager` 持有主密码字符串（供 KeePass Unlock）
- **SSH**：`SshConnectionInfoFactory` 优先 `PrivateKeyConnectionInfo`，否则密码
- **RDP**：ActiveX `ClearTextPassword` + 可选 `CredWrite(TERMSRV/host)`（**禁止** cmdkey 命令行带 `/pass:`）
- **危险命令**：所有经 `TerminalControl.SendInput` / 多通道 / 批量 的入口应过 detector；键入路径本地行缓冲

### 3.4 数据布局（便携）

```
<app>/
  Gdterm.UI.exe
  data/
    connections.json
    gdterm.kdbx
    master-password.json          # hash+salt，非明文
    folder-credentials.json
    session-state.json
    quick-commands.json
    config/
      dangerous-commands.json
      keybindings.json
      highlights.json
      tools/*.json
      ai-models.json
    logs/
      audit-*.jsonl
      crash.jsonl
      commands/
      terminal/
```

## 4. 关键架构决定

### 2026-11-30 增量：跨平台 SSH 验证端

Windows 完整产品仍构建 `gdterm.sln` / net462，未切换其运行时或删除 Win7 路径。
`desktop/Gdterm.Desktop` 是独立 Avalonia 验证宿主；`desktop/Gdterm.Shared` 直接链接编译
`src/` 中的 Core、SSH 会话/认证/主机密钥、VT、Transfer、输入编码、安全与日志源码。
这是同源投影构建，不是业务代码的第二份拷贝。

- `SshSessionFactory.Create` 是不依赖桌面技术的 SSH 工厂。经典 `TerminalSessionFactory`
  的 SSH 分支委托它，Telnet/串口分支与现代端共用 `DeviceSessionFactory`；本地终端由宿主的平台后端创建。
- `DangerousCommandPrompt.Policy.cs` 提供两个界面共用的异步确认策略；经典
  `DangerousCommandPrompt.cs` 只负责 WinForms 弹窗适配。Critical 规则的不可豁免约束由共享策略执行，
  其他豁免只接受本次命中规则。现代端每次连接创建新 gate，避免上一会话的豁免泄漏到下一个连接。
- `SshWindow` 组合主机密钥提示、临时登录凭据和既有会话传输 API；
  `TerminalCanvas` 将 VT 快照映射到像素，`TerminalView` 适配键鼠/剪贴板，
  `TerminalImeClient` 适配输入法组合文本。平台界面没有独立的 SSH/传输协议解析器。
- 两种 UI 的具体键盘事件和表单挂接尚未全部收敛为完整共享工作区；不能因核心同源就推断所有操作已一致。
  现代端已具备连接树和多标签；KeePass、锁定、SFTP、本地 PTY 及终端图像绘制已接入并在下文记录；RDP 仍未接入。
- 现代端可写根由 `--data-dir` 指定，默认 LocalApplicationData/gdterm；
  系统 known_hosts 仅读。旧便携产品的数据布局不变，现代端不迁移或保存登录密码。
- `tools/zmodem-smoke` 引用 Shared，运行原测试和实际多跳传输；
  `tools/cross-platform-smoke/run.py` 用 Xvfb/Openbox 和真实 X11 事件验证界面、登录与像素，
  JSON 记录构建 SHA256，失败退出非零。三 OS CI 构建/契约矩阵已通过，真机支持范围另行验收。
  原生连续同名主机提示按窗口ID等待关闭；测试事务在失败路径仍等待后台任务结束再清理。
  经典通知中心由UiPageCatalog固定数据并恢复静态缓冲，空态/有数据分别进入像素和矩阵覆盖清单。

选择独立工程是为了避免把现代桌面依赖引入 Win7 构建。现代端使用 .NET 10 LTS；平台打包和功能一致性验收仍在 cross-platform roadmap 后续项。
当前运行方式和证据边界见 `docs/CROSS-PLATFORM.md`。

设备终端（2026-12-01）：现代 `DevicePane` 组合共享 `TelnetSession` / `SerialSession` 和 `TerminalView`，没有第二套协议实现。Telnet 协商状态跨读取块保留，接收经配置编码的增量 Decoder，输出 IAC 转义；串口也使用增量 Decoder。传输资源在连接/关闭时互斥安装与回收，断开通知去重。`DeviceConnectionEditor` 只收集草稿，`ConnectionWorkspace.SaveDevice` 负责校验及保留已有未编辑字段，`ConnectionStoreJson` 完整往返串口选项。Telnet 跳板仍经 `TunnelManager`，无跳板的直接代理不支持。设备锁定断开并释放端口；Linux 真实 TCP/Unix PTY 证据不代替物理硬件验收。

| ID | 决定 | 理由 |
|----|------|------|
| D1 | .NET 4.6.2 + WinForms，非 .NET Core/WPF | Win7/2008；GDI 低配友好 |
| D2 | 手写 JSON，禁止 Newtonsoft/STJ | 绿色依赖面最小 |
| D3 | 库内置模块 `IToolModule`，非插件加载 | 无反射插件攻击面；Win7 简单。2026-11-30 已移除 `IToolModule.CreatePanel()`，六个面板归 UI/Tools；扫描中心已插件化（ScanPluginStore），工具箱仍内置 |
| D4 | 手动 hop 链，非自动 ProxyJump 魔法 | 运维显式可控 |
| D5 | 终端渲染可替换（`IRenderer`），UI 当前钉死 LightweightRenderer | 内存优先；专业库可后换 |
| D6 | 审计与崩溃双通道 | `IAuditLogger` 业务事件；`CrashLog` 保证早期/晚期也能写 |
| D7 | 隧道按 connectionId 复用 | 同连接 SSH+SFTP 不互相拆 hop |
| D8 | 主密码 = KeePass 密码 | 一次解锁会话 |

## 5. 已知约束 / 硬边界

### 硬约束

1. **目标框架**必须保持 net462 API 面（无 Span 热依赖、无 netstandard2.1-only）
2. **禁止**为便利引入外部 JSON/DI/MVVM 重框架
3. **敏感秘密**不得写入可同步的明文 config（API Key 现状仍有债，见下）
4. **Linux 开发机**无 dotnet SDK：`.csproj` 手改 Compile Include，**Windows 上 MSBuild 才是真相**
5. **空闲锁**超时硬顶 30 分钟
6. **SecretScanner** 默认 `EnableBackgroundScan=false`；不得默认全盘扫
7. **UI 不得**在库项目中反向引用

### 已知技术债（审计 2026-07-25，部分已修）

| 债 | 状态 | 说明 |
|----|------|------|
| `LogConnection` 签名与 `ProtocolType` 大小写 | **已修** | `ConnectionAction` + `SSH/RDP` |
| 危险命令旁路 / 先发后审 | **已修** | 本地行缓冲 + UI 入口收口 |
| SSH 私钥未用于 Connect | **已修** | `SshConnectionInfoFactory` |
| cmdkey 明文 `/pass:` | **已修** | `CredWrite` + ProcessExit 清理 |
| 关标签不关隧道 / 多通道不 Unregister | **已修** | 引用计数式 Close + SessionClosed |
| 无全局异常钩子 | **已修** | CrashLog + SecurityEvent |
| ARCHITECTURE 空骨架 | **已修（本文）** | |
| MainForm / TabContainer 上帝对象 | **已修** | Services 层完整抽出；MainForm≈385 组合根+布局；TabContainer≈331 字典+chrome 壳；完整 SessionOrchestrator 不再必要（intentional shell） |
| 重连 UI 死锁 / 健康监控单次 lost | **已修** | ConnectAsyncIfNeeded + 异步 Wait；ConnectionHealthMonitor 边沿+Rearm；ResumeAll 重触发 |
| 隧道并发 / 跳板私钥 | **已修** | TunnelManager 单飞 inflight；ConnectHop 支持 hop 私钥 |
| 审计 IO / 锁屏审计 / RDP 凭据持久化 | **已修** | AuditLogger fallback jsonl；IdleLock/Unlock 审计；CRED_PERSIST_SESSION |
| PortForward / Toolbox 会话注入 | **已修** | `ISshPortForwardHost` 按规则连接 ID 解析，`PortForwardManager` 异步起停/清理原 owner；Toolbox 沿用活动 `ISshRemoteSession` |
| `IRemoteToolModule` SSH.NET 泄漏 | **已修** | `SetSshSession(ISshRemoteSession)` |
| AI history 无上限、ApiKey 明文 JSON | **已修** | MaxHistoryMessages=40；ApiKey gdk2 主密码 AES（gdk1 兼容） |
| 剪贴板密码无 TTL | **已修** | ClipboardProtector 30s |

### 内存与磁盘门禁（运行时默认）

| 项 | 默认 |
|----|------|
| 终端渲染缓冲 | 300 行 |
| 会话输出缓冲 | ~500 行 |
| Health 历史 | 120，非活动 `IsPaused` |
| Auto-log | 默认关；10MB × 3 |
| Secret 后台扫 | 关 |
| 端口扫描并发 | 收紧（约 40） |
| 子网扫描并发 | 收紧（约 30） |

**会冲破 30–80MB 的操作**：多 RDP ActiveX、手动全盘 SecretScan、多侧栏 RichTextBox 同时开。

## 6. 改动导航（给后续 agent）

| 若要改… | 先读 |
|---------|------|
| 连接模型 / 协议枚举 | `Gdterm.Core` |
| 存盘格式 | `Gdterm.Connections/*Store*`（手写 JSON 解析） |
| SSH 登录方式 | `Gdterm.Tunnel/SshConnectionInfoFactory`（Terminal/Sftp 共用唯一实现，别再复制） |
| 隧道复用 / 关闭 | `TunnelManager`, `TabContainerControl.CloseTab` |
| 终端输入与危险命令 | `UI/Controls/TerminalControl` |
| 菜单与侧栏 | `MainForm` + `MainFormMenuBuilder` + `SidePanelFactory` |
| 协议建签 | `ProtocolTabOpener` |
| 凭据解析链 | `CredentialResolver` |
| 标签生命周期策略 | `TabSessionLifecycle` |
| 审计事件 | `IAuditLogger` + 调用方；崩溃看 `Diagnostics/CrashLog` |
| 便携路径 | 只动 `Program.cs` 的 dataDir 约定 |

## 7. 相关产物

- 需求/路线图：`.codestable/roadmap/`
- 接线内存评审：`.codestable/reviews/p0-p2-wiring-memory-review.md`
- 运行时审计：`.codestable/audits/2026-07-25-wiring-runtime/`
- 启动必读碎片：`.codestable/attention.md`

## 多主机命令（2026-11-29）

- TabActiveSessionQuery.GetConnectedSessions 为每个终端会话对象分配稳定标识；分屏/排序不改变身份，重连对象不继承选择。
- MultiChannelManager 管理交互终端与明确勾选，BroadcastCommandAsync 对确认前的对象快照异步发送；结果表示已提交输入，非远端命令成功。
- BatchCommandExecutor 在已有 SSH client 上创建独立 exec 通道，以退出码/stdout/stderr 判结果；并发8，支持超时/取消，仅释放命令通道，不关闭共享连接。独立shell不继承交互目录/环境。
- SidePanelFactory 注入会话提供器、统一 CommandGate 与审计，两个面板存活期间刷新列表；关闭取消任务，重复提交受保护。
- 两个命令面板使用始终可见的“选择目标 / 执行结果”切换按钮，只隐藏非活动内容区；内容高度按字体与换行后的操作区计算，窄栏可滚动，目标/结果区域保留可用高度。列表重建抑制勾选事件；尺寸更新延后到当前布局结束，避免 ListShell 刷新与外层布局重入。
- MultiChannelRecorder 保存实际目标广播输入与终端输出；回放仅回调时间线，不执行远程输入。面板关闭摘除录制订阅，录制数据由应用单例保留；v1 JSON 经框架序列化往返，读取失败保留旧数据。

## SSH 命令文件下载（2026-11-29）

远端最内层普通 SSH shell 执行 `sz` 后，文件经现有 ShellStream 返回客户端；不额外建立 SFTP 或目标主机连接。`TerminalSession.DrainShellOutput` 消费 SSH.NET 读取缓冲，将原始字节在 UTF-8 解码前交给 `Transfer/ZmodemTransfer`。后者持有接收生命周期锁，识别跨包、CRC 有效的 ZRQINIT，通知 UI 确认本机目录，管理接收/取消/超时与普通终端输出分流。

`ZmodemProtocol` 统一帧头、转义、CRC16/32 和应答编码；`ZmodemReceiver` 流式验证数据子包及偏移，将当前文件写入同目录临时文件，EOF 长度和位置确认后以不覆盖方式发布。取消/断线清除当前临时文件；已完成文件保留。接收期普通输入和终端自动回复不写入协议流，协议应答由会话内部专用发送路径完成。

`TerminalControl` 在 UI 线程打开目录选择，复核会话身份并避免重复对话框；右键提供接收/取消，保留 Ctrl+Shift+Z。接收状态通过终端文本反馈开始、节流进度、保存路径和错误。边界与用户步骤见 `docs/SSH-FILE-DOWNLOAD.md`；真实对端与多跳证据入口为 `tools/zmodem-smoke/run.py`。

免安装入口在 `TerminalControl.Download.cs` 复用文本路径对话框，交给 `Transfer/PortableDownloadCommand` 生成受字节长度约束、路径按字面值引用的 POSIX shell 命令，经 `TrySendInput(..., isCommandLine: true, source: Programmatic)` 统一闸门发送。命令复用 C 已有 sz，否则执行 Terminal 程序集内嵌的 `portable-sz.py`（gzip/Base64 经当前 SSH 通道投递，Python 3 标准库在内存执行）。不捆绑架构专用二进制、不创建远端工具文件、不增加连接或配置状态；C 至少有 sz 或 Python 3，且处于普通 shell。Python sender 使用 CRC16、有界数据块/偏移重传、源文件变化检测与 finally TTY 恢复，接收状态、目录确认、取消和落盘继续由唯一 ZmodemTransfer/ZmodemReceiver 管理。修改脚本须一起验证嵌入资源与整条 UTF-8 命令的 PTY 长度预算。

`Transfer/SessionFileTransfer` 为目录、双向上传和校验续传提供另一种互斥协议。`TerminalSession.PrepareFileTransfer/FinishFileTransfer` 管理其生命周期和 ShellStream 原始字节路由；随机 nonce 的 OSC 帧先于 UTF-8 解码处理。`session-loader.py` 通过短命令启动，再分段内存加载 `session-files.py`，以普通用户运行。文件数据、64 位偏移和 SHA-256 前缀/全量校验由该通道承担，`SessionTransferFiles` 负责本机路径边界及无覆盖发布。普通 shell 使用 48 KiB 数据块；tmux/screen 使用 1536 字节块与逐块 ACK，避免复用器限流和重绘破坏连续大帧。helper 收尾恢复 TTY 与 tmux 透传选项。

远端上传部分文件按目标路径定位并以 flock 互斥，下载部分文件绑定实际主机、uid 和源路径；断线保留，重试校验双方已有前缀后续传，主动取消删除当前未提交文件。命令模式关闭 stdin，合并 stdout/stderr 并返回退出码；取消检查包括已缓存协议输入，必须回收进程组后报告结束。sudo 通过用户主动 `sudo -v` 和逐条 `sudo -n` 系统文件命令实现，不提升 Python 或通用 shell；sudo 目录下载拒绝链接并为单个文件创建临时快照。

`SessionTransferDialog` 管操作表单，`TerminalControl.Transfer.cs` 管命令闸门、实际远端身份/落点确认、进度与传输中心记录。另有 `ZmodemSender` 处理远端 rz 的 CRC16/32 位偏移兼容上传，收到 ZRINIT 后仅发送用户选择的文件。两类模式不允许键鼠协议、普通输入或另一种传输混入。真实集成测试在 `tools/zmodem-smoke/SessionOperations.cs`，Windows 表单提交/取消和布局测试在 `DialogsSmoke` 及 `UiPageCatalog`。

## 现代连接工作区（2026-11-30）

现代入口 `WorkspaceWindow` 组合连接树和 `SshPane` 标签，每个页面只持有自己的终端/传输/CommandGate；
窗口持有一个 DangerousCommandDetector 和 AuditLogger，避免规则或审计文件在标签间复制。
关闭活动标签/窗口有确认，连接握手期由原连接完成后释放，避免与 Connect 竞争 Dispose。
隐藏终端仍处理 VT 输出，绘制定时器随视觉树挂载/摘除启停。

两个 UI 同源使用 Connections 模块：`ConnectionHostProtection` 承接经典 gdh1 和旧 gdh2 解码，
`ConnectionWorkspace` 编排原存储/导入器的编辑保留与合并去重；数据事实源仍是 ConnectionStoreJson。
编辑只修改名称/地址/端口/用户/分组，保留已有高级配置。导入先完整验证后合并，冲突 ID 不覆盖；
去重使用同一个序列化器的完整非 ID 数据并排序元数据键，避免不同跳板/终端设置被误删。导出先写独立副本再替换目标，现代端解析文件和目录链接，拒绝覆盖当前连接库。工作区补显示无分组条目，
经典 GetGroupTree 原行为保持不变。后续安全工作区已接入自动跳板、KeePass、锁定及 SFTP UI，见下节。

## 共享应用与 Windows 能力隔离（2026-11-30）

- 经典组合：`Program` → `UiDependencies` → `MainForm`/`TabContainerControl` → `Gdterm.ApplicationServices` → 原业务模块。
  `Gdterm.Application.csproj` 为 net462；`Gdterm.Shared.csproj` 链接同源 `.cs`，没有复制第二套业务实现。
- `CredentialResolver` 从 UI/Services 移至 Application，保持显式凭据→分组继承→智能匹配及跳板预解析；
  临时密码/私钥读取共用 `CreateRuntimeCredential`。现代端通过 WorkspaceSecurity 消费同一凭据解析、临时凭据及密码库。
- `SessionLockWorkflow` 通过 `ISessionLockActions` 清缓存/暂停/恢复/重武装，revision 使重锁后的旧解锁失效；
  `LockStateCoordinator` 保管遮罩、重复提交与线程调度。成功前不恢复启动会话，关闭时使待完成请求失效。
- `LogonScriptWorkflow` 执行匹配连接的启用脚本，批量预审与执行共用同一快照；
  `TabSessionLifecycle` 与 `SshPane` 分别提供确认 UI 和宿主授权回调。`LogonScriptEngine` 每步检查连接/授权，
  锁屏、关闭或断线后不继续发送剩余步骤。现代脚本从 `config/logon-scripts.json` 读取，由 `Workspace/Scripts` 编辑，持久化及执行仍用同源服务。
- `IToolModule` 仅保管业务配置和生命周期；六个面板与 `ToolPanelHelper` 归 `Gdterm.UI/Tools`，
  `ToolboxPanel` 使用 `ToolPanelFactory`。`NetworkDiagnosticsTool.RunAsync` 管单任务子进程、输出和取消。
- `KeePassService` 不再引用 Forms 或 advapi32。`Program` 创建单一 `WindowsRdpCredentialStore`，
  经 ProtocolTabOpener、TabCloseService、AppShutdownCoordinator 和退出钩子注入/清理；
  `WindowsAutoType` 负责系统按键，共享 `AutoTypeSequence` 只解释模板并转义秘密。
- `tools/check-layer-boundaries.py --self-test` 对九个业务模块检查直接 UI/凭据 API 依赖，并有反例夹具，
  在经典与现代 CI 中执行。它不扫描经典 Terminal 的全部平台实现，也不是传递依赖证明；
  Terminal 的经典 GDI/本地终端、RDP 仍有平台实现；现代 Unix PTY 位于独立 Gdterm.Platform 适配工程。现代锁屏/凭据库 UI 已接入；平台真机矩阵仍待验。

决定留痕：同源应用规则负责流程，具体界面和 OS API 归宿主；不为复用逻辑把 WinForms 类型塞回业务契约，
也不因接口进入现代编译就宣称对应现代页面已交付。验收用共享契约、分程序集 net462 编译和真实 SSH 窗口分别举证。

## 现代安全与文件工作区（2026-11-30）

`Workspace/Security/WorkspaceSecurity.cs` 组合共享 SecurityManager、SessionLockWorkflow、CredentialResolver 与 KeePassService。共享 MasterPasswordStore 统一主密码 ini/旧 json；损坏配置不触发重新初始化。LockScreen 仅负责输入与遮罩，CredentialsWindow/CredentialEditor 负责表单，连接只存凭据引用。锁定撤销传输、禁用终端输入与脚本并关闭敏感窗口；重开保留原 SSH 会话。

经典端仍使用 KeePassLib 2.30；现代 Gdterm.Shared 编译同一 KeePassService，运行时依赖为 KeePassLib.Standard 2.57.1，固定导出 KDBX 3.1。CRUD 落盘失败恢复内存，库读写与锁定串行。该第三方库自定义图标支持间接带入 System.Drawing.Common，直接业务边界检查不能推导传递依赖图没有 Drawing。源码/许可钉住并随包提供。Windows CI 用两个独立运行时进程执行新旧库双向读取和更新，本地格式/往返断言不代替该证据。

`Workspace/Files/SftpWindow.cs` 适配原 SftpService、同步规划器和路径检查；SSH/SFTP 使用原 TunnelManager 解析已有自动跳板，凭据仍由共享 resolver 提供。SFTP 连接配置目标，终端手动多跳文件操作走原当前会话协议，两种远端落点不混同。现代 `Workspace/Tools`、`Workspace/Settings` 和 `TerminalBufferWindow` 已接同源工具、配置及搜索/导出服务。现代本地 PTY 接入如下；RDP 等能力继续沿平台路线实施。


### 现代会话工作流（2026-12-01）

- `ConnectionWorkspace.SaveTerminalProfile` 统一校验及保留其他连接字段；TerminalProfile 的 JSON 字符串和数值按不变区域读写。
- `LogonScriptStore` 严格加载可阻止损坏库覆盖，同目录临时文件原子替换；Avalonia 脚本/步骤窗口使用独立草稿。
- `ToolsWindow` 使用六个 `IToolModule`；`ToolRemoteSession` 固定实际 SSH 对象并在命令执行前经过 CommandGate 和锁定检查。`SshHostKeyGuard.CreateSftpClientFor` 为独立文件通道继承原目标身份，避免将隧道 localhost 端点当作主机。
- `LocalToolProcess` 并发读取双管道、30秒上限和取消；时间、证书、软件源按目标能力探测，权限失败向上返回。工具临时 SFTP 取消不销毁原终端连接。
- `TerminalBufferWindow` 取得同源 VT 历史快照，使用 TerminalSearchEngine/TerminalBufferExport；正则搜索有时间及结果数限制。
- `Platform/X11ClipboardBootstrap` 在框架初始化前创建标准 atoms，补偿 Avalonia 11.3.10 仅缓存现有 atoms 的行为；此适配不进入共享业务层。


### 现代高级路由与传输（2026-12-01）

`ConnectionWorkspace.SaveSsh` 通过显式 updateRoute 验证和克隆高级路由，默认保持未显示字段。`RouteEditor`/跳板子窗口只编辑草稿；外层连接保存才持久化。临时目标凭据也调用共享 CredentialResolver.PopulateHopCredentials，避免覆盖独立的跳板认证。
`SessionTransferEditor` 只收集本机/远端位置、命令和单次 sudo；SshPane 仍沿唯一 PrepareFileTransfer/LaunchCommand/RunAsync/FinishFileTransfer，实际远端确认后执行。UI 显示命令退出码，文件取消/暂停遵循共享清理/续传规则。本机路径可输入绝对路径，原生选择器取消不改变草稿。
`MasterPasswordRecovery` 用 KeePassService.OpenExistingAsync 验证旧库后生成共享哈希配置。两个宿主的启动界面分别适配，不能用新密码接管已有库。恢复用 existing-only KeePassService，不因文件消失自动创建；现代宿主通过 revision 拒绝重锁或关闭前的旧结果。
VT 不支持的 OSC metadata 在预处理层消费，避免第三方库解析状态吞掉正常输出；诊断仅记录长度/网格，不记录终端正文。

### 现代本地 PTY（2026-12-01）

Gdterm.Platform（net10）中的 PtyTerminalSession 实现原 ITerminalSession，以 Porta.Pty 2.2.1 适配 Unix native shim 和 Windows ConPTY；net462 不引用该依赖。平台层只负责进程/字节/尺寸/退出，安全、输入和终端模型继续共用。UTF-8 Decoder 跨读取块保留状态；自然退出先读至 EOF 再通知，关闭主动结束进程树，防止仅 SIGHUP 遗留忽略信号的进程。Unix 在 exec 之前恢复 stty opost/onlcr，避免普通 LF 显示为斜行；不对应用原始字节流做换行替换，TUI 仍可改 raw 模式。

TerminalView 从具体 TerminalSession 收敛到既有 ITerminalSession。第二个真实页面 LocalPane 出现后，WorkspaceWindow 页集合使用 ISessionPane（活动状态/锁定/聚焦/释放）；SshPane 继续独占 SSH 传输/工具目标，不将本地会话伪装为 SSH。本地标签解锁保留进程、关闭活动标签沿同一确认，重开创建新实例。导入/导出/删除在异步选择或确认返回后重验关闭和锁定，不从过期窗口继续写盘。

### 共享主密码事务（2026-12-01）

`MasterPasswordChange` 在后台协调 SecurityManager、KeePassService 和固定白名单数据文件；两个宿主只提供输入、异步等待和锁定显示。SecurityManager.ChangeMasterPassword 先验证旧密码与强度、生成候选配置，持久化回调成功才发布新哈希和解锁时的缓存密码；单次修改，锁定保持生效。

`MasterPasswordFileTransaction` 保存原始字节、存在标志和摘要，排他锁防止并行恢复；准备标记之后才重加密KDBX，重包连接gdh2、OTP gdo1/gdo2与旧明文升级、AI gdk2/gdk3及更新INI，移除旧JSON哈希回退。异常精确恢复原文件；两宿主读取配置前恢复未提交事务，已提交事务仅清理快照，备份损坏则保留证据并拒绝继续。日志与快照不新增密码明文，恢复针对进程中断，不承诺介质损坏或断电缓存的物理原子性。

`Core.PasswordCipher` 是既有AES-CBC载荷与gdk3 HMAC的同源编解码；保留格式与KDF兼容。JsonText.TransformStringProperties验证完整JSON并只变更指定字符串值，保留未知字段和数值原文。经典ChangeMasterPasswordForm等待Task，三只密码框实际挂载；现代CredentialsWindow的修改入口调用同一流程，敏感窗口随锁定关闭。

AiModelStore在注入主密码提供者时重读配置，未解锁时保留已有密文；错误密码或损坏文件抛出错误，不能转为空密钥后覆盖。保存先序列化再临时文件替换，失败还原内存模型并向界面报告；外部只获得模型副本。数值使用InvariantCulture，LastUsedAt完整回读。该存储也编入现代共享工程供同源直接回归，现代AI完整工作区尚未迁移。

### 代理密码字段（2026-12-01）

ConnectionStoreJson实例接收动态主密码提供者，真正保存代理password调用共享ProxyPasswordProtection，使用gdp1认证密文；主机/用户名继续原混淆逻辑。gdh1/gdh2/明文旧密码读取兼容，下次保存升级；锁定读取保留gdp1，拒绝写新秘密，错误密码/损坏载荷抛出，保存失败不截断原文件。Native导入沿同一实例提供者，导出省略密码；SshConnectionInfoFactory拒绝未解锁密文用于认证。

主密码事务重包gdp1，沿既有失败回滚/中断恢复。经典连接树在解锁后重读，打开已保存连接前获取最新配置，避免启动锁定态缓存密文；现代已有解锁Refresh。gdp1对旧客户端不向后可读，发行说明要求共享文件的客户端一起升级。


### 同源 OTP 存储与宿主适配（2026-12-01）

`Gdterm.Security/Otp` 由经典 Security 和现代 Shared 直接编译同一源码。`OtpStoreJson(path, Func<string>)` 使用实例主密码提供者，gdo2沿PasswordCipher认证加密，兼容gdo1和明文读取但不允许保护失败降级；序列化完成后临时文件替换。JSON语法和顶层字段校验、重复ID和64位计数边界在存储层，Add/Delete/AdvanceCounter同一进程锁内读改写；不声称跨进程并发编辑合并。

`OtpEntry.FromInput/Validate`统一两宿主表单与持久化校验。现代OtpWindow/OtpEditor、经典OtpManagerForm/AddOtpForm只承担布局、确认、剪贴板和定时展示；计时器使用内存条目而非每秒解密磁盘。HOTP显式确认后持久化推进，复制不推进；锁定关闭管理和编辑窗口、清理缓存。主密码事务重包gdo2并升级gdo1/明文，不新增独立密钥生命周期。


### 同源终端宏与宿主生命周期（2026-12-01）

`src/Gdterm.Terminal/MacroRecorder.cs` 负责成功发送输入的步骤、间隔、快照和 v1 JSON。两宿主直接编译该源码，严格加载完整 JSON 和类型后才替换内存录制；方括号、ANSI 控制序列和原时长可往返。保存使用同目录临时文件及替换，失败清理临时文件。

`src/Gdterm.Application/MacroWorkflow.cs` 是两个界面的回放入口：快照一次 → 拼接所有输入并以 `InputSource.Macro` 调用既有确认 → 确认后重验 → 每步延时/取消/会话及传输状态重验 → 发送。检查与执行使用同一份快照，未提供非空宏确认回调则拒绝；速度必须有限且大于零。取消或失效只能停止后续发送，无法撤销已发送输入。

经典 `MacroPanel` 与现代 `Workspace/Macros/MacroWindow` 只适配列表、对话框、文件选择和状态反馈；现代四类终端通过公共 `TerminalView`、经典通过 `TerminalControl` 在成功发送后记录。共享 `TerminalMacroSession` 固定一个 `ITerminalSession`，持有录制和回放取消状态；宏窗口不依赖SSH页面。录制源和回放目标分别在开始时固定，不跟随活动标签。锁定/断开取消回放并清除未保存录制，重连不复用旧会话；窗口关闭清理订阅和录制。宏明文格式沿用既有契约，开始前明示可能记录密码；本切片不包含输出录像和宏加密。现代SSH/本地PTY/Telnet/串口均有同一宏入口；锁定使用Suspend取消令牌并清空录制，Resume只允许新操作，不能复活旧确认或延迟回放。MacroWorkflow的成功发送观察回调接到TerminalCapture；失败发送不触发观察，自动协议回复只写会话审计，不写用户宏。

可复用结论：宏的安全预检不能读取一份内容后再对可变录制器另取执行内容；预检及执行必须共享不可变快照，宿主确认返回后仍要重验会话。共享断言在两个运行时执行，原生 `tools/cross-platform-smoke/macros.py` 用真实 SSH 副作用验证界面挂载。


### 同源会话录制与本地回放

`Gdterm.Core/Recording/SessionRecording` 保留GTR1文件格式，严格头部与网格/体量上限校验，损坏或逆序帧计数跳过；`SessionRecordingWriter` 用CreateNew保留既有证据。`Gdterm.Terminal/TerminalCapture` 统一持有录制writer、1秒刷新定时器和可选文本日志。`TerminalAutoLogger` 以流状态拼接输出碎片，跨块清除ANSI，轮转仅处理当前日志会话自己的分段。

经典TerminalControl与现代TerminalView都在输出到达及输入发送成功后调用同一capture；锁定/断线/Dispose收尾并停止日志，不在解锁时自动恢复。现代各终端工具条和Workspace/Recording/RecordingsWindow仅适配确认、文件选择、列表和界面状态；autoLog默认false，现代终端设置显式编辑它。经典自动终端日志路径统一为data/logs/terminal，既有历史文件不迁移或删除；LogViewerForm由ToolsDialogsLauncher注入历史根和当前终端日志根，列表按完整路径去重。

`SessionPlayback` 只接收本地输出和reset回调，不引用ITerminalSession。WinForms SessionRecordingsForm与Avalonia录制中心用Stopwatch实际耗时推进相同时间轴，暂停保持进度、seek从头重建VT，仅喂Output帧。现代播放舞台固定录制初始网格且不订阅SendToHost，终端查询和输入审计帧都不能访问真实主机。GTR1没有动态尺寸帧，不将该回放描述为完整像素录像。

可复用约束：录制启停必须在确认后重验原会话；同一秒连续记录不能覆盖文件；SSH输出事件是分块数据而非行；回放与宏执行的发送边界应由类型和挂接保证。原生recordings专项保存实际文件、窗口截图和像素状态，覆盖文件往返、锁定收尾及本地输入隔离。

### 现代终端图像绘制（2026-12-02）

`TerminalCanvas` 消费与经典 `CellGdiRenderer` 相同的 `VtTerminalEngine.ImageReceived/ImageDeleted`；Sixel/Kitty 的解析、RGBA 像素和放置位置仍归共享 VT，Avalonia 宿主只负责 PNG/像素到位图的转换和绘制。图像在文字之上，按 `AbsoluteRow - ViewportTopRow`、列、格数和像素偏移定位；当前沿用经典的接收顺序与既有删除事件语义，不扩大协议支持子集。

位图表仅在 UI 线程操作，RGBA 使用 Avalonia 的复制型构造，不保留传输缓冲或 GDI 对象。PNG 在平台解码前校验签名、IHDR 和最大 4096×4096 尺寸；无效数据记录诊断并跳过。缓存保留最多 24 项且最多 64 MiB 解码像素；同一非零图像/放置被替换或被删除、淘汰、关闭时释放。回放 seek 清空画布并推进事件代次，旧队列不能把上次播放的图像放回新舞台；切换和关闭录制也释放画布。SSH、本地PTY、Telnet和串口使用同一个现代画布。

### 现代平台分发（2026-12-02）

`dotnet publish`继续通过`PackageDistributionLicenses`收集实际依赖许可及构建源码，`tools/desktop-distribution/package.py`仅将完整自包含目录包装为Windows ZIP、Linux tar.gz与macOS app tar.gz。发布包内`DISTRIBUTION.json`是版本/RID/文件/权限清单，归档附SHA-256；归档在目标文件系统临时构造后以不覆盖已有文件的方式发布。Unix权限保存在tar内，不能依赖CI散文件artifact保留它们。

平台容器不持有连接、凭据或安全规则。Linux启动器只定位apphost并透传参数，显式菜单脚本只操作当前用户applications/gdterm.desktop，现存不同内容拒绝覆盖；Exec用/bin/sh接脚本路径而不使用-c，按桌面规范转义引号、反斜线和百分号。卸载仅删除本目录生成的菜单项；应用数据继续由现有StartupOptions/LocalApplicationData决定，macOS包体也不保存用户数据。macOS容器含Info.plist和同源ICNS，Windows使用已有ICO。签名、公证、安装器与更新仍未实现。

CI对对应平台归档进行解压、许可/源码/哈希/权限检查，启动实际apphost验证无全局DOTNET_ROOT时的既有CLI契约；Linux另以原有X11驱动验证打包后的真实终端和gtk-launch菜单启动/卸载往返。Exec经过key-file和参数两层解析，模板同时转义两层；菜单验证直接调用GLib加载原始desktop文件并确认Exec存在，避免旧库宽容处理与静态校验器之间的差异掩盖启动失败。容器验证与目标机完整UI验收分别记录。
