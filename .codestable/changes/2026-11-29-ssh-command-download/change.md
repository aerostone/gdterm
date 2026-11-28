---
doc_type: change
kind: feature
slug: 2026-11-29-ssh-command-download
status: accepted
mode: standard
summary: 在最内层 SSH 主机运行 sz，沿当前交互会话接收完整文件到本机
tags: [ssh, zmodem, transfer]
risk:
  level: high
  reasons: [protocol_integrity, local_files, session_concurrency]
contract:
  include:
  - src/Gdterm.Terminal/Transfer/**
  - src/Gdterm.Terminal/TerminalSession.cs
  - src/Gdterm.Terminal/Gdterm.Terminal.csproj
  - src/Gdterm.UI/Controls/TerminalControl.cs
  - src/Gdterm.Core/L10n/L10n.cs
  - src/Gdterm.Tests/Terminal/ZmodemReceiverTests.cs
  - src/Gdterm.Tests/Ui/MainFormSmoke.cs
  - tools/zmodem-smoke/**
  - .github/workflows/ci.yml
  - docs/SSH-FILE-DOWNLOAD.md
  - .codestable/architecture/ARCHITECTURE.md
  - .codestable/changes/2026-11-29-ssh-command-download/**
  architecture_impact: update
  architecture_reason: 完善现有终端 ZMODEM 接收，并明确原始字节分流、接收状态与生命周期。
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 完成既有 SSH 文件传输能力；此前选区保存不满足用户本次要求。
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Terminal/Transfer/ZmodemReceiver.cs]
    impl: [src/Gdterm.Terminal/Transfer/ZmodemReceiver.cs, src/Gdterm.Terminal/TerminalSession.cs]
    accept: [src/Gdterm.Tests/Terminal/ZmodemReceiverTests.cs]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: []
  baseline:
    git_head: f65c9eea4469b2ee13d2c958279f986b118a3e5a
    dirty_hashes: {}
---

# SSH 命令下载完整文件

## 目标与边界

用户纠正：在 C 主机运行命令，将完整文件沿 C→B→A→客户端的当前交互 SSH 通道传回，不受终端屏幕或历史缓冲限制。沿用用户实现和提交/CI 授权。先完善既有标准 sz/ZMODEM 路径，目标主机需有 lrzsz 的 sz；无需客户端能直连 C，无需新增凭据或 SFTP 连接。tmux 等接管终端的程序可能拦截协议，明确要求在普通 SSH shell 中执行。此前选区保存保持独立用途。

## 设计与契约

现状：TerminalSession 已分流到 ZmodemReceiver，但协议只通过自编码帧测试；存在二进制帧前导、CRC 字节序、数据结束码、连续子包、偏移、EOF 应答、分包检测、文件覆盖与清理缺陷。UI 仅有 Ctrl+Shift+Z 手动接收。

变化：复用现有接收器，修正标准 ZHEX/ZBIN/ZBIN32、CRC16/32、转义、连续子包及握手；流式落盘，校验与偏移正确后才写，完成前临时文件，成功原子发布；同名保留两份，远端名称限制为本机安全基名，中止/断线删除临时文件。协议专属通道在字节解码前识别有效 ZRQINIT，跨分包保留检测前缀；等待本地目录确认期间不渲染传输数据；取消/超时/断线可清理，正常终端文本恢复。会话锁保护接收/选择目录/中止竞态；发送协议应答不作为 shell 命令。

UI 收到发送请求后在 UI 线程弹出本地目录选择，对当前会话身份复核；重复请求只出现一个对话框。右键提供接收与取消入口，原快捷键保留。接收期间阻止普通输入干扰；显示开始、进度、成功保存路径和错误。无需把远端内容当作命令执行。

终端源输出 → 原始字节分流/检测 → 本机目录确认 → 流式接收和 CRC/偏移校验 → 发布文件 → ZRINIT/ZFIN 完成 → 恢复 shell。取消/失败/断线 → 关闭临时文件并清理状态。关闭或移除接收入口即可回退，无配置迁移。

## 行为增量

- MODIFIED：C 主机运行 sz 文件后自动出现本机保存目录选择，下载完整文本或二进制文件；支持连续多文件与重复传输。
- MODIFIED：校验失败不报告成功、不发布损坏文件；不静默覆盖现有文件。
- ADDED：取消接收、接收超时/断线清理、右键入口、可见保存路径与基本进度。
- UNCHANGED：SSH 主连接、shell 状态和 SFTP 流程归属；无需输入 C 的额外凭据。

## 执行计划

- [x] S1：真实 lrzsz 对端建立失败证据，修复协议与文件生命周期，补分片/损坏/重传/文件安全测试。
- [x] S2：接入终端字节流、自动提示及取消，验证多次传输和断线恢复。
- [x] S3：通过隔离 SSH A→B→C 实传大文件并比较 SHA-256，补用户文档，构建及双 CI 验证、验收。

## 验证计划

本机使用发行版真实 lrzsz（解包至临时目录，不改系统安装），生产接收器与真实 sz 双向互操作；大于终端缓冲的多 MB 二进制、中文/空文件、多文件、单字节分包、损坏 CRC、偏移重传、取消和同名安全。隔离 sshd 与临时密钥验证手动交互两次跳转，不修改系统 sshd。Windows 保留已有构建/单测/UI 冒烟及矩阵；目录选择模态交互无法实测时明确边界。

## 执行证据

- RED：真实 lrzsz 0.12.21rc 对旧接收器运行 20 秒，`sz timed out: state=Ready, bytes=0`，退出码 1；确认并非只补入口即可。
- GREEN：`GDT_SZ=/tmp/gdterm-lrzsz/root/usr/bin/sz GDT_NUGET_SOURCE=/home/aerostone/.nuget/packages GDT_SSHD_SUDO=1 python3 tools/zmodem-smoke/run.py` 退出码 0。44 条断言；真实 CRC32 与 `sz -o` CRC16 均通过 4 MiB 二进制/UTF-8 文件/空文件；隔离三个 sshd 端点，经两次交互 SSH 跳转传输 5 MiB 文件，三文件 SHA-256 全一致；重复、同名、取消目录后 sender 退出与 shell 恢复、协议不渲染通过。
- S2 原始流回归 RED：初次实连传输后新增缓冲检查失败，SSH.NET 内部仍保留 6,693,120 字节。改为消费 ShellStream 读取队列后，GREEN：相同完整实连测试通过，残留 0 字节；避免整文件隐性堆在内存。
- S2 验证含有效/无效 ZRQINIT、每字节分片、连续子包、CRC 损坏与偏移重传、临时文件、取消/超时/断线清理、重复请求去重。窗口内右键入口/本地会话禁用断言已加入 Windows smoke；目录选择原生模态交互未在 Linux 实测，其事件与确认后接收调用链已通过实连测试。
- `bash tools/csc-check.sh`：389 源文件编译通过，13 工程文件清单一致（既存 5 个 warning）。i18n、编码、危险命令闸门、UI 静态门均通过。
- 架构按实际拆成 wire protocol / receiver / transfer lifecycle，保持 TerminalSession 会话边界；无新增运行时依赖。S3 远端 Windows 与打包 CI 结果见后续记录。

- 补充接收期输入验证：真实 sz 请求待确认时尝试 SendInput 和 Ctrl+C 原始字节，必须被拦截且文件完整；UI 在录入命令/宏之前也过滤接收期输入，避免记录未发出的字符。

- 最终实现提交 `ce575e5` 的 GitHub Actions [46202876075](https://github.com/aerostone/gdterm/actions/runs/46202876075) 全部 success：Windows Release build，1162 单测/0 失败，10 组 UI smoke/0 失败，DPI×字体×主题矩阵、性能/编码/UI/安全门及所有 SSH 集成通过。新右键接收/取消菜单与本地会话禁用断言均通过；真实 sz 的协议完整性和输入隔离检查在 Ubuntu CI 重现成功。

- AppVeyor [0.1.585](https://ci.appveyor.com/project/aerostone/gdterm/build/0.1.585)，build `55185983`，对应同一实现提交 `ce575e5`，最终 success，便携包构建/上传成功。

## 验收结果

- 场景 1：完整文件、批量、重复下载通过；隔离三 SSH 端点的两次交互跳转、真实 lrzsz、逐文件 SHA-256 为证据。目录确认调用链采用延迟确认模拟用户选择，Windows 原生模态点选的验证边界见下。
- 场景 2：CRC16/CRC32、逐字节分片、连续子包、CRC 失败不落盘、偏移重传、EOF、同名不覆盖和文件名约束通过。
- 场景 3：自动检测去重、取消选择后远端退出、部分文件取消/超时/断线清理、原始数据不进终端显示、输入隔离通过；接收/取消菜单的 Windows smoke 断言通过，进度/保存路径由实际传输输出检查。
- 场景 4：生产 TerminalSession 使用同一个 ShellStream；未增加 C 的凭据和直连/SFTP。现有跳板/SFTP/端口转发/多会话 CI 回归全部通过。
- 构建：本地源码编译 + 本次实现提交的 Windows Release 构建及 AppVeyor 打包全部通过；GitHub 1162 断言、10 组 UI smoke、6 组合×73 目标=438 矩阵 dump，失败 0。
- 架构已回写实际协议、接收器、生命周期/字节分流与 UI 边界。需求/roadmap 无需额外修改；未启用交付基线。
- 命中项：网络协议完整性、文件落盘生命周期、多跳终端交互、流式内存管理。
- 留痕位置：`.codestable/architecture/ARCHITECTURE.md` 的 SSH 命令文件下载章节；`docs/SSH-FILE-DOWNLOAD.md`。
- 非纯机械：真实 sz 互操作必须独立于自编码帧测试，ShellStream 事件消费者必须同时消费内部读取队列；已在架构与实连测试固化。

## 遗留事项

- 无阻断缺陷或失败检查。Windows 原生目录选择弹窗未做人工点选验收；目录确认后的完整链路及右键状态已有自动验证，此边界按原验证计划保留，不声称真人验收通过。
- 使用边界：最内层主机需要 sz/lrzsz；tmux/screen/过滤型堡垒机透传未承诺；单文件最大 4 GiB−1，未完成文件不跨断线续传。均已写入用户指南。
