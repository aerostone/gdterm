---
doc_type: change
kind: feature
slug: 2026-11-30-desktop-session-workflows
status: accepted
mode: standard
summary: 现代端登录脚本、终端配置和运维工具界面接入同源服务
tags: [desktop, workflow, tools]
risk: {level: high, reasons: [cross_module, configuration, remote_commands]}
contract:
  include: [.gitignore, .github/workflows/ci.yml, .codestable/changes/2026-11-30-desktop-secure-workspace/**, desktop/**, src/Gdterm.Connections/**, src/Gdterm.Core/Models/TerminalProfile.cs, src/Gdterm.Core/L10n/L10n.cs, src/Gdterm.Terminal/Rendering/Vt/**, src/Gdterm.Terminal/TerminalBufferExport.cs, src/Gdterm.Terminal/TerminalSearchEngine.cs, src/Gdterm.Tools/**, src/Gdterm.Tunnel/SshHostKeyGuard.cs, src/Gdterm.Tests/**, tools/**, docs/CROSS-PLATFORM.md, .codestable/architecture/**, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-11-30-desktop-session-workflows/**]
  exclude: []
  preexisting_changes: [.codestable/compound/2026-11-29-explore-multihop-upload-gaps.md, .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md]
  baseline:
    git_head: 38095072e1307a8ff7b8f72f221a5ea78e426aff
    dirty_hashes:
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
  architecture_impact: update
  architecture_reason: 现代会话辅助窗口调用原脚本存储和工具服务，配置编排留在共享连接模块
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 迁移既有功能至跨平台界面
  requirement_refs: []
  context_refs:
    design: [desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs, src/Gdterm.Core/Models/TerminalProfile.cs]
    impl: [src/Gdterm.Connections/LogonScriptStore.cs, src/Gdterm.Tools/IToolModule.cs]
    accept: [tools/cross-platform-smoke/run.py, docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
---
# 现代会话工作流

## 目标与边界

沿用户已授权的全部迁移继续实施，无待确认选择。经典 net462/WinForms 与现代 net10/Avalonia 永久使用各自界面及同源业务。前一安全工作区已在独立工作树验收，Windows 双向互读与五个远端任务均通过；该结果不替代本包验证。Unix PTY、RDP 和平台真机验收继续属于平台适配阶段。

## 行为增量

- ADDED：现代登录脚本与步骤编辑、连接终端配置、六工具和缓冲快照窗口，调用同源服务。
- MODIFIED：配置与脚本落盘容错、取消清理、工具系统适配及派生 SFTP 主机身份继承。

## 设计与契约

1. 登录脚本管理及步骤编辑：复用 LogonScript/LogonStep/LogonScriptStore，独立模态草稿，取消不写盘，保存保留其他脚本，新增/修改/删除/启停/关联连接和 Send/Wait/Delay 顺序；执行继续经过同一 LogonScriptWorkflow/CommandGate。保存失败保持编辑，锁定关闭窗口。存储使用原格式并原子替换。
2. 每连接终端配置：ConnectionWorkspace 负责更新原 Metadata 和校验；界面呈现 TERM、编码、字体大小、回滚、光标样式与闪烁、右键/选中复制等。保留代理、跳板和凭据引用。新会话按原 TerminalProfile 生效，窗口渲染使用实际字体测量，不改变列计算规则。修复原 profile 转义与区域数字回读问题。
3. 工具面板：现代窗口直接使用六个既有工具服务及 SshNetRemoteSession；本地命令适配按 OS，远程工具明确绑定配置目标而非终端手动跳转后的 C。异步运行、重复提交保护、输出限制、停止及锁定/关闭清理。修改系统时间/证书/软件源先显示目标并确认，原共享服务仍校验参数。
4. 终端缓冲搜索及文本/HTML导出使用原服务，导出字段转义，快照与界面生命周期独立；不将缓冲导出描述成完整远端文件下载。

## 执行计划

- [x] S1：共享终端配置保存/回读边界和脚本存储原子性，保留经典契约。
- [x] S2：现代脚本管理/步骤编辑和终端配置表单、字体实测接线。
- [x] S3：现代工具及终端缓冲功能，锁定和关闭生命周期。
- [x] S4：真实窗口往返、共享/经典构建与发布验证、架构回写。

## 验收契约

- 保存/取消/删除脚本及步骤顺序可重开回读；真实 SSH 自动执行已保存脚本，锁定不继续发送。
- 终端设置可回读，不清空高级设置；字符串与数字不随区域设置损坏，字体改变后字符宽度与光标使用同一测量。
- 工具实际执行原服务，DNS/子网/端口/诊断至少有本地真实结果，远程只读操作通过测试 sshd；敏感变更取消不执行。
- 输入、远程操作、文件导出在异步选择器/确认返回后重验锁定和会话归属；错误不显示成功。
- 相关测试、两运行时构建、net462 清单及静态门退出 0。各 OS 未验范围据实记录。

## 执行证据

- 共享 net8/net10 各 730 条断言通过；net462 14 个独立工程编译通过（本机 Linux Roslyn，不称为 Windows 实测）。
- `tools/tool-session-smoke/run.py` 退出 0：真实 SSH 命令取消后不执行后续命令，原 SSH 保留；独立 SFTP 1MiB 字节往返及取消临时清理；沙箱 APT 新增/禁用/删除/备份，RPM 签名校验保留；NTP 使用所填服务器；PEM/DER 证书规范化、更新失败清理、PFX/个人证书拒绝。已接 CI。
- `/tmp/gdterm-workflows-native18/result.json` 为原生 X11 输入验证：设置保存/取消，脚本新建/步骤排序/编辑/启停/删除确认和取消，真实 SSH 自动脚本执行，DNS/子网/真实监听端口扫描，跨客户端剪贴板，系统变更取消，缓冲搜索/文本与 HTML 原生保存，以及锁定关闭敏感子窗口。仓内副本见 native-ui-result.json。
- X11 首次会话复制失败先复现；诊断发现框架 CLIPBOARD atom=0；启动适配后 xsel 和独立 Xlib 客户端均读取真实内容，临时诊断代码已移除。
- 人工查看六页原生截图，表单/按钮无重叠裁字；终端设置底部通过滚动可达。脚本刷新后保留选中及键盘焦点。
- i18n/层边界9反例/编码/L0/tokens/feature-map/sec-gate/14项许可回归退出 0。完整 all suite 在 `/tmp/gdterm-session-all2/result.json` 退出 0（包含终端块光标像素、SSH、凭据、SFTP、脚本和新会话界面）；linux-arm64 自包含发布退出 0，53组件/143许可文件及源码快照校验通过。


基线说明：原包创建时 snapshot 仅打印、未写入 frontmatter；继续执行发现此问题后，按已确认的两项原有未跟踪文件记录摘要，以仅含 CI 收尾的 3809507 为任务提交基点。其余当前代码均为本包进行中的改动，不列作 preexisting。

提交 9c5c140 后的原生导出 CI 发现第三方 VT 解析器对未知 OSC shell 标记吞掉后续输出。已在共享预处理器消费未知 OSC；新增 133/633/1337/3008 的 BEL/ST/拆包回归，删除临时测试内容跟踪，最终共享断言 797 条。修复提交 8b63868 / run 46482107108 的全部五个 CI 任务 success，包括原生工作流、经典 verify、三平台现代构建/契约/发布。

## 验收结果

会话辅助工作流的接口、行为、挂载点和持久化经本地与远端最终测试通过。架构已回写；需求未改变；路线图保留完整工作区未完成。平台真机缺口不被本切片结果替代。

命中项：跨界面复用配置/脚本/工具、安全生命周期与未知 OSC 边界。
留痕位置：`.codestable/architecture/ARCHITECTURE.md` 与 `docs/CROSS-PLATFORM.md`。
判定：非平凡变更，已记录共享职责和运行时边界；基线模式 off，无正式文档入队。

## 遗留事项

Win7 VM、Windows/macOS 真机与真实 IME 未验；高级路由/传输和旧库恢复由后续包继续，完整工作区尚未完成。
