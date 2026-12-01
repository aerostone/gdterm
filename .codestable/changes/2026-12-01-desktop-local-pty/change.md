---
doc_type: change
kind: feature
slug: 2026-12-01-desktop-local-pty
status: accepted
mode: standard
summary: 现代桌面本地真实 PTY 与工作区异步锁定边界
risk: {level: high, reasons: [native_process, cross_module, session_lifecycle]}
tags: [desktop, pty, platform]
contract:
  include: [desktop/**, tools/**, licenses/**, THIRD-PARTY-NOTICES.md, .github/workflows/ci.yml, src/Gdterm.Core/L10n/L10n.cs, docs/CROSS-PLATFORM.md, .codestable/architecture/**, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-01-desktop-local-pty/**, .codestable/changes/2026-12-01-desktop-route-transfer/**]
  exclude: []
  architecture_impact: update
  architecture_reason: 原终端会话接口接入平台 PTY 适配，现代页边界支持真实第二种会话
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 迁移原本地终端能力，保留共用输入、安全和日志规则
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Terminal/ITerminalSession.cs, src/Gdterm.Terminal/LocalTerminalSession.cs]
    impl: [desktop/Gdterm.Desktop/TerminalView.cs, desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs]
    accept: [tools/cross-platform-smoke/run.py, .github/workflows/ci.yml]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: [.codestable/compound/2026-11-29-explore-multihop-upload-gaps.md, .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md]
  baseline:
    git_head: c7db3353858f69b0da022ff2c6c294606eada1f4
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 现代本地 PTY

## 目标与边界

用户已授权持续完成全部迁移及按推荐值选择，无待询问项。经典 Windows 后端继续 net462/ConPTY/winpty；现代使用 net10 系统适配，界面、终端模型与安全策略同源。上一包最终 e430f16 的五项 CI 已全部成功并单独验收。

## 行为增量

- ADDED：现代工作区的本地终端标签，使用真实 PTY、当前系统 shell、UTF-8 流式输出和窗口尺寸变化。
- MODIFIED：TerminalView 接受已有 ITerminalSession，使本地与 SSH 共用 VT/键鼠/光标/粘贴/危险命令/缓冲功能。页边界提取只包含已有生命周期；SSH 专属工具与传输保持绑定 SSH 实例。
- MODIFIED：工作区操作栏移到全宽顶部，最小窗口时连接树和导入导出不再被按钮挤压重叠。
- MODIFIED：工作区导入、导出、删除在异步选择或确认返回后重验关闭/锁定状态，阻止锁定后的写盘。

## 设计与契约

1. 新增 Gdterm.Platform（仅 net10），Porta.Pty 2.2.1 为真实系统 PTY 依赖，许可证 MIT，附带 Linux/macOS x64/arm64 native shim；Windows ConPTY 附件单独登记原始许可。已有 Windows P/Invoke 后端不能直接提供 Unix PTY，不能用普通管道冒充交互终端，不能在托管 fork 子进程中运行 .NET。系统适配实现既有 ITerminalSession，只负责进程/字节/尺寸/生命周期，安全和输入规则仍调用共享服务。
2. 本地标签显式本地主机，默认 shell 来自系统环境及安全回退；TERM=xterm-256color、COLORTERM=truecolor。输入保留控制字节，输出 Decoder 保留跨块多字节序列；关闭或启动失败清理进程和流，退出事件一次，关闭期间异步启动结果失效并释放。
3. 本地与 SSH 使用同一 TerminalView 和 DangerousCommandPrompt；现代页使用 ISessionPane 仅表达活动状态、锁定、聚焦、释放。实际第二种页面出现后才提取边界；工具箱通过 SSH 类型识别获取远端执行，本地页不伪造远端身份。锁定阻止本地输入，解锁保留原进程。
4. 挂载本地入口和 Ctrl+Shift+H；本地页提供重开、断开和缓冲搜索/导出，关闭活动页/退出沿同一确认。异步文件选择和确认返回后，锁定或关闭则放弃操作，不调用存储写方法。
5. 回退可移除本地入口及平台项目引用，不迁移已有连接数据；经典构建不引用新依赖。三 OS CI 增加真实 PTY 契约，Linux X11 增加本地终端原生操作；未有真机的平台不宣称界面验收。

## 执行计划

- [x] P1：平台 PTY 适配及真实进程/尺寸/控制字节/输出/退出回归，依赖与许可证检查。
- [x] P2：现代本地页、现有会话页边界与安全输入复用，异步锁定检查。
- [x] P3：Linux 真实窗口保存/取消/锁定/关闭，本地及三 OS CI 验证、文档与现状回写。

## 验收契约

- Unix stdin/stdout 为 tty，初始及 resize 后 stty 尺寸一致；控制 C 中断阻塞命令后可继续输入，UTF-8 分块输出不出现替换字符；正常退出最后输出不丢，退出通知一次。
- Windows CI 使用真实 ConPTY 验证命令、输出和关闭；Linux/macOS 使用默认系统 shell，平台包保留正确 native 资产和许可证。
- 原生本地页创建、命令实际执行、缓冲内容、锁定时输入拦截、解锁原进程继续及关闭确认取消/确定；SSH 回归不受影响。
- 导入/导出选择器及删除确认等待后重验状态；取消和锁定不得写盘。
- 经典构建、共享断言、现代构建、相关门禁与对应提交 CI 无失败；跨平台真机限制如实记录。

## 执行证据

- P1：平台工程和真实 PTY 契约已运行。`/tmp/gdterm-pty-smoke2.log` 首先复现忽略 SIGHUP 后关闭遗留 shell；进程树清理后 `/tmp/gdterm-pty-smoke3.log` 退出 0。缺失 shell 先前误报告已连接，启动前文件校验后拒绝。
- 普通 LF 回归 `/tmp/gdterm-pty-newlines-red.log` 修改前退出134，实测 Unix PTY 默认输出未启用 OPOST/ONLCR；在 exec 前恢复 stty 后 `/tmp/gdterm-pty-newlines-green.log` 退出0，并同时通过 tty、29x97→37x121、Ctrl+C、分块UTF-8、最后输出/退出码7与释放场景。应用 raw/TUI 字节流不由客户端改写。
- P2：现代 build 退出0。`/tmp/gdterm-local-native1/result.json` 通过原生本地页、真实命令和快照、导出取消/保存、窗口resize到PTY、锁定拦截/解锁原PID、关闭确认取消/确定及进程清理。后续截图发现小窗口左侧全局操作栏挤压导入导出；已改为全宽顶部，最终 all 回归继续验证。
- 导入导出原生选择器有OS模态性，向owner送锁快捷键被系统阻止（不冒称该路径覆盖）；独立 DesktopContracts 宿主只在测试进程调用真实 WorkspaceSecurity.Lock，产品无自动化参数/缩短闲时。`/tmp/gdterm-picker-lock1/result.json` 退出0：选择器等待期间锁定后，导出不写、导入不写且不继续确认、删除确认关闭且不删。测试宿主不在产品发布依赖图中。
- 两运行时共享各797断言退出0；14项许可回归退出0；linux-arm64 自包含 publish退出0并包含新原生库、两组件原始MIT声明及对应源码包。经典源码未改，e430f16 Windows verify已通过。
- 上包路由/完整传输恢复的最终e430f16 CI五项success，已在独立工作树验收和归档检查退出0，不用本包结果替代。
- 最终完整原生回归 `/tmp/gdterm-pty-all3/result.json` 的 all suite 退出0：SSH、私钥、两跳、SFTP、完整传输、旧库恢复、本地PTY和原生选择器锁定全部通过；仓内证据见 `native-ui-result.json`。人工查看本地页与最小窗口截图，普通换行、光标位置和操作栏留白正常。
- 最终真实PTY契约 `/tmp/gdterm-pty-final-platform.log` 退出0。实现门禁与共享/现代构建已通过；接下来以本包提交运行三OS CI，不能用上一包结果替代。
- f3521dd / run 46538745983：Linux矩阵成功；macOS的Ctrl+C夹具以分号命令列表是否中止判断中断，错误耦合不同shell的列表语义，改用 `sleep 20 && ...` 的成功标记并等待前台启动。Windows全部PTY断言已通过，但退出后的目录删除遇到异步作业进程清理；加入5秒上限的目录释放检查，超限仍失败，不能把断言全过视为命令成功。Linux同夹具 `/tmp/gdterm-pty-cross-shell.log` 退出0，下一提交再次核验两平台。

## 遗留事项

本地GUI目前由Linux X11验证；Windows/macOS界面、Wayland/真实IME等真机范围未验。RDP、其他协议/宏/日志/会话恢复等完整迁移仍未完成。代理密码仍沿旧混淆字段，后续单独处理同源密钥及密码更改兼容，不能称为加密保障。

## 验收结果

最终 dc50267 / CI run 46539415856 的 verify、ssh-jump、Windows/Linux/macOS 三个现代矩阵全部 success。三平台真实PTY、共享契约、构建、许可和自包含发布通过；Linux原生完整all suite含本地页与选择器锁定通过。此前f3521dd中两个失败均保留记录，未把取消任务当成功。

命中项：真实平台PTY、共享会话边界、异步锁定与原生窗口输入。
留痕位置：本包、architecture/ARCHITECTURE.md、docs/CROSS-PLATFORM.md及cross-platform路线图。
判定：非平凡改动，已留痕；后续安全事务包独立推进，不据此宣称全产品迁移完成。
