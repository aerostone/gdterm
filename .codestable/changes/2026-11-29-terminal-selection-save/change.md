---
doc_type: change
kind: feature
slug: 2026-11-29-terminal-selection-save
status: accepted
mode: standard
summary: 将交互终端选中的文字保存为本机 UTF-8 文件，支持手动多次 SSH 跳转后的输出
tags: [terminal, ssh, export, ui]
risk:
  level: low
  reasons: []
contract:
  include:
  - src/Gdterm.UI/Controls/TerminalControl.cs
  - src/Gdterm.Core/L10n/L10n.cs
  - src/Gdterm.Terminal/Rendering/CellGdiRenderer.cs
  - src/Gdterm.Tests/Terminal/TerminalSelectionTests.cs
  - src/Gdterm.Tests/Ui/MainFormSmoke.cs
  - .codestable/architecture/ARCHITECTURE.md
  - .codestable/changes/2026-11-29-terminal-selection-save/**
  architecture_impact: update
  architecture_reason: 记录终端选区本地保存入口及其与整个缓冲导出的边界；不改变模块依赖。
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 在既有终端文字操作能力内增加本地保存方式。
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.UI/Controls/TerminalControl.cs, src/Gdterm.Terminal/TerminalBufferExport.cs]
    impl: [src/Gdterm.UI/Controls/TerminalControl.cs, src/Gdterm.Tests/Terminal/TerminalSelectionTests.cs]
    accept: [src/Gdterm.Tests/Ui/MainFormSmoke.cs]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: []
  baseline:
    git_head: f43ff3f2132c602b33fdee4f01bfde571fd9296d
    dirty_hashes: {}
---

# 终端选中文字保存到本机

## 目标与边界

用户已要求实现：交互 SSH 从 A 跳到 B 再到 C 后，把 cat 等命令输出的文字保存到客户端机器。本次以显式选区指定保存范围；属于授权范围内的终端操作扩展，无需额外远端连接。按本轮实现授权推进设计、代码和验证，沿用此前提交推送及 CI 闭环授权。

选中文本指渲染器 GetSelection 的文字；导出缓冲指现有整个近期输出导出。保存的是已渲染的文本，不承诺远程原文件逐字节一致，不包含已淘汰的历史，不提供二进制下载。无新增配置、传输协议或远端命令。

## 设计与契约

现状：TerminalControl 负责选区和终端右键菜单；TerminalBufferExport.SaveToFile 已提供 UTF-8 本地写入；SessionRecordingCoordinator 提供整体缓冲导出。

变化：在复制附近增加“保存选中文本到本机…”；无选区禁用，有选区可用，不依赖连接状态。点击时取得选区快照，再用 SaveFileDialog 选择路径，确认后保存该快照；取消不写文件，覆盖已有文件由原生对话框确认，成功和失败均有反馈。沿用现有类型与归属，无新依赖和公开接口。仅在原控件增加具体菜单处理，不扩大重构。

| 维度 | 现有导出缓冲 | 保存选中文本 |
|---|---|---|
| 输入/输出 | 整个近期输出，含导出头 | 明确选区的纯文字 |
| 状态 | 需要活动连接 | 保留选区即可，断线可用 |
| 持久化 | 本机所选文件 | 本机所选文件 |
| 权限/远程副作用 | 本机文件权限 | 本机文件权限，不访问远端 |
| 错误/重试 | 导出失败提示 | 保存失败提示，保留选区可重试 |

```mermaid
flowchart LR
  A[选中终端文字] --> B[右键保存选中文本]
  B --> C[快照选区]
  C --> D[本机保存对话框]
  D -->|取消| E[结束]
  D -->|确认| F[UTF-8 写入]
  F --> G[成功或失败提示]
```

卸载：移除该菜单项和处理方法即可，不存在配置或迁移残留。

## 行为增量

- ADDED：多跳 SSH 后的选中文字可经右键保存至本机 UTF-8 文件，不附加主机信息、提示符或导出头。
- ADDED：无选区禁用；已有选区在断线后仍可保存；取消不写入；写入失败可见。
- UNCHANGED：现有复制、粘贴、整体缓冲导出和远程输入路径保持原语义。
- MODIFIED：清屏同时清除渲染器选区状态，避免清屏后残留空白选区让保存入口错误启用。

## 执行计划

- [x] S1：新增菜单与快照保存处理、中英文文案，复用现有写文件方法。
- [x] S2：回归选区中文/多行保存及实际菜单启用状态；运行编译与相关静态门、Windows CI；回写证据。

## 验证计划

现有 TerminalSelectionTests 验证选区边界；扩展为选区→UTF-8 文件→读回，确保只有选择的内容且保留空行。MainFormSmoke 检查实际菜单无选区禁用/有选区启用/断线后可用。原生保存对话框取消与覆盖语义沿用平台能力，静态核对路径；未执行的 OS 输入与远程 A→B→C 实机操作如实标为未覆盖。此变更是低风险局部菜单操作，使用有意义的行为回归，不为几行 UI 接线搭建替身框架或宣称严格 TDD。

本机执行 csc-check、编码、i18n、安全门和 UI 静态门；Windows CI 执行原生构建和已有测试套件。

## 执行证据

- bash tools/csc-check.sh：退出 0，387 个源码编译无错误，13 个工程 Compile 清单通过；仅有既存编译警告。
- tools/check-i18n.py、check-encoding.py、check-sec-gate.py、ui-ux-lint.py：均退出 0，无新增违规。
- git diff --check：退出 0。
- 新增生产调用路径回归：TerminalSelectionTests 的 UTF-8 中文、空行、缩进、范围及覆盖写入断言；MainFormSmoke 的无选区/有选区/断线/清屏后菜单状态检查，待 Windows CI 实际执行。
- 本轮沿用低风险行为回归，不声明严格 TDD；test-impact 扫描未识别现有测试，已按实际引用补查 TerminalSelectionTests 与 MainFormSmoke。
- 首轮 CI 1130 项单测通过；UI 冒烟的全选前置条件失败：MainFormSmoke 刻意锁定主窗，隐藏终端的绘制快照尚未刷新，不能依赖本地 shell 启动文字。修正测试为向实际 VT 渲染器输入固定中文样本并同步快照后验证菜单；没有更改业务行为或放宽断言。
- 第二轮 GitHub/AppVeyor 均证实有选区启用、断线后可用通过，清屏后禁用失败（RED）。根因是 CellGdiRenderer.Clear 未重置 _hasSelection，空白多行选区仍返回换行；将该文件纳入最小修复范围，清屏时同步清除选区，并补上 GetSelection 为空的直接断言。

## 验收结果

业务与回归测试最终提交：12d36e6。
- [GitHub Actions 46197934166](https://github.com/aerostone/gdterm/actions/runs/46197934166)：verify 与 ssh-jump 均 success；Windows 原生构建、1130 项单测、10 组 UI 冒烟、布局树、像素基线、DPI/字体/主题矩阵、渲染性能和静态门全部通过。
- [AppVeyor 0.1.583](https://ci.appveyor.com/project/aerostone/gdterm/builds/55185852)：success，commitId 与上述业务提交一致。
- 实际菜单状态证据：无选区禁用、固定中文输出可选、有选区启用、断线后仍可用、清屏移除选区及恢复禁用，均在 Windows 上通过；选区写入 UTF-8 往返验证中文、空行、缩进、范围与覆盖写入。
- 静态复核：点击时先快照选区，再打开本机路径选择；取消在写文件前返回；覆盖确认已启用；错误反馈保留；不发送远程命令，不改剪贴板，不附加导出头。
- 架构已记录入口、复用路径与文本保存边界；能力愿景不变，无需求/roadmap 回写；baseline_mode 为 off。

沉淀检查：
命中项：交互多跳的本地选区保存边界、清屏与选区生命周期。
留痕位置：.codestable/architecture/ARCHITECTURE.md「终端选区本地保存（2026-11-29）」。
复用结论：保存前快照已渲染的选区即可脱离远端连接状态；清屏必须同时重置选区。

## 遗留事项

无阻断问题。当前保存的是终端已渲染且仍可选中的文字，受换行/尾空白处理和历史缓冲范围影响，不能作为原文件逐字节下载。没有在用户自己的 A→B→C 主机链上实测；该路径不参与本地保存逻辑。
原生保存对话框的实际鼠标/键盘取消、覆盖确认和失败提示未进行 OS 输入自动化；这些分支已经静态核对，使用现有 Windows SaveFileDialog 与文件写入能力。界面自动化证明菜单状态和渲染文本，不宣称完整鼠标操作或像素审美验收。

accept converge 退出 0，failures 与 remediation 均为空，结论 accepted。
