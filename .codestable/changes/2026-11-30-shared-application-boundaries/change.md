---
doc_type: change
kind: feature
slug: 2026-11-30-shared-application-boundaries
status: accepted
mode: standard
summary: 提取共享应用流程并隔离经典界面与 Windows 系统能力
tags: [cross-platform, application, architecture]
risk: {level: high, reasons: [public_api, security, cross_module]}
roadmap: cross-platform
roadmap_item: shared-application-boundaries
contract:
  include: [src/Gdterm.Application/**, src/Gdterm.KeePass/**, src/Gdterm.Tools/**, src/Gdterm.UI/**, src/Gdterm.Tests/**, src/Gdterm.Terminal/LogonScriptEngine.cs, desktop/Gdterm.Shared/**, desktop/Gdterm.Desktop/Workspace/SshPane.cs, desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs, gdterm.sln, tools/check-layer-boundaries.py, tools/check-encoding.py, tools/zmodem-smoke/**, tools/cross-platform-smoke/run.py, .github/workflows/ci.yml, docs/CROSS-PLATFORM.md, .codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-11-30-shared-application-boundaries/**]
  exclude: []
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  architecture_impact: update
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 落实已授权的双界面共享业务目标，不改变各功能的产品能力边界
  context_refs:
    design: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md]
    impl: [src/Gdterm.UI/Services/LockStateCoordinator.cs, src/Gdterm.Tools/IToolModule.cs, src/Gdterm.KeePass/IKeePassService.cs]
    accept: [docs/CROSS-PLATFORM.md, tools/check-layer-boundaries.py]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: db60bca6ebd1113839680bc3c9275ef5c75f5060
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 共享应用层与平台边界

## 目标与边界

用户在架构审查后明确要求开始实施，授权按推荐方案推进。Win7 保留 net462/WinForms/AntdUI，现代 Windows/Linux/macOS 共用 net10/Avalonia。沿已有 cross-platform roadmap 增加本切片，不将完整工作区迁移或平台真机验收提前标为完成。

本切片解决三项审查债务：共享凭据与锁定/登录脚本流程、运维执行与面板分离、凭据库与 Windows 输入/RDP 凭据管理分离。现代端的完整 KeePass 页面、SFTP、Unix PTY 和发行切换继续由后续条目交付；本次不升级旧 KeePass 二进制或更改 kdbx 格式。

## 行为增量

- ADDED：无 UI 依赖的 Gdterm.Application，两个运行时直接使用同源应用规则和测试；结构检查加入日常验证。
- MODIFIED：经典 UI 只处理显示/线程调度；凭据优先级、锁定副作用和登录脚本规则由共享服务负责。异步解锁必须等待密码库结果，失败或期间再次锁定不得恢复会话。
- MODIFIED：IToolModule 仅代表执行能力和配置，经典面板由 UI 工厂创建；网络诊断执行/取消/输出不再依赖控件。
- MODIFIED：IKeePassService 仅管理库与条目；Windows RDP 凭据适配器负责注入与所有退出路径清理。Auto-Type 序列构造与系统按键发送分开。

## 设计与契约

Gdterm.Application 为经典 net462 新程序集；现代 Gdterm.Shared 直接编译同一应用源文件以及无 UI 的 KeePass 契约/模型。经典 UI 引用新程序集。共享工程不引入旧 KeePassLib 二进制，不把现代运行时兼容探测缺口藏在类型声明后。

CredentialResolver 保持指定引用→文件夹继承→主机匹配→跳板凭据的顺序，日志通过宿主回调。运行时手输密码/私钥也经共享凭据构造方法，并在失败/结束时清理秘密。SessionLockWorkflow 负责锁库、清凭据、暂停/恢复重连和审计；通过无控件的会话动作契约连接实际宿主。UI 仅在解锁成功且仍为当前请求时隐藏遮罩；重锁使旧解锁结果失效。登录脚本选择、批量预审和执行移至共享应用流程，实际确认弹窗由宿主提供。

实施复核补充：解锁等待中禁用重复提交，关闭窗口使待完成解锁失效；恢复会话失败重新锁库/暂停。登录脚本引擎每步检查连接和宿主授权，经典锁屏/关闭或现代标签关闭后不继续发送剩余步骤。此检查复用原引擎的可选回调，不新增第二套执行器。原生回归补实际已保存连接的自动脚本标记，验证现代端接线。

IToolModule 删除 Control 返回值。六个经典面板和 ToolPanelHelper 移到 Gdterm.UI/Tools，以组合调用原工具执行方法；不复制扫描/SSH 实现。迁入界面层的面板改用既有主题 token 和 DPI 间距，不新增布局体系或刷新违规基线。NetworkDiagnosticsTool 对外提供无控件的异步执行、流式输出与停止，避免服务自己修改界面。工具业务源码进入现代共享编译验证；Windows 本地系统工具仍按平台能力说明，不声称 Linux 可调用 Windows 命令。

WindowsRdpCredentialStore 归 Gdterm.UI/Platform，生产组合根只创建一个实例，传给 RDP 打开与标签关闭路径，并在正常/异常退出时清理。kdbx 服务不再引用 Forms 或 advapi32。AutoTypeSequence 构造是纯规则，WinForms SendKeys 只留在经典平台适配器。

回退：按此包范围回退源码、工程、CI 和文档；没有数据迁移与第二套配置格式。新平台适配器退出时清理会话级 TERMSRV，保持原 CRED_PERSIST_SESSION。

编码门按工作树检查（包含新增、排除已删除文件），避免搬迁误报与新文件漏检；用隔离 Git 夹具验证合法/非法编码及删除路径。

## 执行计划

- [x] S1：建立可执行分层检查和失败基线，创建应用程序集并共享凭据构造/解析；凭据优先级及失败清理测试通过。
- [x] S2：提取锁定与登录脚本工作流并接回经典 UI；异步失败和重锁竞争测试通过。
- [x] S3：拆开六个工具面板与执行服务；两运行时编译业务工具且执行/取消测试通过。
- [x] S4：迁移 Windows 凭据与按键适配器，覆盖序列/退出清理契约；经典编译与共享契约通过。
- [x] S5：接入 CI 分层守护，回写架构/路线图并运行构建、契约、原生界面回归。

## 验收契约

1. 原凭据引用、继承和跳板私钥/口令行为不变；缺失或锁定库不伪造成功，运行时私钥读取失败清理秘密。
2. 锁定按顺序清库/缓存/暂停/审计；密码库解锁失败或等待期间重锁不恢复重连、不隐藏遮罩。
3. 登录脚本取消预审不得发送任何输入；只执行启用且匹配连接的脚本，异常有日志，使用同一命令闸门。
4. 工具程序集、凭据库和应用程序集不依赖两套 UI 框架；经典工具入口继续可创建全部面板。
5. RDP 凭据注入和清理共用同一平台实例；正常关标签、关窗、进程退出仍具备清理路径。
6. net462 编译/工程清单、net8/net10 共享契约、现代端构建、静态分层、i18n/安全/编码检查通过；真实 OS 限制如实记录。

## 执行证据

实施前：审查基线 db60bca；本机便携 SDK 位于 /home/aerostone/dotnet，具备 8.0.404 和 10.0.404。

- 分层 RED：原共享范围存在 32 个直接 UI/Windows 凭据依赖，`/tmp/gdterm-layers-red.log`，退出 1；不是仅新增永远为绿的检查器。
- 应用 RED/GREEN：`/tmp/gdterm-app-{s1,s2,logon,tools,platform}-{red,green}.log`；先暴露缺失共享类型/契约，再补实现。
- 共享契约：`dotnet run --project tools/zmodem-smoke -f net8.0 -- --contracts` 和 `-f net10.0`，各 604 条断言；日志 `/tmp/gdterm-app-net{8,10}.log`。
  覆盖凭据优先级/跳板私钥、失败/重锁/重复解锁、预审取消/脚本快照/断线撤权、真实诊断子进程执行/取消/重入、RDP 原生调用参数与缓冲清零/清理重试、Auto-Type 字面转义。
- 经典编译：`bash tools/csc-check.sh`，14 个工程清单零问题；日志 `/tmp/gdterm-app-classic-build.log`。
  另按各 csproj 的 ProjectReference 拓扑分开调用 net462 Roslyn 编译，14 个程序集均通过，验证跨程序集可见性/引用；
  命令 `python3 /tmp/gdterm-project-compile.py`，日志 `/tmp/gdterm-app-project-build.log`。此附加检查排除 MSBuild 生成的 VersionInfo.g.cs，不等同 Windows MSBuild、资源生成或真机运行。
- 现代原生目标：`dotnet build desktop/Gdterm.Desktop/Gdterm.Desktop.csproj --no-restore --nologo -v:minimal`，日志 `/tmp/gdterm-app-modern-build.log`。
- 分层检查：`python3 tools/check-layer-boundaries.py --self-test`，9 个业务模块零错误；合法夹具和 9 个禁止依赖反例可达。
  编码门另用临时 Git 仓库验证删除文件不误报、新增 UTF-8 会纳入、新增非法 UTF-8 必须失败。
- 静态门：check-i18n、check-sec-gate、check-encoding、ui-ux-lint、gen-tokens --check、feature-map --check --ascii、git diff --check；
  许可证回归 `python3 tools/test-package-licenses.py`。迁移面板使用既有主题/DPI 规则，未扩大违规基线。
- CI：经典静态门和 Windows/Linux/macOS 共享契约 job 已增加分层检查；本轮未推送，未声称远端 CI 已通过。

- Linux 原生窗口：`xvfb-run -a -e /tmp/gdterm-app-xvfb.log dbus-run-session -- python3 tools/cross-platform-smoke/run.py --evidence-dir /tmp/gdterm-app-native-final`，退出 0。
  覆盖 VT 真彩/256 色/宽字符光标像素、连接提交/取消/重开回读、原生导入导出选择器、双 SSH、主机密钥拒绝再信任、危险命令取消后继续输入、标签关闭确认，以及实际保存连接的自动脚本标记。
  `native-ui-result.json` 保存最终结果和两个程序集 SHA256，已与最终 Debug 构建逐项比对；截图/进程日志在上述目录，额外查看了 `logon-script-connected.png`，窗口和终端内容正常。
  Xvfb/D-Bus 环境有 portal/GVFS/secret-service 告警，测试进程退出 0，所有目标窗口/选择器和远端标记均通过；未将这些系统告警描述为应用错误。
- 发布：`dotnet publish desktop/Gdterm.Desktop/Gdterm.Desktop.csproj --no-restore --self-contained false -o /tmp/gdterm-app-publish --nologo -v:minimal`，退出 0；35 个组件、92 个许可文件及对应源码快照校验通过。
  这是框架依赖发布验证，不等同于 Win/mac/Linux 全部自包含发行或签名验收。
- 最终静态门全部通过。发布 Release 构建仍有既有 PBKDF2 弃用/未使用字段警告；没有编译错误，未把未涉及的旧代码警告改成静默豁免。

## 验收结果

六项契约均在本切片边界内通过：凭据规则同源、锁定/重锁失败关闭、脚本预审与撤权停止、工具直接 UI 依赖移除、Windows 凭据生命周期单实例接线、经典编译/两运行时契约/现代原生回归通过。CI 接线已完成，未远端运行。

实现结论：共享应用层与三项分层债务已经落地；现代完整工作区、所有平台适配和三 OS 真机一致性仍未完成，不因本切片 accepted 改成已支持。

命中项：跨模块应用契约、异步安全状态、界面与 OS 能力分层、分层检测工具。
留痕位置：`.codestable/architecture/ARCHITECTURE.md` 的“共享应用与 Windows 能力隔离（2026-11-30）”及 `docs/CROSS-PLATFORM.md`。
留痕判定：可跨任务复用的边界决定已更新当前架构；不重复生成另一份知识文档。

## 遗留事项

- 范围外：现代完整 KeePass/锁屏/SFTP/工具页面、Unix PTY、RDP 后端与平台发行仍按 cross-platform roadmap 后续切片推进。
- 未执行：本轮没有 Windows 桌面/Win7 VM/macOS 真机，因此 Windows 原生 CredWrite/SendKeys 与六个 WinForms 工具面板的实际交互/像素未本机验收；RDP 适配器采用可注入原生调用契约测试。经典 Windows CI 原有 UI 冒烟/矩阵仍保留。
- 结构边界：分层门检测直接引用，不是经典 Terminal/RDP 全部平台代码的传递依赖证明；旧 KeePassLib 现代运行时兼容问题仍存在。
- 本轮未提交、未推送，既有未跟踪审查/探索资料保持原样。
