---
doc_type: change
kind: feature
slug: 2026-11-29-session-file-operations
status: accepted
mode: standard
summary: 当前多跳终端会话的双向文件目录传输、命令输出、权限提升、复用器兼容和校验续传
tags: [ssh, transfer, resume, tmux]
risk:
  level: high
  reasons: [remote_commands, file_integrity, privilege]
model_route:
  strategy: retain-high
  reason: 所有传输、权限与文件完整性逻辑由当前模型实施，不委派。
contract:
  include:
  - src/Gdterm.Terminal/**
  - src/Gdterm.UI/Controls/TerminalControl*
  - src/Gdterm.UI/Controls/SessionTransferDialog.cs
  - src/Gdterm.UI/Gdterm.UI.csproj
  - src/Gdterm.UI/Services/FormFontPolicy.cs
  - src/Gdterm.Core/L10n/L10n.cs
  - src/Gdterm.Tests/**
  - tools/zmodem-smoke/**
  - tools/ui-matrix-ratchet.txt
  - tools/ui-baseline/ui-smoke.json
  - .github/workflows/ci.yml
  - docs/SSH-FILE-DOWNLOAD.md
  - .codestable/architecture/ARCHITECTURE.md
  - .codestable/tools/ui-coverage-registry.txt
  - .codestable/changes/2026-11-29-session-file-operations/**
  - .codestable/roadmap/session-file-operations/**
  architecture_impact: update
  architecture_reason: 新增双向可续传的当前终端传输生命周期及其 UI 编排，沿用同一 ShellStream 和输入闸门。
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 完善既有 SSH 文件操作用户价值。
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Terminal/Transfer/ZmodemTransfer.cs]
    impl: [src/Gdterm.Terminal/TerminalSession.cs, tools/zmodem-smoke/SshRoundtrip.cs]
    accept: [tools/zmodem-smoke/SshRoundtrip.cs]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: [.codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  baseline:
    git_head: 94e56b8b81e799a937759ba96a08e97beb504bc8
    dirty_hashes:
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---

# 当前终端文件操作

## 目标与边界

用户明确要求上一轮列出的全部能力实现并验证，按推荐默认值推进，不再询问。授权涵盖方案选择、实现和验证；不得因代码存在或静态测试通过就宣称端到端完成。

## 设计与契约

现有 ZMODEM 接收限 32 位偏移，不能承载目录、远端命令输出流和跨断线持久状态。保留其已有兼容入口，新增 SessionFileTransfer 作为当前 ShellStream 的另一种互斥传输模式；同一会话不得同时传输或把键鼠输入混入协议。UI 仍经统一 DangerousCommandPrompt/TrySendInput 启动，命令输出原始命令单独接受危险检查。

采用随客户端嵌入的 Python 3.3+ 标准库 helper，分段内存投递，单条 shell 启动命令小于 4000 UTF-8 字节。helper 不落地工具文件；文件内容以有界帧传输。会话随机 nonce 防普通输出误触发；输出使用 OSC 帧，tmux/screen 使用 DCS 包裹，检测并恢复 tmux 窗口透传配置。输入是有界 Base64 行，绕开复用器快捷键；普通 shell、C 内 tmux 和 screen 必须真实测试。多层未知终端代理属于实测边界，不伪称任意环境支持。

生命周期：启动/可交互 sudo 验证 → helper 就绪 → 查询实际 hostname/user/cwd/权限 → 用户界面确认具体操作 → 请求 → 逐文件元信息/前缀 SHA-256/数据/完整 SHA-256/提交 → 完成或取消 → TTY/透传配置恢复。普通命令执行捕获 stdout+stderr 为本机文件，保留退出码，不以非零退出码冒充成功。取消须终止远端命令进程组。

文件目录传输使用清单和逐文件事务；保留空目录，拒绝链接及特殊文件、防路径穿越，目录深度/文件数/协议帧有界。默认保留同名成品；已完整匹配的文件可以跳过。文件长度/偏移用 64 位。传输临时文件固定关联源身份/路径/哈希，断线保留、重试验证前缀后续传，完整校验后才发布。主动取消清理当前未完成文件；提供暂停保留以便重连继续。源变化/前缀不匹配不会拼接出错误成品。

可选 sudo 通过单独按钮交给终端原生 sudo 验证，会话或宏录制开启时拒绝启动认证。helper 始终以普通用户执行，仅指定系统文件命令用 sudo -n，服从 sudoers。普通上传在目标目录创建临时文件，特权上传在用户私有暂存目录接收后由 tee/ln 在目标目录提交；受限文件下载先以 cat 创建临时快照，受限目录由 find 遍历后逐文件读取。默认不提权、不覆盖。sudo 模式不支持通用命令输出。

职责：Terminal/Transfer 管协议、helper、文件完整性；TerminalSession 管与 ZMODEM 的互斥和字节路由；TerminalControl 的 partial 管菜单、命令闸门、会话身份复核；SessionTransferDialog 管表单/进度/取消。不往 MainForm 堆业务。现有 sz 无 Python 下载保持可用；标准 rz 上传另提供兼容入口。

## 行为增量

- ADDED：当前会话多文件上传、目录双向传输及命令完整输出保存。
- ADDED：当前远端 hostname/user/cwd 展示和目标路径确认。
- ADDED：主动 sudo 文件操作、tmux/screen 透传及 TTY 恢复。
- ADDED：64 位偏移、SHA-256 完整校验、断线重试续传、暂停保留/取消清理。
- ADDED：客户端 ZMODEM sender 与远端 rz 兼容。
- UNCHANGED：原 sz 接收/免安装下载入口及 SFTP 独立连接语义。

## 执行计划

- [x] S1：双向协议、helper 引导、文件传输与完整性边界，测试先行。
- [x] S2：目录、输出、sudo、tmux/screen、校验续传，真实多跳测试。
- [x] S3：标准 rz sender 互操作及与会话输入互斥。
- [x] S4：用户入口、主机落点、进度和错误展示；布局与交互矩阵。
- [x] S5：完整构建、真实 SSH 回归、CI、文档和验收。

## 验证计划

生产 TerminalSession 经三个隔离 sshd 和 A→B→C 两次交互跳转：5 MiB 随机二进制、Unicode/空/特殊字符文件、目录/空目录、同名保护、传输中断后续传、源改变、SHA 损坏、路径穿越/链接拒绝、取消清理/TTY 恢复、命令输出超屏/非零退出/取消、sudo 读写、真实 tmux/screen、真实 rz。64 位偏移用稀疏文件及协议边界测试；不以完整读写超大文件代替必要边界。Windows UI 页登记及矩阵、构建、i18n、命令安全门和已有 ZMODEM 回归全通过才验收。

## 执行证据

2026-11-29：生产 TerminalSession 和真实三个 sshd、多次手动跳板已验证双向目录/空目录、Unicode/特殊字符、5 MiB 随机数据 SHA-256、同名保留、损坏前缀重传、暂停续传、断开 SSH 后重连并再次经过两次跳板续传、sudo 普通用户 helper 读写受限文件和目录、实际 rz/tmux/screen、2000 行 stdout/stderr 与非零退出码。新增源变化测试和超过 4 GiB 稀疏文件偏移验证通过。取消命令修复了 ACK 与取消帧合包后只等待 fd 的缓冲遗漏；连续三次检查进程回收和无成品发布，同时验证 TTY 与 tmux 选项恢复。无 Python 时明确失败后 shell 可继续使用。

本机 `bash tools/csc-check.sh`：398 个 C# 源文件与 13 个工程清单检查通过，5 项既有警告；i18n、sec-gate 和 ui-ux-lint 退出 0。完整真实 SSH 回归日志 `/tmp/gdterm-session-final.log`。Windows 的新增表单构造、真实布局、提交/取消字段往返和六格矩阵由后续本轮 CI 验证。

首次远端提交 b8c5935：AppVeyor 0.1.589 成功；GitHub run 46259934324 的 Linux 集成和 Windows 构建/单测/UI 冒烟成功，界面矩阵发现 14pt 长说明溢出。已按实际宽度测量换行行高、内容顶端自适应和滚动容器修正，并让 UI dumper 读取 AntdUI.Label.TextMultiLine，验证真正的换行高度。再次本地完整 SSH 回归 `/tmp/gdterm-session-final2.log` 退出 0，补测关闭 stdout 后仍运行的命令可取消回收；等待最终提交的 CI 重验。

第二轮 71bdbe9：三页传输说明已正常换行，Linux 全部通过；新的真实多行检查揭示既有 FitSingleLineLabel 高度没有计入 Padding 和显式换行，导致主机密钥说明/安全确认/健康卡片文字裁切。将此共享尺寸函数纳入最小修复范围，按文本高度加内边距托底；不放松门禁。传输窗取消 Shown 阶段重复 ClientSize 赋值，避免 AntdUI 非客户区偏移令页脚超出截图。

4eb417e：GitHub run 46264375801 的 Windows 界面矩阵 77 页 × 6 格、控件树、表单往返和 Linux 真实三跳测试通过；AppVeyor 0.1.591 通过。像素对比仅健康卡片和两个主机密钥提示因修正标签高度而变化。复核该次运行的截图，更新这 3 个既有指纹并新增 3 个传输页指纹。原始截图重跑 `python3 tools/ui-pixel-fingerprint.py`，125 张全部通过；阈值未变。

## 验收结果

最终实现与像素基线提交 **f4f0b12**：

- [GitHub Actions 46266936813](https://github.com/aerostone/gdterm/actions/runs/46266936813) 整体 success，verify 和 ssh-jump 两个 job 均 success，无失败步骤。
- [AppVeyor 0.1.592](https://ci.appveyor.com/project/aerostone/gdterm/build/0.1.592) 对应相同 commit，success，259 项制品。
- Windows `msbuild gdterm.sln`、单元测试（1177 passed / 0 failed）、真实窗体提交/取消、控件树、像素指纹、77 页 × 6 格 DPI/字体/主题矩阵及静态门全部通过。截图确认新增三个传输页、变更的主机密钥和健康卡片文字可见、按钮可达。矩阵同时断言传输按钮处于窗体可见客户区。
- Linux `python3 tools/zmodem-smoke/run.py` 在最终代码退出 0。三个隔离 sshd、A→B→C 手动跳转；二进制/中文/空文件和空目录双向、真实 rz 多文件、tmux/screen 双向、sudo 文件及目录、源变化、损坏前缀、4 GiB 以上稀疏偏移、真实断线重新跳转续传、取消确认、取消命令/关闭输出后取消、TTY/透传恢复、缺 Python 恢复全部覆盖。
- 架构现状和用户操作文档已更新；需求愿景未变，无正式 baseline 任务。

沉淀检查：命中项为当前通道独占、复用器逐帧 ACK、缓冲取消检查及临时文件提交。
留痕位置：`.codestable/architecture/ARCHITECTURE.md` 的 SSH 传输段及 `docs/SSH-FILE-DOWNLOAD.md`。
非纯机械：架构文档保留本次跨模块协议和生命周期依据，无额外重复经验条目。

## 遗留事项与验证边界

无阻断本包验收的失败。已验证 Linux 真实 SSH、tmux/screen 和 Windows 原生 UI/构建；不声称在所有 Python 3.3+ 历史解释器、所有 Unix、任意多层复用器或过滤协议的堡垒机上逐一实测。Python 3.3+ 是实现使用的 API 下限，不是全版本矩阵承诺。sudo 使用 GNU 文件命令且服从 sudoers；文件目录传输不保留归档权限/属主/时间戳；并发恶意替换目录路径不属于本协议的强隔离保证。上述边界已写入用户指南。
