---
doc_type: change
kind: feature
slug: 2026-11-30-desktop-connections
status: accepted
mode: standard
summary: 现代桌面增加共享连接配置管理和多标签 SSH 工作区
tags: [desktop, connections, cross-platform]
risk: {level: high, reasons: [shared_storage, new_ui_lifecycle, cross_module]}
contract:
  include: [.github/workflows/ci.yml, tools/pack-source.py, tools/check-encoding.py, desktop/Gdterm.Desktop/**, desktop/Gdterm.Shared/Gdterm.Shared.csproj, src/Gdterm.Connections/**, src/Gdterm.UI/Program.cs, src/Gdterm.Core/L10n/L10n.cs, src/Gdterm.Tests/Connections/**, src/Gdterm.Tests/Gdterm.Tests.csproj, src/Gdterm.Tests/Program.cs, tools/zmodem-smoke/**, tools/cross-platform-smoke/**, docs/CROSS-PLATFORM.md, .codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-11-30-desktop-connections/**]
  exclude: []
  preexisting_changes: [.codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  architecture_impact: update
  architecture_reason: 现代连接工作区直接使用原存储与导入器，新增独立会话标签生命周期；主机字段编解码移到连接模块共用
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 落实跨平台既有连接能力；完整凭据与 SFTP 工作区仍由路线图后续批次交付
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Connections/ConnectionStoreJson.cs, desktop/Gdterm.Desktop/Workspace/SshPane.cs]
    impl: [src/Gdterm.Connections/ExternalFormatImporter.cs, desktop/Gdterm.Desktop/Program.cs]
    accept: [tools/cross-platform-smoke/run.py, docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: 0c41cdfc5b8d09cc8530b3c47d2075d96bcb0915
    dirty_hashes:
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 现代连接与多标签工作区

## 目标与边界

来自用户“先整理提交推送，然后继续进行多操作系统适配”的授权，沿 desktop-workspace 路线推进首个完整功能切片：连接分组树、搜索、新建编辑删除、原生和外部配置导入导出、多标签 SSH 生命周期。默认方案按此前“推荐值不用询问”授权推进。此切片完成后 desktop-workspace 仍为 in-progress。
KeePass/主密码锁定、SFTP 页面和自动跳板在后续切片实现；已探测旧 KeePassLib 在现代运行时 TypeLoadException，不直接接一个不能工作的凭据页面。导入的高级配置保留，不支持的连接明确提示，不能忽略跳板而改为直连。Windows 经典功能不变。

## 行为增量

- ADDED：现代端默认显示工作区；分组树、搜索、连接 CRUD 和取消，空态有可操作入口。
- ADDED：原生 JSON / Xshell / MobaXterm / WindTerm 导入先预览确认，合并时不覆盖已有条目，重复项跳过；导出使用同一存储格式且不导出登录及代理密码（原库值不变）。
- ADDED：每个 SSH 标签有独立终端、CommandGate、连接和传输状态；切换不串数据，关闭一页不关闭其他页，活动会话关闭需确认。
- MODIFIED：gdh1 主机字段编解码从经典入口抽至连接模块，两个入口同源；已有 gdh2 可在共享 API 传主密码读取，现代未解锁时拒绝修改/连接不透明字段。

## 设计与契约

### 术语与现状

ConnectionConfig 是连接配置唯一模型；ConnectionStoreJson 是落盘格式唯一实现；GroupNode 是已有分组结构。工作区是现代界面组合根，会话页持有单个 SSH 连接而非新建协议实现。原 SshWindow 269 行混合 Window 生命周期与单会话视图，改为可挂入 TabControl 的 SshPane；SSH、VT、Transfer、安全策略不变。

### 名词与编排

```mermaid
flowchart LR
    W[WorkspaceWindow] --> C[ConnectionWorkspace]
    C --> J[ConnectionStoreJson / ExternalFormatImporter]
    W --> T[独立 SshPane 标签]
    T --> S[原 SSH / VT / Transfer / CommandGate]
```

连接保存：表单草稿 → 校验 → 原持久化 → 重读树；编辑只改表单声明字段，保留原凭据引用、跳板、代理、终端 Metadata。取消不写盘。导入先解析/校验/预览，确认后一次合并保存，不覆写同 ID；无效数据不导致部分保存。导出为独立副本，不修改原库。
会话：选择配置或快速连接 → 新标签 → 原后台 Connect → 终端；标签关闭先确认，再清理所属传输、视图和 SSH；连接期间关闭延迟到 Connect 完成释放，不与 SSH.NET Connect 竞争 Dispose。主窗关闭汇总确认并释放所有页面。主机密钥继续通过同一 HostKeyGuard，窗口结束默认拒绝。

### 复用与结构

无新增 NuGet 依赖；直接编译原 Connections 源码、同一测试。新增 UI 放 Workspace 子目录，避免 desktop 根目录进一步平铺。主机编码抽取先做行为不变验证，才接工作区。经典程序集仍用同一类型和 Compile 清单。双界面长期并存源于 Win7 与现代运行时不同生命周期，不删除经典入口。

### 挂载点与回退

Program 默认入口改为 WorkspaceWindow；左侧连接操作和搜索、右侧 TabControl、每标签关闭操作。数据根仍由 --data-dir 选择，connections.json 与经典便携数据兼容。删除新工作区并恢复 Program 即回退，配置没有迁移为第二种格式。

## 执行计划

- [x] S1：提取主机字段编解码，共享原连接存储/导入器，补同源回归和编译验证。
- [x] S2：共享连接工作区服务，覆盖编辑字段保留、取消、导入冲突去重、拒绝无效数据与导出回读。
- [x] S3：原生连接树、表单和多标签会话接线，保持原 SSH 和安全/传输验证通过。
- [x] S4：真实 Linux 窗口验证新增/编辑/取消/重开回读、分组/搜索/多标签/关闭，更新文档与路线图实际状态。

## 验收契约

1. 创建分组连接，重启后仍显示且关键字段不变；编辑取消不写盘，编辑提交保留元数据及凭据/跳板引用。
2. 旧 gdh1/plain 配置同样读取；gdh2 未解锁不以密文主机发起连接，原值不丢失。
3. 原生和三个外部格式解析复用原实现；取消导入不写盘，重复导入不重复添加，同 ID 不覆写，导出回读同值且无 password 字段。
4. 至少两个 SSH 标签分别可选，关闭当前标签后其他标签继续工作；取消关闭保留会话；主窗退出正常释放。
5. 空树、列表有数据、长连接名、错误输入和导入失败有明确反馈；按钮和页脚留白统一，窗口缩小时操作仍可达。
6. Linux 真实 X11 输入和布局验证，net8/net10 共享断言及经典 net462 编译通过；Windows/macOS 真机手感和 IME 保留未验证，不能由构建替代。

## 执行证据

- S1 RED：`/tmp/gdterm-workspace-s1-red.log`，缺 ConnectionHostProtection 编译失败；GREEN：两个 UI 改用同一编码，连接/外部导入回归通过。源代码仅移动规则，没有第二份解码实现。
- S2 RED：`/tmp/gdterm-workspace-s2-red.log`，缺 ConnectionWorkspace；高级设置去重反例 `/tmp/gdterm-workspace-dedup-red.log`，暴露只比较基础字段会错误丢弃配置；GREEN 改用原序列化器完整非 ID 数据。导出代理密码反例 `/tmp/gdterm-workspace-export-red.log` 先失败，修复为显式省略代理密码，原存储不变。
- S3 原生真实 Linux ARM64/X11：`/tmp/gdterm-workspace-native-16/result.json`，最终桌面及共享程序集 SHA256、截图和日志齐全，退出 0。新建/编辑/取消/重开编辑、原生文件选择器导入预览取消/确认、导出取消/回读、删除取消/确认、三标签创建关闭、长名称与搜索截图、最小尺寸滚动到连接按钮；两个真实 SSH 会话分别执行 marker，切页后第一个仍可执行，取消关闭不丢会话，关闭第二页后第一页面继续执行；主窗退出取消/确认及进程退出 0。原主机指纹拒绝后信任、Critical 1/3 取消、真彩/256色/宽字符后光标位置也通过。
- UI RED 的两个真实发现：创建后选中叶未获得焦点，TreeView Enter 被默认事件处理；均已修复并用真实键盘回归通过。一次 Xvfb 意外消失运行失败保留于 native-6，无成功 JSON；native-16 最终完整重跑通过。原生 GTK 选择器使用内部焦点子窗口，测试接纳实际后代焦点；独立 D-Bus 必须在 DISPLAY 设置后启动，并等待 portal 冷启动。真实导入回归另发现刷新后焦点丢失，已恢复到所选连接。
- CI 0c41cdf：三平台构建/契约/publish 均成功、Linux SSH 全套集成成功；经典 Windows MSBuild、单测、UI/matrix 均成功，最终静态编码门发现原始许可 BOM，按第三方原文字节豁免修复，57aa6b6 完整 CI 已全部通过（run 46352896801）；本批提交继续由同一矩阵验证。


## 验收结果

1. 连接新增、编辑保存/取消、重开树内编辑、搜索空态/长名称、删除取消/确认：真实 X11 操作通过；保存保留稳定 ID。共享回归验证凭据引用、终端元数据和跳板均不丢失。
2. gdh1/plain 同源往返，gdh2 未解锁/损坏值保留并拒绝误连：共享断言和 UI 接线核对通过。
3. 原生及三个外部格式复用原解析回归；实际原生导入取消不写盘、确认合并和原生导出取消/回读通过。元数据顺序去重及符号链接别名反例先失败（`/tmp/gdterm-workspace-canonical-red.log`），修复后通过；导出临时副本替换，省略代理密码，原库秘密保持。
4. 两个实际 SSH 会话分别执行命令、切页、关闭取消、关第二页后第一页面继续执行、主窗退出取消/确认：native-16 退出 0；危险命令取消后恢复输入、主机密钥拒绝/保存、真彩/256色/CJK及emoji后块光标像素通过。
5. 已查看最终有数据、重开编辑器、最小窗口滚动到底部及 SSH 截图；按钮有内外留白，长名称省略且有提示，最小窗可通过滚动/Tab 到达连接操作。错误输入实际不写盘；导入失败通过 Run 错误反馈且完整批次校验避免部分保存。
6. 最终 net8/net10 共享断言各 530 条，日志 `/tmp/gdterm-workspace-net8-final.log`、`/tmp/gdterm-workspace-net10-final.log`，退出 0；现代 build 退出 0；经典 csc 与 13 工程清单退出 0。编码/i18n/安全/差异门退出 0；许可证回归 12 项通过。最终自包含 publish/许可证/源码快照在 `/tmp/gdterm-workspace-publish-final` 核验。

接口、行为、结构和新旧源码复用符合本包。architecture 与 roadmap 按实际回写；requirement 无变化，baseline_mode=off，无需生成基线。完整 desktop-workspace 仍为 in-progress。

留痕判定：
命中项：跨模块配置共享、新 UI 生命周期、导出保护及原生验证工具链。
留痕位置：本 Change Package、architecture/ARCHITECTURE.md“现代连接工作区”、docs/CROSS-PLATFORM.md。
结论：非纯机械，已留痕；不新增重复 compound。

## 遗留事项

完整 desktop-workspace 的 KeePass/锁定、自动跳板和 SFTP 仍未完成；本包不把这些标成 done。

Windows/macOS 真机界面、Win7 VM、真实 IME/Wayland 本批未执行，不能用构建替代；外部三格式的 UI 选择器路径复用同一入口，本批以原解析测试验证格式，未逐个操作外部文件选择。

必跑 CI 夹具修正：原始 Tmds.DBus 许可自带 BOM 且按原文字节钉住；编码门将 licenses/third-party/ 视为第三方原文，仍要求有效 UTF-8，不改写上游文本。

后续远端 CI 兼容与依赖修复见 `changes/2026-11-30-desktop-ci-compat/change.md`，本包保留首次验收记录。
