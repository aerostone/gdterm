# 跨平台现代桌面（开发中）

当前现代端已具备连接管理、多标签和 SSH 终端工作流，完整工作区仍在迁移，尚未替换 Windows 产品。
Win7、Win10/11 的经典入口仍是 `gdterm.sln`（net462 / WinForms / AntdUI）。
现代入口位于 `desktop/`（Avalonia）。平台差异放在界面和系统适配中，SSH、VT、传输、安全判定共用 `src/` 中的实现。

## 共享范围

| 能力 | 共用实现 | 现代端现状 |
| --- | --- | --- |
| SSH 认证和会话 | SshSessionFactory、TerminalSession、SshConnectionInfoFactory | 主机、端口、用户名、密码/私钥及口令；支持在终端手动继续 SSH 跳转 |
| Telnet / 串口 | DeviceSessionFactory、TelnetSession、SerialSession、SerialConfig | 新建编辑、同源 VT 输入/缓冲、断开与重新连接、串口 Break；Telnet 支持已有 SSH 跳板 |
| 主机密钥 | SshHostKeyGuard、KnownHostsStore、HostKeyVerifier | 拒绝、仅本次信任、信任并保存；已变更密钥展示旧指纹 |
| 终端模型 | VtTerminalEngine、XtermKeys、TerminalProfile、TerminalSelection、TerminalPasteContent | ANSI/真彩/256 色、宽字符列、光标、选区、剪贴板、滚轮、鼠标上报和现有 Sixel/Kitty 图像子集；平台渲染单独适配 |
| 危险命令 | CommandGate、DangerousCommandPrompt.Policy | 两个界面共用检测、审计、豁免和拒绝策略；确认次数来自同一决策 |
| 当前会话传输 | SessionFileTransfer、PortableDownloadCommand、ZMODEM 和原 Python 资源 | 选择本机文件上传、选择目录接收远端文件/目录、免安装单文件下载、sz/rz 请求与取消 |
| 连接工作区 | ConnectionStoreJson、ExternalFormatImporter、ConnectionWorkspace、ConnectionHostProtection | 分组树/搜索、新建编辑删除、原生和 Xshell/MobaXterm/WindTerm 导入、去重合并、导出；同格式重开回读 |
| 多标签 | 原 TerminalSession、独立 CommandGate、同一 AuditLogger | 独立 SSH/传输，关闭活动页或退出前确认；隐藏页保留输出并停止重绘定时器 |
| 应用流程 | Gdterm.Application 同源源码：CredentialResolver、SessionLockWorkflow、LogonScriptWorkflow | 主密码初始化/解锁、手动及闲时锁屏、密码/私钥凭据、显式引用和分组继承；已有登录脚本自动执行 |
| SFTP | SftpService、SftpSyncPlanner/Runner、SftpPathSafety | 浏览、上传下载、覆盖/续传、同步预览、建目录、改名、权限、预览、删除和取消；锁屏清理 |
| 运维工具执行 | IToolModule、六个工具业务模块 | 六个现代面板已接入同源服务，异步执行/停止/复制/导出；本地命令按 OS 适配 |
| 数据和日志 | Core 模型、L10n、AuditLogger | 同一 kdbx、主密码哈希与分组凭据格式；连接文件只存凭据引用 |

`desktop/Gdterm.Shared/Gdterm.Shared.csproj` 直接编译上述源码，未复制第二套协议和传输实现。
`tools/zmodem-smoke` 引用这个工程并执行旧端同一批测试源文件，避免只测一套临时实现。
经典端新增 `Gdterm.Application`（命名空间 `Gdterm.ApplicationServices`），解决方案共 14 个工程；现代产物直接链接同一应用源文件。
共享确认策略保留原命名空间，现代产物不引用 WinForms 程序集。

## 构建和运行

现代桌面端使用 .NET 10 LTS。共享源码工程同时提供 net8.0（现有跨平台测试宿主）和 net10.0（现代桌面）目标，CI 安装两个 SDK/runtime。
Win7 继续使用 net462；Avalonia/net10 不进入经典解决方案。

