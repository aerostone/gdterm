---
doc_type: change
kind: issue
slug: 2026-11-30-macos-transfer-paths
status: accepted
phase: analyzed
mode: standard
summary: 兼容 macOS 标准系统目录别名并保留传输符号链接防护
risk: {level: medium, reasons: [transfer_path_safety]}
contract:
  include: [src/Gdterm.Terminal/Transfer/SessionTransferFiles.cs, src/Gdterm.Tests/Terminal/SessionTransferTests.cs, .codestable/changes/2026-11-30-macos-transfer-paths/**, docs/CROSS-PLATFORM.md]
  exclude: []
  preexisting_changes: [.codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  architecture_impact: unchanged
  architecture_reason: 仅修复同一传输路径校验的 macOS 系统别名兼容
  architecture_refs: []
  requirement_impact: unchanged
  requirement_reason: 保持既有文件传输和符号链接拒绝语义
  requirement_refs: []
  context_refs:
    impl: [src/Gdterm.Terminal/Transfer/SessionTransferFiles.cs, src/Gdterm.Tests/Terminal/SessionTransferTests.cs]
    accept: [docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: decba4f6fc5e4beea39f1eb8a573b58d420c1e94
    dirty_hashes:
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# macOS 传输路径兼容

## 目标与边界

修复 macOS 标准系统别名导致正常传输失败；不放开任意符号链接，不改变经典 Windows 行为。

## 行为增量

- MODIFIED：macOS 的标准系统别名通过真实目标复核，用户创建的文件/目录链接继续拒绝。

## 设计与契约

### 根因与方案

远端 Actions 46349156365 / job 141618401311：net8 契约因系统 /var 符号链接异常退出 134，堆栈位于 SessionTransferFiles.NoLinks 和 SessionTransferTests.Run。macOS 的 /var、/tmp、/etc 是 /private 下系统目录的标准别名。只在 macOS 且实际链接目标等于对应 /private 路径时允许，继续校验真实目标所有祖先；其他链接一律拒绝。net462 行为不变。
用户已授权继续跨平台改造及修复 CI，不需要重复审批。

## 执行计划

- [x] S1：窄范围修复系统别名，增加普通目录链接和文件链接拒绝回归。
- [x] S2：net8/net10 断言、net462 编译；推送并核对 macOS 实际运行。

## 执行证据

RED：上述 macOS CI 日志保留在 /tmp/gdterm-macos-ci.log。
GREEN：net8/net10 均通过 357 项断言（新增普通文件/目录链接仍拒绝）；bash tools/csc-check.sh 退出 0，401 文件及 13 工程清单通过。macOS 由推送后 CI 验证。

## 验收结果

本地修复验证通过；实际 macOS 运行结果随后按同一提交 CI 记录。
命中项：OS 标准路径兼容和符号链接边界。
留痕位置：docs/CROSS-PLATFORM.md。
非纯机械改动。

## 遗留事项

无真实 macOS 桌面，CI 仅证明共享路径逻辑。
