# 跨平台现代桌面（开发中）

当前现代端已具备连接管理、多标签和 SSH 终端工作流，完整工作区仍在迁移，尚未替换 Windows 产品。
Win7、Win10/11 的经典入口仍是 `gdterm.sln`（net462 / WinForms / AntdUI）。
现代入口位于 `desktop/`（Avalonia）。平台差异放在界面和系统适配中，SSH、VT、传输、安全判定共用 `src/` 中的实现。

## 共享范围

| 能力 | 共用实现 | 现代端现状 |
| --- | --- | --- |
| SSH 认证和会话 | SshSessionFactory、TerminalSession、SshConnectionInfoFactory | 主机、端口、用户名、密码/私钥及口令；支持在终端手动继续 SSH 跳转 |
| 主机密钥 | SshHostKeyGuard、KnownHostsStore、HostKeyVerifier | 拒绝、仅本次信任、信任并保存；已变更密钥展示旧指纹 |
| 终端模型 | VtTerminalEngine、XtermKeys、TerminalProfile、TerminalSelection、TerminalPasteContent | ANSI/真彩/256 色、宽字符列、光标、选区、剪贴板、滚轮、鼠标上报；平台渲染单独适配 |
| 危险命令 | CommandGate、DangerousCommandPrompt.Policy | 两个界面共用检测、审计、豁免和拒绝策略；确认次数来自同一决策 |
| 当前会话传输 | SessionFileTransfer、PortableDownloadCommand、ZMODEM 和原 Python 资源 | 选择本机文件上传、选择目录接收远端文件/目录、免安装单文件下载、sz/rz 请求与取消 |
| 连接工作区 | ConnectionStoreJson、ExternalFormatImporter、ConnectionWorkspace、ConnectionHostProtection | 分组树/搜索、新建编辑删除、原生和 Xshell/MobaXterm/WindTerm 导入、去重合并、导出；同格式重开回读 |
| 多标签 | 原 TerminalSession、独立 CommandGate、同一 AuditLogger | 独立 SSH/传输，关闭活动页或退出前确认；隐藏页保留输出并停止重绘定时器 |
| 数据和日志 | Core 模型、L10n、AuditLogger | 格式共用；现代端暂不保存登录凭据，也未挂接 KeePass 工作流 |

`desktop/Gdterm.Shared/Gdterm.Shared.csproj` 直接编译上述源码，未复制第二套协议和传输实现。
`tools/zmodem-smoke` 引用这个工程并执行旧端同一批测试源文件，避免只测一套临时实现。
旧端保持原程序集边界；共享确认策略文件保留原命名空间，但现代产物不引用 WinForms 程序集。

## 构建和运行

现代桌面端使用 .NET 10 LTS。共享源码工程同时提供 net8.0（现有跨平台测试宿主）和 net10.0（现代桌面）目标，CI 安装两个 SDK/runtime。
Win7 继续使用 net462；Avalonia/net10 不进入经典解决方案。

现代 `dotnet publish` 自动附带 GPL-3.0-or-later 项目许可、依赖原始声明和当前构建源码快照，
构建机需 Python 3.9+。自包含发布也会收集实际 .NET runtime 的第三方声明。
详细分发约定见 [LICENSING.md](LICENSING.md)；这不代表完整工作区已迁移或三平台已真机验收。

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
现代端目前没有主密码/闲时锁定和凭据库页面，不应当成已具备全部安全工作流的正式客户端。

## 验证

```sh
# 所有现代 OS 都可运行：共享 VT、配置、主机密钥、安全策略、传输等断言
dotnet run --project tools/zmodem-smoke -f net8.0 -- --contracts
dotnet run --project tools/zmodem-smoke -f net10.0 -- --contracts

# Linux 原生窗口：需要 Xvfb、Openbox、libxdo3、ImageMagick、
# x11-utils、xsel、Pillow、openssh-server、ssh-keygen、dbus-x11、xdg-desktop-portal-gtk、等宽字体与中文字体
xvfb-run -a dbus-run-session -- python3 tools/cross-platform-smoke/run.py --evidence-dir /tmp/gdterm-native-evidence

# 完整多跳传输：还需 sz、tmux、screen；可通过 GDT_SZ / GDT_SCREEN 指定路径
python3 tools/zmodem-smoke/run.py
# 改用现代桌面的 net10 目标验证传输
GDT_FRAMEWORK=net10.0 python3 tools/zmodem-smoke/run.py

# 经典目标在 Linux 上的编译/清单检查；不能代替 Windows MSBuild 和真机运行
bash tools/csc-check.sh
```