现代 `dotnet publish` 自动附带 GPL-3.0-or-later 项目许可、依赖原始声明和当前构建源码快照，
构建机需 Python 3.9+。自包含发布也会收集实际 .NET runtime 的第三方声明。
详细分发约定见 [LICENSING.md](LICENSING.md)；这不代表完整工作区已迁移或三平台已真机验收。

### 现代平台发布包

现代CI产物`desktop-<RID>`包含归档及SHA-256校验文件：Windows为便携ZIP，Linux为tar.gz，macOS为含`gdterm.app`的tar.gz。自包含包内已有.NET运行时，使用者不需要另装SDK或.NET；仍需要操作系统的图形/字体等原生依赖。

- Windows：解压后启动`Gdterm.Desktop.exe`；Win7继续使用经典net462发行包。
- Linux：`tar -xzf gdterm-<版本>-linux-<架构>.tar.gz`，运行解压目录中的`./gdterm`。可执行`./install-desktop.sh --install`安装当前用户应用菜单，`--uninstall`移除；菜单指向当前目录，移动/删除程序前先卸载。脚本不需要sudo或Python，也不删除密码库或程序。已有其他来源的gdterm菜单项会拒绝覆盖。
- macOS：解压tar.gz后将`gdterm.app`放到应用程序目录，再打开。包内含Info.plist和图标；目前是未签名开发产物，Finder/Gatekeeper、签名和公证仍待专门验收，不代表正式发行已完成。

程序仍使用用户数据目录；需要便携存储时显式传`--data-dir`。不要在只读安装目录或macOS app包内保存密码库。升级时保留原数据目录，菜单卸载不影响该目录。

构建机可使用Python3.11+标准库将现有自包含发布目录包装为平台包（支持win/linux/osx的x64/arm64；CI当前实际启动win-x64/linux-x64/osx-arm64）：

```sh
dotnet publish desktop/Gdterm.Desktop/Gdterm.Desktop.csproj -c Release -r linux-x64 --self-contained true -p:Version=0.1.635 -o dist/desktop
python3 tools/desktop-distribution/package.py --publish dist/desktop --rid linux-x64 --version 0.1.635 --output dist/packages
python3 tools/desktop-distribution/smoke.py --packages dist/packages --rid linux-x64 --evidence-dir dist/distribution-evidence
# Linux界面与应用菜单专项，需前述原生UI依赖及desktop-file-utils/libgtk-3-bin：
xvfb-run -a dbus-run-session -- python3 tools/desktop-distribution/smoke.py --packages dist/packages --rid linux-x64 --native --evidence-dir dist/distribution-native
```

发布前校验许可证、对应源码和自包含运行时；包内`DISTRIBUTION.json`记录版本、RID、文件哈希及执行权限。CI实际解压并启动apphost，在不存在的DOTNET_ROOT下验证CLI退出码；Linux原生专项额外打开真实界面、通过系统应用菜单启动及验证卸载后数据保留。归档与manifest用于完整性检查，不替代数字签名；不把apphost契约等同于Windows/macOS桌面真机验收。

```sh
dotnet build desktop/Gdterm.Desktop/Gdterm.Desktop.csproj
dotnet run --project desktop/Gdterm.Desktop -- --language zh --data-dir /path/to/gdterm-data
```

参数：

- `--data-dir PATH`：指定可写数据根，内部是 `config/known_hosts`、`config/dangerous-commands.json` 和 `logs/`。可用独立目录做便携测试。省略时使用当前系统 LocalApplicationData 下的 `gdterm`。
- `--language zh|en`：选择界面语言，默认中文。
- `--ui-smoke`：仅打开固定 VT 渲染样例，供像素测试采集；它本身不是“验证通过”的退出信号。

