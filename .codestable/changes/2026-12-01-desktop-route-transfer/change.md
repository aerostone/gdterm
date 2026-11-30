---
doc_type: change
kind: feature
slug: 2026-12-01-desktop-route-transfer
status: accepted
mode: standard
summary: 现代端高级 SSH 路由和当前会话完整传输表单
tags: [desktop, ssh, transfer]
risk: {level: high, reasons: [credentials, remote_commands, cross_module]}
contract:
  include: [.github/workflows/ci.yml, src/Gdterm.UI/Program.cs, src/Gdterm.UI/Forms/KeePassUnlockForm.cs, src/Gdterm.KeePass/**, src/Gdterm.Terminal/**, desktop/**, src/Gdterm.Connections/**, src/Gdterm.Tests/**, src/Gdterm.Core/L10n/L10n.cs, src/Gdterm.Application/**, src/Gdterm.Security/**, tools/**, docs/CROSS-PLATFORM.md, .codestable/architecture/**, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-01-desktop-route-transfer/**, .codestable/changes/2026-11-30-desktop-session-workflows/**]
  exclude: []
  architecture_impact: update
  architecture_reason: 现代高级连接与传输表单使用同源连接模型和当前会话传输；恢复配置区分旧库验证和新密码创建
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 迁移已经存在的连接路由和完整传输能力
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Core/Models/ConnectionConfig.cs, src/Gdterm.UI/Controls/SessionTransferDialog.cs]
    impl: [src/Gdterm.Connections/ConnectionWorkspace.cs, desktop/Gdterm.Desktop/Workspace/SshPane.cs]
    accept: [tools/cross-platform-smoke/run.py, tools/zmodem-smoke/run.py]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: [.codestable/compound/2026-11-29-explore-multihop-upload-gaps.md, .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md]
  baseline:
    git_head: 9c5c140a676b6ee1075f07e4e1332c51c5f20a64
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 现代 SSH 路由与传输

## 目标与边界

用户已授权按推荐值连续完成，不再询问常规实现选择。沿原 ConnectionConfig/JumpChainConfig/ProxyConfig 和 SessionTransferRequest 演进；业务不复制到 Avalonia。上包已提交 9c5c140，远端 CI 和本地完整原生回归并行进行，本包不提前替其验收。

## 行为增量

- ADDED：现代 SSH 高级连接可编辑有序跳板、凭据引用和代理，保存/取消往返；代理字段沿现有同源存储格式，旧混淆字段不视作加密保障。
- ADDED：当前 SSH 会话上传文件及目录、下载文件或目录、保存命令完整输出的表单；单次 sudo、终端验证 sudo、暂停和取消入口。
- MODIFIED：经典及现代已有密码库缺主密码哈希配置时，验证旧库成功后可恢复配置；不把弱旧密码当作新密码创建，也不允许新密码接管已有库。

## 设计与契约

1. 高级路由独立折叠/子窗口草稿，ConnectionWorkspace 负责校验、原子保存和保持其他字段。跳板列表选择已有密码/私钥凭据；管理入口使用现有凭据窗口，不在连接取消时隐式新建条目。跳板可添加、编辑、删除、上下移；已启用空链拒绝保存。代理 None/HTTP/SOCKS4/SOCKS5，地址/端口/用户名/密码按原字段；取消不写，外部未显示 Tunnel/Metadata 保留。
2. 完整传输沿唯一 TerminalSession.PrepareFileTransfer → LaunchCommand → RunAsync → FinishFileTransfer。选择器返回、确认返回后重验锁定/会话归属。命令先经 CommandGate，返回命令退出码与实际保存路径，失败不显示成功。目录上传不退化成多次单文件直连；当前会话可继续多跳/tmux/screen。
3. sudo 仅本次传输，认证入口返回终端发送 sudo -v，经同一闸门；不存 sudo 密码。暂停只对支持续传的文件操作保留部分文件，命令取消清理未完成输出。
4. 旧库恢复先调用原密码库验证流程，成功后才初始化哈希配置；新库继续强度校验。恢复后重启使用相同密码，错误密码不能落盘或解锁。此流程放在共享应用/安全边界，不由 UI 自行生成绕过凭据。

挂载点：连接编辑/路由入口、SshPane 传输工具栏、安全启动遮罩。撤回时可移除新界面接线，保留原同格式配置和传输服务；不迁移或删除旧库。

## 执行计划

- [x] R1：共享高级路由更新、校验、保留字段及安全恢复契约。
- [x] R2：现代代理/跳板草稿与完整传输表单，沿原会话和闸门执行。
- [x] R3：真实 UI 保存取消、SSH 自动跳板/当前会话传输与恢复场景，经典/共享回归及文档。

## 验收契约

- 路由增改删排序、代理保存重开及取消不写；非法空链/端口/凭据拒绝，其他设置不丢失。
- 使用保存的自动跳板真实 SSH 登录，终端与 SFTP 目标身份校验保留。
- 原生选择本地目录上传、远端文件/目录下载、命令 stdout+stderr 完整落盘与退出码，取消/锁定不继续执行。
- 缺哈希的已有弱密码库只可由旧密码恢复，错误密码拒绝且原文件不变；新库弱密码仍拒绝。
- 两运行时共享断言、net462 编译、原生专项、静态门通过。未有真机的平台明确保留未验。

设计校验退出 0。用户已授权全部实施与推荐值，无未决取舍，进入实现。

## 执行证据

- 共享 net8/net10 各 797 条断言退出 0（含两跳凭据、路由保留与显式清除、旧弱密码真实 KDBX 恢复、不支持 OSC 的 BEL/ST/拆包和首帧缓冲）。net462 14 工程编译退出 0；经典窗口关闭后异步异常不再访问已释放控件，重复点击不发起并行解锁。
- 最终代码前的完整原生回归 `/tmp/gdterm-route-all2/result.json` 通过全部场景；目录选择器修复专项 `/tmp/gdterm-picker-routes1/result.json` 退出 0，真实原生选择器取消/选择返回校验、两跳登录、空目录与文件字节往返、6000 行 stdout 和 stderr、退出码 7、取消不执行及锁定清理均通过。
- GTK 目录选择器原始失败停在最近使用的搜索视图；设置 SuggestedStartLocation 后使用浏览目录视图，路径输入、确认、返回值与实际传输连成闭环。相同起始目录策略接入 SFTP 同步和 ZMODEM 接收，保留每次 await 后的锁定/会话重验。
- CI 提交 8b63868 / run 46482107108 的 verify、ssh-jump 和 Windows/Linux/macOS 三个构建/契约/发布任务均 success。该 CI 证明 OSC 修复和上包会话工作流；本包新路由/恢复/选择器修改仍需自己的提交 CI。
- i18n、层边界9反例、编码、L0、tokens、feature-map、sec-gate 与14项许可回归已退出 0。此后仅选择器与关闭保护改动，继续运行最终构建、原生 all 与相应静态门。

## 遗留事项

代理密码仍沿旧 gdh1 混淆字段，不能视为安全加密；独立后续修复需确保两宿主和密码更改兼容。Win7 VM、Windows/macOS 真机、Wayland 与真实 IME 未在本机运行。平台 PTY/RDP 和未迁移工作区沿路线图继续，不由本切片代替。

最终回归：`dotnet build` 退出 0；`/tmp/gdterm-route-all3/result.json` 的 all suite 退出 0，含真实目录选择提交和全部旧场景。仓内证据见 `native-ui-result.json`。最终 i18n/分层/编码/L0/sec-gate 和 impl compliance 退出 0，等待提交后 CI 验收。

CI 修正：c7db335 / run 46533167478 的原生恢复场景因 ssh-jump 任务只构建桌面、未构建 net10 测试夹具而失败；Windows/Linux/macOS 现代矩阵已成功。增加原生测试前显式构建 ZmodemSmoke net10 夹具，并同步本机命令；待新 CI 结果，不将旧失败记为通过。

## 验收结果

实现与接口/行为/术语/挂载点一致。最终 e430f16 / CI run 46534150041 的五个任务（verify、ssh-jump、Windows/Linux/macOS 现代构建/契约/发布）全部 success。真实目录选择、两跳认证、完整命令输出、旧弱密码库恢复的 Linux CI 原生测试通过；本地证据和797条共享断言、经典编译共同覆盖同源边界。

命中项：跨宿主旧库恢复、路由草稿/持久化与当前会话完整传输。
留痕位置：`.codestable/architecture/ARCHITECTURE.md` 和 `docs/CROSS-PLATFORM.md`。
判定：非平凡改动，已记录当前接口与安全边界；baseline_mode=off，无正式基线入队。

Win7 VM、Windows/macOS 真机等未验范围继续保留；代理密码旧混淆格式不视为安全加密，后续另行修复。
