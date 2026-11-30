---
doc_type: change
kind: issue
slug: 2026-11-30-desktop-ci-compat
status: accepted
phase: analyzed
mode: standard
summary: 修复 macOS 导出别名保护和原生 CI 窗口竞态并升级 D-Bus 安全补丁
risk: {level: high, reasons: [export_data_integrity, dependency_security]}
contract:
  include: [tools/package-licenses.py, tools/test-package-licenses.py, docs/CROSS-PLATFORM.md, src/Gdterm.Connections/ConnectionStoreJson.cs, src/Gdterm.Tests/Connections/ConnectionWorkspaceTests.cs, tools/cross-platform-smoke/run.py, .github/workflows/ci.yml, desktop/Gdterm.Desktop/Gdterm.Desktop.csproj, licenses/dependencies.json, licenses/README.md, .codestable/changes/2026-11-30-desktop-ci-compat/**, .codestable/changes/2026-11-30-desktop-connections/change.md]
  exclude: []
  preexisting_changes: [.codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  architecture_impact: unchanged
  architecture_reason: 保持既有导出禁止覆盖源库的语义，仅补齐路径规范化；框架同分支安全补丁不改变架构
  architecture_refs: []
  requirement_impact: unchanged
  requirement_reason: 不新增产品流程，修复已承诺行为的跨平台边界
  requirement_refs: []
  context_refs:
    impl: [src/Gdterm.Connections/ConnectionStoreJson.cs, tools/cross-platform-smoke/run.py, desktop/Gdterm.Desktop/Gdterm.Desktop.csproj]
    accept: [src/Gdterm.Tests/Connections/ConnectionWorkspaceTests.cs, docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: f9ce98530159b50f1450666308b2ff47d59e3891
    dirty_hashes:
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 现代桌面 CI 兼容修复

## 目标与边界

用户已授权继续跨平台适配、推送及处理 CI；修复 f9ce985 的实际失败，不变更产品范围，不需要再次审批。

## 行为增量

- MODIFIED：导出路径解析到稳定的实际路径，链接目标自身的祖先别名也被处理；环路/超限拒绝。
- MODIFIED：X11 测试只对明确的 Bad Window/Bad Drawable 关闭竞态有限重试；失去 DISPLAY 等其他错误继续失败。
- MODIFIED：显式使用已修复通告的 Tmds.DBus.Protocol 0.21.3，同步实际 NuGet nuspec 和原始许可校验。

## 设计与契约

### 已确认根因与修复
- macOS 共享回归失败：`ResolveLinkTarget` 返回的绝对目标仍可能有 `/var` 等目录别名。原路径比较未再次规范化而漏判，目录别名导出会触及原库。先在 Linux 加“链接目标含目录别名”反例，`/tmp/gdterm-workspace-nested-alias-red.log` 退出 1；修复为有限次数迭代到稳定路径，环路/超限失败关闭，再运行三平台同源回归。
- Linux 原生门失败：关闭新建弹窗时 `xwininfo -root -tree` 遍历已销毁窗口返回非零；截图及应用日志无崩溃。现在只对明确的 BadWindow 竞态最多重试三次，其他错误仍立即失败，并输出 stderr、上传 Xvfb 日志。
- CI restore 报 Tmds.DBus.Protocol/0.21.2 高危通告 GHSA-xrw6-gwf8-vvr9。通过 as-search 与 GitHub 官方 advisory API 确认同分支补丁 0.21.3，显式约束依赖；读取实际 NuGet nuspec 的源码提交，核对该提交 COPYING 与随包 MIT 原文逐字节相同，更新许可清单，不绕过漏洞或许可门。

本地 native-17 进一步捕获错误原文为 `Bad Drawable` / `Bad Window`，包含空格；重试匹配覆盖两种明确的销毁资源错误，其余错误不隐藏。macOS 根因的 Linux 等价反例已在改前复现。

### 验收契约

1. 文件链接、目录链接和链接目标祖先仍是别名时均拒绝导出覆盖源库，代理秘密保持；最终必须以 macOS CI 核验真实平台。
2. Linux 原生脚本完整通过且最终进程退出 0，包含真实选择器、多标签和 SSH；销毁资源竞态有限重试，死显示仍失败。
3. net8/net10 同源回归、经典编译和三平台构建/发布通过；不把构建代替 macOS/Windows 桌面真机验收。
4. 实际依赖恢复为 0.21.3，MIT 原文与新上游提交一致，许可证/对应源码门和自包含发布通过。

## 执行计划

- [x] S1：补链接目标父目录别名反例，固定点规范化；完善窗口竞态错误证据与有限重试。
- [x] S2：核实官方安全通告并升级同分支依赖，逐字节核对原始声明。
- [x] S3：重跑最终本地验证、推送并验证实际三平台 CI。

## 执行证据

- RED：Actions 46355271719 的 macOS job 141637795198，链接拒绝和原秘密保持断言失败；Linux job 141637794881 在弹窗关闭枚举时失败。日志 `/tmp/gdterm-workspace-ci-macos.log`、`/tmp/gdterm-workspace-ci-native.log`，真实 CI 截图包 `/tmp/gdterm-workspace-ci-native.zip`。
- RED：`/tmp/gdterm-workspace-nested-alias-red.log`，Linux 等价路径反例退出 1；native-17 复现销毁窗口的两种 X11 错误，非应用崩溃。
- GREEN：本地 net8/net10 531 断言、经典编译/13 工程清单通过；最终原生 `/tmp/gdterm-workspace-native-18/result.json` 与两个程序集哈希一致、完整实际窗口/双 SSH 流程退出 0；安全补丁后的自包含发布、36 组件/94 许可和对应源码检查退出 0。远端结果继续补录。
- 安全证据：as-search 结果 `/tmp/gdterm-dbus-advisory-search.json`；官方 API `/tmp/gdterm-dbus-official-advisory.json` 证实 0.21.3 为 0.21 分支修复。实际 NuGet nuspec 源提交的 COPYING 与 `licenses/third-party/Tmds.DBus.txt` 字节相同；未改写或豁免许可。
- f9e4dd2 远端 macOS、Linux、Windows 的现代矩阵均通过，原生门继续发现选择器后端差异：CI 的确认按钮为 Select，本地为 Open，固定 Alt+O 不会提交。截图 `/tmp/gdterm-ci-native-2-evidence/cross-platform-smoke-evidence/workspace-failure.png`；改为 Enter 提交，路径自动补全吞首个 Enter 时等待后再激活，最多三次，不依赖语言或助记键。

## 验收结果

最终验收通过：

1. macOS/Windows/Linux 同源 net8/net10 契约、构建、自包含发布、许可及源码门，Actions run 46361867199（代码提交 2f5568c）全部通过。macOS 实际链接别名与源库秘密保持回归通过。
2. 同提交 Linux 原生窗口、SSH 跳板、SFTP、端口转发、多会话命令及 ZMODEM 三跳下载全通过；最终原生测试还保留创建/取消/编辑/导入预览取消与确认/导出/删除/重开、双独立 SSH、活动关闭取消、危险确认拒绝和光标像素验证。实际 CI 的选择器重映射和本地路径回读均通过。
3. Windows 经典 Actions verify 全通过；AppVeyor 0.1.601 / build 55191033success：1211 单测/10 UI 冒烟、静态门、FreeRDP/ILRepack绿色打包通过，许可证20组件54文件及对应源码快照检查通过。绿色ZIP 22,453,695字节；原始空占位声明按字节保留。
4. 本地 net8/net10 531 条断言及 net462编译/13工程清单通过；安全补丁实际恢复0.21.3且不再出现该漏洞警告；许可证回归14项通过，未知空声明/主许可证缺失继续失败。最终 linux-arm64自包含发布36组件94文件及源码核验通过。

命中项：OS路径规范化、真实原生窗口测试、依赖安全及分发许可证契约。
留痕位置：本包、原连接工作区包、licenses/README.md、docs/CROSS-PLATFORM.md。
结论：非纯机械，已留痕；不新增重复compound。

## 遗留事项

Windows/macOS 真机 UI、Win7 VM、Wayland/IME 仍是路线图后续项；AppVeyor 状态单独监控，不以 GitHub 绿色冒充其完成。

- 选择器提交修正后 native-19 完整通过（退出 0），保留与 native-18 同一实际构建的双程序集哈希及全部场景，未减少验证。

- d8f352a 远端首次导入已进入预览，第二次 portal 重映射时 GTK 报 WIDGET_REALIZED_FOR_EVENT，截图证明实际路径框仍为空。`fill_file_picker_path` 通过唯一剪贴板哨兵及 Ctrl+C 回读真实输入，确认完全一致才提交；有限重试，不接受前次剪贴板残留。新增 xsel 仅为测试环境依赖，更新 CI/操作说明。

- 路径回读保护后 native-20 全场景退出 0，真实文件导入导出及两次选择器打开通过；没有减少原有断言或场景。

- AppVeyor 0.1.600（同一8a5ddc9）编译、1211单测、10项UI及静态门通过，打包拒绝上游空版权占位文件。下载官方 FreeRDP 2.11.7 release ZIP 并匹配 build-freerdp.ps1 固定 SHA，确认唯一空声明为 packaging/deb/freerdp-nightly/copyright。新增保留原始空文件及真实主许可/其他空声明仍拒绝回归；RED `/tmp/gdterm-empty-native-notice-red.log` 退出 1。仅精确该路径且实际为0字节可保留，其他校验不变。

- 空占位文件修正后许可证回归14项退出0，并用官方源码ZIP实际6个声明文件重建FreeRDP声明目录做打包/校验（36组件101文件）通过；OpenSSL使用本机发行版版权文件，仅作本地复现，最终Windows构建声明仍需AppVeyor实际产物验证。