未知参数或缺少参数值退出 2。读取系统 `~/.ssh/known_hosts` 以兼容已有信任；新增记录只写指定的数据根。
私钥通过文件选择器或路径输入；密码框在连接开始时清空，运行时凭据在连接结束后清理。
登录脚本从 `config/logon-scripts.json` 按连接 ID 读取，执行前经过共用命令闸门；Ctrl+Shift+J 管理脚本及 Send/Wait/Delay 步骤，支持排序、启停、关联和删除。取消编辑不写盘，损坏脚本库阻止编辑覆盖。
首次使用需创建符合共享强度策略的主密码，再次启动解锁已有库。凭据管理支持密码、私钥和口令；连接可显式选择或按分组/主机匹配。Ctrl+Shift+K 打开凭据管理，Ctrl+Shift+L 锁定，闲时 10 分钟自动锁定。锁定阻止终端输入和脚本、清临时秘密、取消传输并关闭敏感子窗口，解锁后可继续原 SSH 会话。
数据根还包含 `gdterm.kdbx`、`master-password.ini`、`folder-credentials.json`；损坏的主密码配置会阻止进入，不会当作首次初始化覆盖。
现代端使用 KeePassLib.Standard 2.57.1，经典端保留 KeePassLib 2.30；同源服务保存 KDBX 3.1，Windows CI 用两个独立运行时进程做双向读写。提交 3bca5b7 的 Windows CI 已执行两运行时六步双向互读并通过。
该第三方库间接依赖 System.Drawing.Common（自定义图标支持）；业务源码无直接 Drawing 调用，依赖图仍包含它。许可及对应源码随发布包提供。

## 验证

```sh
# 所有现代 OS 都可运行：共享 VT、配置、主机密钥、安全策略、传输等断言
dotnet run --project tools/zmodem-smoke -f net8.0 -- --contracts
dotnet run --project tools/zmodem-smoke -f net10.0 -- --contracts

# Linux 原生窗口：需要 Xvfb、Openbox、libxdo3、ImageMagick、
# x11-utils、xsel、Pillow、openssh-server、ssh-keygen、dbus-x11、xdg-desktop-portal-gtk、等宽字体与中文字体
dotnet build tools/zmodem-smoke/ZmodemSmoke.csproj -f net10.0
dotnet build tools/desktop-contracts/DesktopContracts.csproj
xvfb-run -a dbus-run-session -- python3 tools/cross-platform-smoke/run.py --evidence-dir /tmp/gdterm-native-evidence

# 完整多跳传输：还需 sz、tmux、screen；可通过 GDT_SZ / GDT_SCREEN 指定路径
python3 tools/zmodem-smoke/run.py
# 改用现代桌面的 net10 目标验证传输
GDT_FRAMEWORK=net10.0 python3 tools/zmodem-smoke/run.py

# 共享业务边界及检测器反例
python3 tools/check-layer-boundaries.py --self-test

# 经典目标在 Linux 上的编译/清单检查；不能代替 Windows MSBuild 和真机运行
bash tools/csc-check.sh
```

原生验证运行真实 Avalonia 窗口，通过 X11 键盘事件操作连接表单、树、原生导入导出选择器和标签。
验证新增/编辑/删除的确认与取消、重启回读、导入预览和导出文件，双 SSH 会话独立执行命令；
还验证主机密钥拒绝后再信任、危险确认取消后恢复输入、已保存连接的自动登录脚本真实执行，凭据库私钥登录、锁定输入拦截和会话恢复、SFTP 文件字节往返及改名/权限/建目录/删除确认，以及正常关闭。隔离 sshd、临时密钥和测试文件会清理。
像素断言检查真彩、256 色和 `中A😀B` 后的块光标位置，以及后台输出产生的 Sixel、Kitty RGBA/PNG、透明像素、滚动/回看、替换、删除、有界缓存和画布重置/释放；只有所有断言成功才输出 `result.json`。
JSON 含测试构建 SHA256，截图和日志保留在证据目录。
这不是对所有字体、全部 Unicode 组合、所有终端应用的视觉保证。