原生验证运行真实 Avalonia 窗口，通过 X11 键盘事件操作连接表单、树、原生导入导出选择器和标签。
验证新增/编辑/删除的确认与取消、重启回读、导入预览和导出文件，双 SSH 会话独立执行命令；
还验证主机密钥拒绝后再信任、危险确认取消后恢复输入以及正常关闭。隔离 sshd、临时密钥和测试文件会清理。
像素断言检查真彩、256 色和 `中A😀B` 后的块光标位置；只有所有断言成功才输出 `result.json`。
JSON 含测试构建 SHA256，截图和日志保留在证据目录。
这不是对所有字体、全部 Unicode 组合、所有终端应用的视觉保证。

CI 保留经典 Windows 验证任务，新增 Windows/Linux/macOS 现代构建及共享契约矩阵；
Linux 任务另跑原生窗口和多跳传输。配置矩阵不等于矩阵已在远端执行通过。

## 当前支持边界

| 平台/场景 | 本轮证据 |
| --- | --- |
| Linux ARM64 / X11 | 现代构建、原生窗口操作/像素、真实 SSH 与三跳传输已本地验证 |
| Win7 经典产品 | net462 API 编译与工程文件清单检查通过；本轮未运行 Win7 VM |
| Win10/11 经典与现代界面 | 保留经典工程，现代 CI 构建已配置；本轮未做真机界面验收 |
| macOS | CI 构建与核心契约已配置；本轮未做真机界面验收 |
| Wayland、真实中文输入法、不同 DPI/字体、opencode 全流程 | 尚未完成专项验收；IME 已接组合文本接口，不能用合成键盘测试代替真实输入法 |

现代端已接入连接树和多标签；仍待迁移凭据管理、SFTP 页面、锁定、设置、宏/日志页面等完整工作区。
Unix 本地 PTY、RDP、系统集成、安装/签名/升级由后续平台适配里程碑处理。
目录上传选择器、sudo/保存命令输出的完整传输表单、Sixel/Kitty 图像绘制等也尚未接入现代界面；
共享核心已支持的能力不等于界面入口已经齐全。
路线图见 `.codestable/roadmap/cross-platform/`。

macOS 文件传输只豁免实际指向对应 `/private` 目录的系统 `/var`、`/tmp`、`/etc` 别名，并继续检查真实祖先；传输子目录和文件中的其他符号链接仍拒绝。

## 连接工作区

默认进入连接树和多标签。工具栏可新建/编辑/删除 SSH 配置，分组用 `/` 表示层级。
`connections.json` 放在选定数据根；可直接指定经典端的 data 目录，或导出后导入。
登录密码和私钥在会话页输入，不写进连接配置；编辑会保留未显示的凭据引用、跳板、代理和终端设置。
只有经典 `gdh1` 混淆及明文可直接读取，旧 `gdh2` 字段尚未解锁时会拒绝编辑/连接，并保留原值。
自动跳板配置在本批现代端会明确提示未接入，不能默默直连；可使用经典端或终端内手动跳转。
导入先预览再合并，同 ID 不覆盖，完整配置相同的重复项跳过；元数据键顺序不影响去重，不同高级设置会保留。
非 SSH 配置可以存储、导出，但暂不由现代端打开。导出文件包含连接地址等配置，需自行保管。
导出不包含代理密码，不会覆盖当前连接库；现代端同时检查文件和目录的符号链接别名，已有导出文件通过临时副本替换。

快捷键：Ctrl+Shift+N 新建、Ctrl+Shift+T 快速连接、Ctrl+Shift+F 搜索、
Ctrl+Shift+I 导入、Ctrl+Shift+E 导出、Ctrl+Shift+W 关闭当前页、
Ctrl+Shift+PageUp/PageDown 切换标签；树内 Enter 打开、F2 编辑、Delete 删除。
每页独立会话与命令闸门，窗口共用安全规则和审计日志；取消关闭不影响现有会话。

后续凭据适配已有真实探测缺口：旧 KeePassLib 2.30 DLL 在 .NET 10 创建密码键时出现
`System.Security.Cryptography.ProtectedMemory` TypeLoadException，必须先适配并验证 kdbx 互读，不能仅增加页面宣称完成。
