---
doc_type: change
kind: feature
slug: 2026-11-29-portable-ssh-download
status: accepted
mode: standard
summary: 当前多跳 SSH 会话复用 sz 或内存运行 Python 3 发送器，实现免安装文件下载
tags: [ssh, zmodem, compatibility]
risk:
  level: high
  reasons: [remote_commands, protocol_integrity]
model_route:
  strategy: retain-high
  reason: 涉及远端命令与协议完整性，全部由当前模型实施验收，不下放。
contract:
  include:
  - src/Gdterm.Terminal/Transfer/**
  - src/Gdterm.Terminal/Gdterm.Terminal.csproj
  - src/Gdterm.UI/Controls/TerminalControl*
  - src/Gdterm.UI/Controls/TextPromptDialog.cs
  - src/Gdterm.UI/Gdterm.UI.csproj
  - src/Gdterm.Core/L10n/L10n.cs
  - src/Gdterm.Tests/Terminal/PortableDownloadTests.cs
  - src/Gdterm.Tests/Ui/MainFormSmoke.cs
  - src/Gdterm.Tests/Ui/UiPageCatalog.cs
  - src/Gdterm.Tests/Ui/UiMatrixSmoke.cs
  - src/Gdterm.Tests/Gdterm.Tests.csproj
  - src/Gdterm.Tests/Program.cs
  - tools/zmodem-smoke/**
  - tools/ui-matrix-ratchet.txt
  - docs/SSH-FILE-DOWNLOAD.md
  - .codestable/architecture/ARCHITECTURE.md
  - .codestable/tools/ui-coverage-registry.txt
  - .codestable/changes/2026-11-29-portable-ssh-download/**
  architecture_impact: update
  architecture_reason: 记录免安装发送入口与既有接收生命周期的共用关系。
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 完善已有 SSH 文件下载能力的远端兼容性。
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Terminal/Transfer/ZmodemTransfer.cs]
    impl: [src/Gdterm.Terminal/Transfer/ZmodemProtocol.cs, tools/zmodem-smoke/SshRoundtrip.cs]
    accept: [tools/zmodem-smoke/SshRoundtrip.cs]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: []
  baseline:
    git_head: 6fa9952dab445ea229fccf0d3350f1383f18128c
    dirty_hashes: {}
---

# 免安装 SSH 下载

## 目标与边界

用户已同意在 C 主机临时投递发送工具并考虑兼容，本包落实这一授权。沿当前 SSH A→B→C 会话传回完整文件，不直连 C、不要求 root 或外网。优先复用 C 的 sz；否则使用随客户端嵌入、自有源码的 Python 3 标准库发送脚本，在内存运行，不落地、不改配置和 PATH。免去 CPU 架构/动态库及临时目录 noexec 限制。C 至少需要 POSIX shell 和 sz 或 Python 3（含 termios/zlib）；不承诺纯 BusyBox 无两者、Windows shell、tmux/screen 过滤通道。此版本一次指定一个普通文件，4 GiB−1 上限继承接收器。

## 设计与契约

现状：ZmodemTransfer 统一所有接收状态、目录确认、超时、取消；TerminalControl 已有接收菜单。变化：独立 PortableDownloadCommand 生成安全的单行启动命令，受 UTF-8 字节长度限制避免 PTY 截断；remote path 是字面值，支持中文、空格、引号，拒绝控制字符，支持 ~/，不执行通配符或命令替换。使用 sh 子进程选择已有 sz 或 Python 3；脚本通过 gzip/base64 紧凑编码，解压后内存执行。只发送工具，不把文件转成终端可见文本。

入口 → 输入 C 文件路径（用户须回到空的普通 shell 提示符）→ 危险命令统一闸门/Programmatic 来源 → 同一 ShellStream 发送命令 → ZRQINIT → 原有目录选择/进度/完成/取消。新流程没有独立接收器或下载状态事实源；UI 模态输入结束后重新核验会话身份、连接与接收状态。已有 sz 仍可手工直接运行。失败发生在握手前则显示远端诊断并保持 shell；握手后以 ZMODEM 取消并恢复原 TTY 属性；未完成文件由既有接收器删除。

Python sender 有界流式读取、CRC16、偏移应答/有界重传、超时、接收取消、文件变化检测与 TTY finally 恢复。发送之前拒绝目录/FIFO/超大文件，不读整文件入内存。无安装制品或第三方许可证负担。移除菜单及 command/helper 资源即可卸载，无远端持久化。

结构评估：TerminalControl 大文件已有 partial 组织，新增编排放 TerminalControl.Download.cs，仅菜单挂载改主文件；Transfer 现有四个协议文件，新 command 与发送脚本同归文件传输，职责独立。不做范围外重构。

## 行为增量

- ADDED：右键免安装下载入口，C 有 sz 则直接用，无 sz 且有 Python 3 则内存运行发送器。
- ADDED：工具缺失、复用终端不支持、无文件权限、非法/过长路径有明确错误。
- UNCHANGED：目录确认、取消、输入隔离、同名保护、完整性校验由原 ZMODEM 接收层管理。

## 执行计划

- [x] S1：测试驱动生成安全启动命令与便携 sender；验证单行限制、引号、安全边界及实际协议互操作。
- [x] S2：接入右键和路径输入，复用统一命令闸门与接收提示，国际化/编译/UI 门通过。
- [x] S3：真实多跳验证已有 sz、无 sz、缺依赖、中文/特殊路径、取消/TTY 恢复，无远端落地；回写文档并验证双 CI。

## 验证计划

复用 tools/zmodem-smoke 的隔离三 sshd 与生产 TerminalSession。在 C 限定 PATH，确认不能发现 sz，5 MiB 二进制与文本/空文件 SHA-256 一致；通过相同生成器启动已有 sz 分支；取消目录/数据传输，校验 shell stty 复原、无 part 文件；缺工具与 FIFO 应及时拒绝。辅助单测检查嵌入资源、注入字符、控制字符及 UTF-8 命令长度；Windows build/smoke 和静态门验证入口。Linux 本机不能声称 Windows 原生弹窗人工点选通过；不同 CPU 的兼容来自 Python 标准库设计，硬件未实测须明确。

## 执行证据

- RED：PortableDownloadTests 首次编译失败（PortableDownloadCommand 未定义，CS0103）；随后加入 command、嵌入资源与 sender，通过 53 条协议/命令断言。
- GREEN：真实三 sshd、两次交互 SSH 跳转，C PATH 仅 sh/python3 且 command -v sz 失败；5 MiB 二进制、中文、空文件、含引号/命令替换符号的字面路径逐个 SHA-256 一致；仅 sz 无 Python 路径通过。未安装或联网下载任何 C 工具。
- 边界：选择目录取消、接收首块后取消均恢复 shell 且 stty -g 与传输前一致，无 part 文件；FIFO/目录/无权限/缺失/4 GiB 文件均拒绝且不触发接收；无工具、tmux 明确拒绝；普通 sh、~/ 与 - 开头路径通过。测试夹具首次切换 exec sh 连发命令导致后续行被旧 shell 缓冲丢弃，改为在新 shell 输出就绪标记后继续；该失败未当作通过。
- S2 编译：bash tools/csc-check.sh，392 源文件编译通过，13 工程 Compile 清单无问题；5 个既存 warning。i18n、安全闸门、编码与 UI L0 全通过。新增 partial 在 UI 覆盖清单登记；未在 Linux 人工操作 Windows 弹窗。
- 兼容补充：路径 basename 通过 os.fsencode 保留远端真实 UTF-8 字节，兼容 Python 旧版 ASCII locale；SIGTERM/HUP/INT 会通知接收器取消，finally 恢复 TTY。最终完整回归与 CI 见后续记录。
- 首轮实现 a26b9b7：AppVeyor 0.1.586 success，1171 单测/0 失败并完成便携包。GitHub 46225561371 的 SSH 集成 success、Windows 构建/单测/冒烟与 444 份几何检查通过，但矩阵总门失败：新增 portable-download 未加入 tools/ui-matrix-ratchet.txt（不是布局错误）。补登记，不修改布局规则或违规基线，重跑 CI。
- 截图独立复核 RED：首轮 Dark-d150-f14/portable-download.png 中两行说明不可见。JSON 标签高 31px、上下 Padding 24px，文字区仅 7px，实际文字约 27px。TextPromptDialog 的 FitSingleLineLabel 只托底行高，未包含 Padding；原通用输入场景也受影响。修正到父容器承担外留白、标签保留完整行高，输入也由父 Padding 留边，窗口按内容增高；给实际下载/通用输入矩阵补文本高度与字段边距断言。属于本入口复用控件的已确认缺陷，不扩大到其他控件。
- 最终实现 e7aee18：GitHub [46227365262](https://github.com/aerostone/gdterm/actions/runs/46227365262) 两个 jobs 全部 success；Windows Release build、1171 单测/0 失败、10 组 UI smoke/0 失败、74 页×6 组合=444 份显示矩阵全过，新增文本高度/字段边距断言通过；静态/性能/既有 SSH 集成全部通过。AppVeyor [0.1.588](https://ci.appveyor.com/project/aerostone/gdterm/build/0.1.588)（55186845，同一提交）success，便携包已产出。
- 从该次 GitHub CI 下载 ui-matrix/portable-download 的 PNG/JSON，复核 Dark-d100-f14 和 Dark-d150-f14：两行标签均完整可见，输入框与按钮保持外边距；不再以树检查绿灯代替截图判断。证据在 CI 的 ci-evidence 制品，本机取回目录 /tmp/gdterm-ci-e7aee18。

## 验收结果

- 已有 sz / 无 sz 有 Python 3 两条路径均从生产 TerminalSession，经 A→B→C 两次真实交互跳转传回；二进制、中文、空文件和特殊字符路径 SHA-256 一致。分别在本机 ARM64 与 GitHub Ubuntu x86_64 通过。无 C 侧下载或安装动作，Python 源码 5479 字节、gzip+Base64 约 2536 字节，嵌入程序集随包分发。
- 复用唯一 ZMODEM 接收器/生命周期；目录取消、数据中取消、同名保护、临时文件清理与 TTY 属性恢复通过。无工具、tmux、缺失文件、目录、FIFO、无权限及 4 GiB 文件准确拒绝；文件路径控制字符和单行 UTF-8 长度上限发送前校验。
- 用户入口通过实际表单矩阵与图片复核；菜单在本地终端禁用；中英文文案与统一 Programmatic 命令闸门通过静态和编译检查。下载、tab 重命名共用输入表单的文字高度/输入边距一并修复。
- 架构和用户指南已记录当前实现、依赖边界与测试路径；requirement/roadmap 不需额外修改；baseline_mode 为 off。
- 命中项：跨模块远端命令、协议完整性、临时执行生命周期、真实 UI 显示验证。
- 留痕位置：.codestable/architecture/ARCHITECTURE.md 的 SSH 命令文件下载章节，以及 docs/SSH-FILE-DOWNLOAD.md。
- 非纯机械：压缩启动命令必须受 PTY 字节上限约束，兼容性需真实多跳实传，Dock 标签的文字高度与外留白不能混用；上述约束已进入实现和回归。

## 遗留事项

- 无阻断失败检查。Windows 原生目录选择/输入弹窗未做真人键鼠操作验收；实际布局截图、菜单状态、生产确认后接收链路已自动验证。
- 未承诺所有 Python/Unix 版本、Windows C 主机、tmux/screen 透传、纯 BusyBox 且缺 sz/Python 环境。前两种已实测 CPU 环境不代表全平台兼容；使用边界已写入指南。
- 归档提交只更新本记录，以 [skip ci] 标识；已验证的最终源码与双 CI 对应 e7aee18，不用文档提交冒充新的源码运行证据。