CI 保留经典 Windows 验证任务，新增 Windows/Linux/macOS 现代构建及共享契约矩阵；
Linux 任务另跑原生窗口和多跳传输。提交 8b63868 的五个 CI 任务均已通过（包含会话工作流与 OSC shell 标记回归）；后续改动需要对应提交的 CI 结果。

## 当前支持边界

| 平台/场景 | 本轮证据 |
| --- | --- |
| Linux ARM64 / X11 | 现代构建、原生窗口操作/像素、真实 SSH 与三跳传输已本地验证 |
| Win7 经典产品 | net462 API 编译与工程文件清单检查通过；本轮未运行 Win7 VM |
| Win10/11 经典与现代界面 | 保留经典工程，现代 CI 构建、契约、发布及经典界面矩阵已通过；未做真机界面验收 |
| macOS | CI 构建、核心契约与发布已通过；未做真机界面验收 |
| Wayland、真实中文输入法、不同 DPI/字体、opencode 全流程 | 尚未完成专项验收；IME 已接组合文本接口，不能用合成键盘测试代替真实输入法 |

现代端已接入连接树、多标签、凭据管理、SFTP 和锁屏；终端设置、登录脚本、工具、宏管理、文本日志与终端输出录制也已接入。日志录制批次已通过76d2a01的三平台CI、Windows界面矩阵及Linux完整原生回归。
Unix/Windows 现代本地 PTY 已接入并通过 Linux 原生测试；RDP、其余系统集成、安装/签名/升级继续由平台适配里程碑处理。
高级路由及目录/sudo/命令输出传输表单、现有 Sixel/Kitty 图像绘制已接入现代界面；
共享核心已支持的能力不等于界面入口已经齐全。
路线图见 `.codestable/roadmap/cross-platform/`。

macOS 文件传输只豁免实际指向对应 `/private` 目录的系统 `/var`、`/tmp`、`/etc` 别名，并继续检查真实祖先；传输子目录和文件中的其他符号链接仍拒绝。

## 连接工作区

默认进入连接树和多标签。工具栏可新建/编辑/删除 SSH 配置，分组用 `/` 表示层级。
`connections.json` 放在选定数据根；可直接指定经典端的 data 目录，或导出后导入。
登录密码和私钥可临时输入或保存在密码库，不写进连接配置；编辑会保留未改动的跳板、代理和终端设置。
经典 gdh1、明文及使用当前主密码保护的旧 gdh2 字段均可读取；损坏或主密码不匹配时拒绝编辑/连接并保留原值。
SSH/SFTP 已通过原 TunnelManager 消费已有自动跳板配置；连接编辑中的 SSH 路由窗口可增删排序跳板并选择已保存凭据，也可设置 HTTP/SOCKS 代理；终端内仍可手动跳转。
导入先预览再合并，同 ID 不覆盖，完整配置相同的重复项跳过；元数据键顺序不影响去重，不同高级设置会保留。
Telnet 和串口配置可在现代端创建、编辑并打开；其他非 SSH 协议仍可存储、导出。导出文件包含连接地址等配置，需自行保管。
导出不包含代理密码，不会覆盖当前连接库；现代端同时检查文件和目录的符号链接别名，已有导出文件通过临时副本替换。

快捷键：Ctrl+Shift+N 新建、Ctrl+Shift+T 快速连接、Ctrl+Shift+F 搜索、
Ctrl+Shift+I 导入、Ctrl+Shift+E 导出、Ctrl+Shift+W 关闭当前页、
Ctrl+Shift+PageUp/PageDown 切换标签；树内 Enter 打开、F2 编辑、Delete 删除。
每页独立会话与命令闸门，窗口共用安全规则和审计日志；取消关闭不影响现有会话。

旧 KeePassLib 2.30 在 .NET 10 的 ProtectedMemory 兼容问题已由现代库适配处理，经典运行时保留原库；对应源码和许可已登记。

## 应用层与平台边界（2026-11-30）

`Gdterm.Application` 保管凭据优先级、锁定副作用和登录脚本编排。经典端通过
`LockStateCoordinator` 调度到 UI 线程，等待密码库解锁成功后才恢复会话和隐藏遮罩；
等待期间重锁或关闭窗口会使旧结果失效。现代 WorkspaceSecurity 接入同一锁定流程和凭据解析，负责 Avalonia 调度和敏感窗口生命周期。

六个 WinForms 工具面板归 `Gdterm.UI/Tools`，通过 `ToolPanelFactory` 调用原执行服务；
`IToolModule` 不再返回 Control。网络诊断以异步进程输出回调和取消令牌工作，
面板负责显示和调度。`IKeePassService` 仅管理密码库和条目；`WindowsRdpCredentialStore`
负责 TERMSRV 注入及标签关闭、窗口关闭和进程退出的清理，`WindowsAutoType` 负责 SendKeys。
Auto-Type 模板和秘密转义规则在共享 `AutoTypeSequence` 中；本次未新增 Auto-Type 页面入口。

分层门检查九个业务模块对 UI 框架和 Windows 凭据 API 的直接依赖，并已加入 CI。
这不是全部程序集的传递依赖证明：经典 `Gdterm.Terminal` 仍包含 GDI 渲染和本地终端适配，
现代端仅链接其可移植部分；它与 RDP、Unix PTY 的进一步隔离属于后续平台适配。
现代共享工程编译同一 KeePassService 和模型，使用现代运行时的 KeePassLib.Standard；旧库二进制仅进入经典端。

## 现代会话辅助界面

选中连接后 Ctrl+Shift+P 编辑 TERM、编码、字体/字号、回滚、Locale、光标、右键和复制设置，保存后新会话生效。配置保留未展示的跳板、代理及凭据。终端字符和光标采用同一实测单元宽度。
Ctrl+Shift+U 打开六个运维工具，Ctrl+1…6 切页；支持停止、复制选区/全文、清空、文本导出。系统变更先显示动作、目标和参数，取消不执行；工具绑定打开时的配置目标，不跟随终端内手动跳转，也不随之后重连悄悄切换目标。
时间同步使用填写的 NTP 服务器；Linux/macOS 使用各自可用命令，权限或依赖不足时返回错误，不隐式等待 sudo 输入。Linux 证书只将经 openssl 验证和规范化的 PEM/DER 公钥证书加入系统信任；个人证书/PFX 不进入信任根目录。软件源使用独立 gdterm 文件、保留备份，RPM 保持签名验证，APT 默认当前系统 codename/main，暂未提供自定义 suite/components/key 的表单。
Ctrl+Shift+B 打开当前终端缓冲快照，支持普通/正则搜索、前后跳转、文本和 HTML 原生保存；这是有限回滚内容，不代表完整远端文件。锁定关闭敏感子窗口。
Linux X11 启动时先创建标准剪贴板 atoms，修复全新桌面会话中 Avalonia 缓存 CLIPBOARD=0 导致复制不可读的问题；不调用外部剪贴板命令。原生测试用另一个 X11 客户端验证 Ctrl+C 的内容。

远程工具集成（隔离 sshd、文件系统沙箱，不修改本机软件源/系统证书）：

```sh
python3 tools/tool-session-smoke/run.py
```


## 高级路由与当前会话传输

在连接编辑中点击 SSH 路由（Ctrl+Shift+R），添加/编辑/删除和排序跳板；跳板必须选择已有凭据。
Ctrl+Shift+N 添加跳板，F2 编辑，Alt+上下排序；取消子窗口或外层连接窗口均不写盘。代理可选择 HTTP/SOCKS4/SOCKS5，选 None 清除。
代理密码由两个宿主共用的存储流程保存为 `gdp1:`（主密码派生 AES-CBC + HMAC-SHA256），连接导出始终排除代理密码。旧明文、gdh1混淆和gdh2载荷可读，解锁后的下一次保存会升级；锁定时保留已有密文，新密码写入会被拒绝。错误密码或损坏密文会报告失败，不能当成空密码覆盖。
旧版本无法读取gdp1代理密码；跨客户端共享该文件时应一并升级。回退旧版前保留外部备份，并重新配置代理凭据。

已连接终端 Ctrl+Alt+U 上传、Ctrl+Alt+D 下载、Ctrl+Alt+E 保存命令完整输出。
表单支持文件/目录选择，或 Ctrl+L 输入本机绝对路径（上传每行一个）。目录选择器从已有路径或用户主目录打开；本机 GTK 已验证取消、输入目录、实际确认返回路径和上传/下载字节往返。
传输沿当前 SSH 通道，自动跳板或手动跳转后的落点先显示实际主机、用户、目录，再确认执行。
文件操作可单次 sudo，先在终端 sudo -v；暂停保留部分文件，重试校验后续传，取消清理未完成文件。
命令模式保存 stdout 与 stderr 全量字节，返回真实退出码；取消最终位置确认不执行命令。
缓冲导出仅限回滚，完整文件或长命令输出使用上述传输入口。

经典及现代启动若发现已有 kdbx 缺主密码配置，会要求已有密码。成功验证旧库后才恢复哈希配置，旧弱密码可恢复；错误密码不改库、不生成配置，缺失库不会由恢复流程创建。新库继续执行强度校验。
共享 VT 预处理器消费不支持的 OSC shell 标记（133/633/1337/3008），防止第三方解析器吞掉后续输出；标题、颜色、目录、通知和剪贴板仍使用已有明确处理。

## 现代本地终端

工具栏“本地终端”或 Ctrl+Shift+H 新开本地 PTY 标签。系统 shell 在用户主目录启动，TERM=xterm-256color、COLORTERM=truecolor；Linux/macOS 使用原生 PTY，现代 Windows 使用 ConPTY。没有外部 shell 依赖安装向导，Unix 启动前用系统 stty 恢复标准换行，随后 shell/TUI 自行切换 raw 模式。

本地和 SSH 共用 TerminalView、VT 模型、按键/鼠标、剪贴板/粘贴预览、危险命令策略及审计。Ctrl+Shift+B 搜索/导出本地缓冲；锁定阻止输入、解锁保留原 shell，关闭标签需确认且清理进程树。SSH 文件传输和远程工具仍绑定真实 SSH 会话。本地页断开后可点“本地终端”重开。平台适配项目 Gdterm.Platform 仅进入现代 net10，未进入 Win7 构建。

```sh
dotnet run --project tools/platform-smoke/PlatformSmoke.csproj
# 独立原生界面测试；完整 all suite 也包含本地页
xvfb-run -a dbus-run-session -- python3 tools/cross-platform-smoke/run.py --suite local --evidence-dir /tmp/gdterm-local-evidence
```

PTY 契约检查真实 tty、尺寸变化、Ctrl+C、跨读取块中文/Emoji、普通换行、最后输出与退出码、忽略 SIGHUP 的进程清理及缺失 shell 拒绝。Windows/macOS 的该契约由 CI 执行，不能代替目标系统的界面/输入法真机验收。

## Telnet 和串口设备

工具栏“新建设备连接”提供 Telnet / 串口选项，已有连接在树中按 F2 编辑、Enter 打开。已有连接的协议固定，避免把协议切换误当成字段编辑。Telnet 默认 23 端口，认证仍由远端提示完成；凭据选择用于既有 SSH 路由，不会自动向明文终端发送密码。配置了代理但没有 SSH 跳板时明确拒绝直连。

串口保存端口、波特率、数据位、停止位、校验、流控、超时、DTR/RTS 和换行配置。设备页复用共享 VT 引擎、终端设置、命令闸门、缓冲搜索/导出；断开后可重新连接，串口可显式发送 Break。锁定时断开设备并释放端口，解锁后需重新连接。

```sh
xvfb-run -a dbus-run-session -- python3 tools/cross-platform-smoke/run.py --suite devices --evidence-dir /tmp/gdterm-devices
```

共享契约使用真实 TCP 验证 Telnet 分包、协商、中文和 IAC 转义；Linux 串口使用 Unix PTY 验证双向字节传输。原生套件检查表单提交/取消和设备输入。PTY 结果不代表物理串口硬件、驱动或 Win/macOS 真机已完成验收。


## 修改主密码

现代界面在“凭据管理”中选择“修改主密码”（该窗口内 Ctrl+Shift+M）；经典界面沿“工具 → 修改主密码”进入。填写当前密码、新密码和确认密码，可选择显示密码。弱密码、错误当前密码与取消不改数据；保存期间等待完成后再报告成功，失败保留表单。

两个界面使用同一事务：重加密KDBX及已有依赖主密码的AI、OTP和旧连接字段，再更新验证配置和内存密码。保存失败回滚原始字节；进程中断后，下次启动会先恢复未提交事务。若恢复备份损坏或其他实例正在修改，停止读取并显示原因，不重新创建密码库。锁定仍会关闭敏感表单，后台操作结束不会自动解锁。

事务快照只含原有文件字节，不写入输入密码或解密后的秘密；其目的是进程中断恢复，不替代外部备份。新的gdp1代理密码也随主密码修改重包，失败与中断恢复沿相同事务处理。


### OTP 动态码

现代工作区工具栏的「OTP 管理器」（Ctrl+Shift+G）支持添加 otpauth URI 或 Base32 密钥、筛选、实时倒计时、复制、删除和 HOTP 下一码。Ctrl+Shift+N 添加、Ctrl+Shift+C 复制、Ctrl+Shift+H 推进 HOTP；删除和推进都先确认，复制不会隐式推进计数。两套界面共用生成、输入校验、64 位计数和存储源码。锁定关闭敏感窗口，重新打开时读取最新条目。

新保存的 OTP secret 使用主密码派生的 gdo2 认证加密；无主密码或加密/落盘失败不会回退明文，表单保存失败保持打开。旧明文/gdo1 解锁后可读，下次正常保存升级。修改主密码事务同时升级并重包这些格式，失败或中断按原事务恢复。损坏 JSON、错误密码或篡改密文会报错，不能以空列表覆盖。旧客户端无法解密 gdo2，共享数据目录的客户端应一起升级，降级前保留独立备份。

### 终端宏

现代工作区「宏管理」（Ctrl+Shift+M）支持录制、停止、保存、重开、导入/导出、删除和 1x/2x/4x 回放。在宏窗口中，Ctrl+Shift+R 启停录制、Ctrl+Shift+F 填写名称、Ctrl+S 保存、Enter 回放选中项、Ctrl+Shift+X 取消回放、Ctrl+Shift+I/E 导入/导出、Delete 删除。

录制源固定为开始时的终端实例（SSH、本地PTY、Telnet或串口）；回放目标固定为开始回放时的终端实例，切换标签不会改变目标。键盘、控制键和粘贴只在发送成功后记录。宏文件沿用 `<data-root>/macros/*.json` v1，两个宿主直接编译同一 MacroRecorder 和 MacroWorkflow；损坏文件不会执行，导入先校验并原子保存，覆盖和删除需要确认。

宏记录终端输入，可能包含密码，并以明文保存在本机；开始录制前会提示。回放先将完整输入交给既有危险命令确认，拒绝不发送。确认后和每个延迟后重新检查锁定、连接及原会话身份，取消/锁定/断开会停止后续输入；已发送的输入不能撤销。锁定或录制源断开会清除未保存录制，解锁不自动恢复。四类终端沿同一入口操作；设备锁定仍会释放连接，重新连接不会继承旧宏。本地和SSH解锁保留原会话，但旧宏不会继续。宏回放的成功输入会进入已开启的会话录制审计；自动协议回复保持可用且不会进入用户宏，回放期间手工输入不会交错。终端输出录制由独立录制中心提供。

原生专项验证：

```bash
xvfb-run -a dbus-run-session -- python3 tools/cross-platform-smoke/run.py --suite macros --evidence-dir /tmp/gdterm-macros
```

该套件使用操作系统键盘、剪贴板、文件选择器和隔离 SSH 服务；验证远端实际副作用、录制源/回放目标固定、危险命令拒绝，以及取消/锁定/断线后不发送后续命令。也纳入 `--suite all`。`--suite macros`同时运行SSH和本地/设备专项；只跑新增部分可用`--suite terminal-macros`，其中Telnet使用真实TCP，串口使用Unix PTY。

四类终端宏验证提交`673828e`已通过GitHub Actions `46666185754`全部五项及AppVeyor `55201612`（0.1.632）。本机与CI完整原生all均通过，包含实际录制文件重开回放、跨协议切签源固定、协议自动回复隔离、锁定/断线/取消和逐帧输入审计。三平台net8/net10各自共享断言为Linux 1365、Windows 1349、macOS 1363；经典Windows 1844条单测、128张像素和6格×78页矩阵通过。串口仍以Unix PTY为验证范围，不替代物理硬件验收；证据见`.codestable/changes/2026-12-01-desktop-terminal-macro-parity/`。


## 会话录制与文本日志

现代端「录制与日志」（Ctrl+Shift+Q）统一列出 `<data-root>/recordings/*.gtr` 和 `<data-root>/logs/terminal/*.log`。SSH、本地 PTY、Telnet/串口的终端工具条均有「录制会话」和「文本日志」按钮。录制中心的 Ctrl+Shift+R/Y 启停当前会话录制/日志，Ctrl+Shift+F 过滤，Ctrl+Shift+I/E 导入录制/导出，列表 Enter 播放或暂停、Delete 删除；Ctrl+Home 重播，Ctrl+End 跳到结尾。也可使用可见按钮和进度滑块，速度支持0.5/1/2/4/8倍。

会话录制保留GTR1格式的输入审计帧及输出帧，明文存储；开始前提示可能包含密码。播放只把输出交给独立本地VT引擎，输入帧不会发送到主机。暂停/变速/跳转由两宿主共用的 SessionPlayback 处理，跳转从头重建VT状态；它沿用v1起始网格，未增加动态窗口尺寸帧，也不是像素录像。

默认不录制、不写终端文本日志。连接「终端设置」中的自动文本日志为显式选择，沿用 autoLog 元数据；新连接时生效，当前会话可以手动停止。文本日志按真实换行拼接分块输出并去掉ANSI，预览最多展示末尾1MiB，导出保留完整文件。日志轮转只删除本会话超出上限的分段，不清理其他主机记录。经典端自动终端日志也使用 `data/logs/terminal`，已有根目录 `logs/terminal` 历史文件保留原处，经典日志查看器同时枚举两处。

录制固定于启录时的终端实例，切签不会迁移；锁定、自然断线和关闭终端都会收尾，解锁不自动续录。录制文件名唯一且用CreateNew创建；活跃文件停止后才能在现代录制中心播放、导出或删除。损坏帧恢复时显示跳过数，非法文件头或超过64MiB/20万帧/500×200网格上限的文件拒绝加载。达到写入上限会停止并提示，可新开一段录制。

验证命令：`xvfb-run -a dbus-run-session -- python3 tools/cross-platform-smoke/run.py --suite recordings --evidence-dir /tmp/gdterm-recordings`。专项使用真实键盘、剪贴板、原生文件选择器及SSH/本地PTY，并通过红/绿文字像素变化验证本地回放、暂停、重播和跳转；完整all包含此专项。平台能力仍按目标真机范围验收，Linux X11和CI结果不替代Win7、Wayland及macOS硬件。

本批验证提交`76d2a01`：GitHub Actions `46642345918`五项任务与AppVeyor `55200856`全部成功。三平台的net8/net10共享断言分别为Linux 1336、Windows 1320、macOS 1334；Windows经典1815条单测、10组UI冒烟、128张像素及6格×78页矩阵通过。原生完整all包含录制的15项行为；证据见`.codestable/changes/2026-12-01-desktop-session-recording/`。
