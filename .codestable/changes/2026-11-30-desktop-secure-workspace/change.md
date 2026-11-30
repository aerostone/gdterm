---
doc_type: change
kind: feature
slug: 2026-11-30-desktop-secure-workspace
status: accepted
mode: standard
summary: 现代客户端复用密码库、安全工作流和 SFTP 业务服务
tags: [desktop, vault, security, sftp, cross-platform]
risk: {level: high, reasons: [credentials, shared_storage, cross_module, lifecycle]}
contract:
  include: [.gitignore, desktop/**, src/Gdterm.Application/**, src/Gdterm.Security/**, src/Gdterm.KeePass/**, src/Gdterm.Sftp/**, src/Gdterm.Connections/**, src/Gdterm.Tunnel/**, src/Gdterm.UI/Program.cs, src/Gdterm.Tests/**, src/Gdterm.Core/L10n/L10n.cs, tools/**, licenses/**, docs/CROSS-PLATFORM.md, docs/LICENSING.md, THIRD-PARTY-NOTICES.md, .github/workflows/ci.yml, .codestable/architecture/**, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-11-30-desktop-secure-workspace/**]
  exclude: []
  preexisting_changes: [.codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/cross-platform-items.yaml, .codestable/roadmap/cross-platform/cross-platform-roadmap.md, .github/workflows/ci.yml, desktop/Gdterm.Desktop/Workspace/SshPane.cs, desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs, desktop/Gdterm.Shared/Gdterm.Shared.csproj, docs/CROSS-PLATFORM.md, gdterm.sln, src/Gdterm.KeePass/Gdterm.KeePass.csproj, src/Gdterm.KeePass/IKeePassService.cs, src/Gdterm.KeePass/KeePassService.cs, src/Gdterm.Terminal/LogonScriptEngine.cs, src/Gdterm.Tests/Gdterm.Tests.csproj, src/Gdterm.Tests/Program.cs, src/Gdterm.Tests/Security/SshKeyAuthenticationTests.cs, src/Gdterm.Tests/Ui/FakeKeePassService.cs, src/Gdterm.Tests/Ui/UiPageCatalog.cs, src/Gdterm.Tools/Gdterm.Tools.csproj, src/Gdterm.Tools/IToolModule.cs, src/Gdterm.Tools/Modules/CertificateInstallerTool.cs, src/Gdterm.Tools/Modules/NetworkDiagnosticsTool.cs, src/Gdterm.Tools/Modules/NetworkScannerTool.cs, src/Gdterm.Tools/Modules/PortScannerTool.cs, src/Gdterm.Tools/Modules/RepoConfigTool.cs, src/Gdterm.Tools/Modules/TimeSyncTool.cs, src/Gdterm.UI/Controls/LockOverlayControl.cs, src/Gdterm.UI/Controls/TabContainerControl.cs, src/Gdterm.UI/Controls/ToolboxPanel.cs, src/Gdterm.UI/Forms/MainForm.cs, src/Gdterm.UI/Gdterm.UI.csproj, src/Gdterm.UI/Program.cs, src/Gdterm.UI/Services/AppShutdownCoordinator.cs, src/Gdterm.UI/Services/LockStateCoordinator.cs, src/Gdterm.UI/Services/ProtocolTabOpener.cs, src/Gdterm.UI/Services/TabCloseService.cs, src/Gdterm.UI/Services/TabSessionLifecycle.cs, src/Gdterm.UI/Services/ToolsDialogsLauncher.cs, src/Gdterm.UI/Services/UiDependencies.cs, tools/check-encoding.py, tools/cross-platform-smoke/run.py, tools/zmodem-smoke/Program.cs, tools/zmodem-smoke/ZmodemSmoke.csproj, .codestable/changes/2026-11-30-shared-application-boundaries/change.md, .codestable/changes/2026-11-30-shared-application-boundaries/native-ui-result.json, .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md, src/Gdterm.Application/AutoTypeSequence.cs, src/Gdterm.Application/CredentialResolver.cs, src/Gdterm.Application/Gdterm.Application.csproj, src/Gdterm.Application/IRdpCredentialStore.cs, src/Gdterm.Application/LogonScriptWorkflow.cs, src/Gdterm.Application/SessionLockWorkflow.cs, src/Gdterm.Tests/Application/CredentialResolverTests.cs, src/Gdterm.Tests/Application/LogonScriptWorkflowTests.cs, src/Gdterm.Tests/Application/PlatformCredentialTests.cs, src/Gdterm.Tests/Application/SessionLockWorkflowTests.cs, src/Gdterm.Tests/Tools/NetworkDiagnosticsExecutionTests.cs, src/Gdterm.UI/Platform/WindowsAutoType.cs, src/Gdterm.UI/Platform/WindowsRdpCredentialStore.cs, src/Gdterm.UI/Tools/CertificateInstallerToolPanel.cs, src/Gdterm.UI/Tools/NetworkDiagnosticsToolPanel.cs, src/Gdterm.UI/Tools/NetworkScannerToolPanel.cs, src/Gdterm.UI/Tools/PortScannerToolPanel.cs, src/Gdterm.UI/Tools/RepoConfigToolPanel.cs, src/Gdterm.UI/Tools/TimeSyncToolPanel.cs, src/Gdterm.UI/Tools/ToolPanelFactory.cs, src/Gdterm.UI/Tools/ToolPanelHelper.cs, tools/check-layer-boundaries.py]
  architecture_impact: update
  architecture_reason: 现代入口接入同一凭据解析、安全及 SFTP 服务，新增可移植密码库运行时依赖
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 落实既有跨平台路线，不改变凭据、锁屏和文件服务的用户价值
  requirement_refs: []
  context_refs:
    design: [desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs, src/Gdterm.KeePass/KeePassService.cs]
    impl: [src/Gdterm.Application/SessionLockWorkflow.cs, src/Gdterm.Application/CredentialResolver.cs, src/Gdterm.Sftp/ISftpService.cs]
    accept: [tools/cross-platform-smoke/run.py, docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: db60bca6ebd1113839680bc3c9275ef5c75f5060
    dirty_hashes:
      .codestable/architecture/ARCHITECTURE.md: b3e88779eb6860552e4155afe6c2ac5e770bccea5f53862f21d2e9b2e9788b3f
      .codestable/changes/2026-11-30-shared-application-boundaries/change.md: 185c0a6a2ee8d87c47faafea77b213f84c326d82f1fcad65944a18af8af0c8c0
      .codestable/changes/2026-11-30-shared-application-boundaries/native-ui-result.json: 94565c24feb80cee5cfded8885f7983b2c7a49abbeeaeefb8f3cececa6c12c9d
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
      .codestable/roadmap/cross-platform/cross-platform-items.yaml: bb680c00516851f1544138bd4364f8a3dbaa2aae0c8b8f2698782c843a6d4a5b
      .codestable/roadmap/cross-platform/cross-platform-roadmap.md: 2580da4723ea6278840175e64db452216dc6551c776be1061776408ed0ec1790
      .github/workflows/ci.yml: d3567b16c9a9f019b41a1a81f1ab7a85d224c9044078e9da266371d8d73241be
      desktop/Gdterm.Desktop/Workspace/SshPane.cs: 77f5caa7a9a20fabc04a554c3131d9d7e3449fd04e5f2dea06a4f397915bebf7
      desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs: 786616caa6f209f7c0ca9b0f043597b18c2a7431cf7e15ac2ae02fa6f246881e
      desktop/Gdterm.Shared/Gdterm.Shared.csproj: 343f8b83d1c2a5e7c07b79c0f2268c89f5f042a7fd5147aaa13fbd51daa0bcb2
      docs/CROSS-PLATFORM.md: 59c694c5386ab3964b3e5c6ed167cd675f8026eeee20e3ac24196a5265800e51
      gdterm.sln: a17ab87759d87e6e19f95a9a93b74f03be6ea5dadbafe6f7c8a50f6b5186dabe
      src/Gdterm.Application/AutoTypeSequence.cs: 085e943b05a4ca302fc8c04f978f7a9f748188b02cf03e1e49cfde432e130b19
      src/Gdterm.Application/CredentialResolver.cs: 82a4b0890fe218897ec6a14f8146bbfa2d156a9041b7ad0834e1cf35b8f7becf
      src/Gdterm.Application/Gdterm.Application.csproj: 95c4fb74d3518470b57ef0eb5dcb1e8cb997a71901265c1f2ec6f152cd884285
      src/Gdterm.Application/IRdpCredentialStore.cs: faf0431b5964ac1042df4e5465d2d1c64bc3bc4369f52d9740a7c4a3ce81fa76
      src/Gdterm.Application/LogonScriptWorkflow.cs: f25b2e2378fa50cdf43c6a461f9dd3988553c09ea0e22dd0e80284fe19e4a067
      src/Gdterm.Application/SessionLockWorkflow.cs: 52a1465571a7f79b3b5a66e1a97dc9f2b1e04e840d08a5c98273a91600d834a3
      src/Gdterm.KeePass/Gdterm.KeePass.csproj: d03d98b1246e1e9e1eecfc4fc57a39d0fafc1b66cef0847d70677acf49ec2180
      src/Gdterm.KeePass/IKeePassService.cs: f9493c3dd97f74204209ef7d929698931b9d246a48c3e8a91d29489f055d4f49
      src/Gdterm.KeePass/KeePassService.cs: ee9135fac9ad5248d24bf7e6ef1c0934b499aa59bdc927ace9c646891c34ed88
      src/Gdterm.Terminal/LogonScriptEngine.cs: a725bd674ebd41c0e35bd7c696a0eaebe3d5e0e27ec479c32edfcc163b4099cf
      src/Gdterm.Tests/Application/CredentialResolverTests.cs: ac244f113eaabe7237353baec0a44a490d3408abad82790ff43e108c1af3a685
      src/Gdterm.Tests/Application/LogonScriptWorkflowTests.cs: 7398bc4bf90250edd336162dac9c694c7619b491fa47a859834bf0148c30d660
      src/Gdterm.Tests/Application/PlatformCredentialTests.cs: 5e3ec9689e48386db052cde0183d3f3c22454c12c3e49fd0a3531ceebbf046cb
      src/Gdterm.Tests/Application/SessionLockWorkflowTests.cs: 12e69bef9b99e6fe19ba19577452fd11e4cf133f044c2f004757ada23d9d4202
      src/Gdterm.Tests/Gdterm.Tests.csproj: 24aadfaaaf0ae1e98853c71033ad259269ac448931db9b7e4911dff1394e986f
      src/Gdterm.Tests/Program.cs: 309cd1cb4ed32b0d9f7d411198c7dc3eb33ce54b458fdb030700ecf31f18829a
      src/Gdterm.Tests/Security/SshKeyAuthenticationTests.cs: 5ce50bd708cc10ff44336905759ac3cd7778d24659e8f57a66767ebdbb832cc7
      src/Gdterm.Tests/Tools/NetworkDiagnosticsExecutionTests.cs: b79ef36c250fb79647707f2f8a8a8cd5fd6558ba8858395faa0786b180405d96
      src/Gdterm.Tests/Ui/FakeKeePassService.cs: a89543237ba4358666d829bd928a4b0aa3881cab6ed1787c896d954d1017f5e8
      src/Gdterm.Tests/Ui/UiPageCatalog.cs: 402badcf9c2aab268ef0b6f2f7c47c83606fae836e81ba87fad04905e23a7eeb
      src/Gdterm.Tools/Gdterm.Tools.csproj: a13067dcfcfaefdfc42af73a6ffda885c52867262afb2c9cf734c161f035b7e4
      src/Gdterm.Tools/IToolModule.cs: ffe7cde03cf4b827dd9dd3d0d428ded6901974679f30767163c43451fe53c485
      src/Gdterm.Tools/Modules/CertificateInstallerTool.cs: 975300651ea19944eed3651667079e6c832862e4b9b329ad301399a0df919999
      src/Gdterm.Tools/Modules/NetworkDiagnosticsTool.cs: 650f288cfab46a0f7455d93bdca10cc662599659fada8e12f3c9af9d6d64b67f
      src/Gdterm.Tools/Modules/NetworkScannerTool.cs: 685775df61386ffcc22a9d87112552f8b946de75d9b14313f14b1e1516671e83
      src/Gdterm.Tools/Modules/PortScannerTool.cs: ffab0b0a18abc9af5986f6060426370718e462f83a4d80a09c8614d597e16ed5
      src/Gdterm.Tools/Modules/RepoConfigTool.cs: 0744376b38a38f8ef62a5ebf6df36baed7fd48b6099ddd98e52b317efcb22818
      src/Gdterm.Tools/Modules/TimeSyncTool.cs: 93d1f0d467586cfc831707ed3819afbfe2dbc3e7a8b65e9da046898f164730fd
      src/Gdterm.UI/Controls/LockOverlayControl.cs: 86c91d53ac1b7baff4b228a6d9dd8ffb44eedb13019c7bb39c5d79e38d5d2272
      src/Gdterm.UI/Controls/TabContainerControl.cs: 6f811da4743ab2e1ec5bb2b883f783b33b7140c4a855642b308e655a9f34380e
      src/Gdterm.UI/Controls/ToolboxPanel.cs: f98436c8d1f5acd9e72a807807520e41f290f41b9fcfed9eef0b782c4712f744
      src/Gdterm.UI/Forms/MainForm.cs: 5a53553270cb6cc7f9ad08bd8691c1176fdddb6aadd028a15ebfdd4857681a8a
      src/Gdterm.UI/Gdterm.UI.csproj: f9cca2a634df38ee967ad7761c714db767fb32c95a80295101f8dd64e24fc8b1
      src/Gdterm.UI/Platform/WindowsAutoType.cs: 1c13940767b34fe1519c2abd25b69c46c046ddb22c423985ec109fbe77f1299e
      src/Gdterm.UI/Platform/WindowsRdpCredentialStore.cs: 468d1727326a6a3f28c8f28383e255ca4224732f49b800b7b5c0fe31b0639ed5
      src/Gdterm.UI/Program.cs: 93542875f8cd296ab418295753e974277086130d40179000f81334794e12ed7c
      src/Gdterm.UI/Services/AppShutdownCoordinator.cs: c979a594aee08d8315548dd8cfb186da5bd81363f0cbc3bb17d7117be3b0c4bf
      src/Gdterm.UI/Services/LockStateCoordinator.cs: f25da97ee57760ded7efa585431f56549c035a15d6a09cc9faf79588c2736121
      src/Gdterm.UI/Services/ProtocolTabOpener.cs: e05eded6bc16166dc0e554b3023c3124d7a7f9fbed95ed0e4e06dce83eb09362
      src/Gdterm.UI/Services/TabCloseService.cs: de265785a893329565c3d271c6c34d2607bfaaa18c2df3248839303faec086df
      src/Gdterm.UI/Services/TabSessionLifecycle.cs: 645679f3d0ef7a6547e244d992d686d58dbd42d08e19c6a902f8ad19f965f7ea
      src/Gdterm.UI/Services/ToolsDialogsLauncher.cs: 55dbdba26921627473be07d9eda4d42a3f8ed6bd8a409153860a0e219253a110
      src/Gdterm.UI/Services/UiDependencies.cs: 87577058f25dc834d2444022bdfec9ea5df35b33642f049d8c1f5988a3af2fd1
      src/Gdterm.UI/Tools/CertificateInstallerToolPanel.cs: 5017b8d2e051a1ed9bad5e87caf1c7aec8d247b6e70162ea0ef6b0ac4721c3b9
      src/Gdterm.UI/Tools/NetworkDiagnosticsToolPanel.cs: a0755aa73d2ce9707d96411d3e723c345690601ac7b92fc78312483f37d63ed1
      src/Gdterm.UI/Tools/NetworkScannerToolPanel.cs: a3f9560b70e51c3a634e879c8ef660f279ad4195429b61072c60087202088497
      src/Gdterm.UI/Tools/PortScannerToolPanel.cs: 120ed660324200151169ead07bccd312cc23334754986ec53649b88f9198fc74
      src/Gdterm.UI/Tools/RepoConfigToolPanel.cs: cb17b5b977bed9b0b5047d4a5156d81d8841e0ed2edc06a0c2a950f6ced8fd93
      src/Gdterm.UI/Tools/TimeSyncToolPanel.cs: bc69c0291212f2cf5c8106c6af8f6c6bcd4f2c09ce97ada3449a99e03bd42dc6
      src/Gdterm.UI/Tools/ToolPanelFactory.cs: 413d84b1c0fa9a98088a63ff9c2ace8f79f01ca538cbcac8f7c434de485505a6
      src/Gdterm.UI/Tools/ToolPanelHelper.cs: 4fbd1a50f41eee369e86ff24e2ebad416a18e21bd85e7df68d0e00e9ed5fdbab
      tools/check-encoding.py: b41e7dc5d2b7b93f0b057eca8826e9769f8972b608c91e6af39c98fa3f424c9d
      tools/check-layer-boundaries.py: 1a71ab6499bdd7ebe5467483af5079a383f2709812f09bd74cfd1529af54b6ea
      tools/cross-platform-smoke/run.py: d4dcafc89c83a3370d27c0c31629e7d10b39a52f4b2a344f640f59defc0d6255
      tools/zmodem-smoke/Program.cs: 805b71670d99c45e938158f0e25a28a5f18f1a56ba9e721dcbddedceee30a7c1
      tools/zmodem-smoke/ZmodemSmoke.csproj: 695d9c331399cace85116b59c270b8e61791f63b5ff34722630b7ee791e782ff
---
# 现代安全工作区

## 目标与边界

用户已授权按推荐值继续完成跨平台适配，不再逐项询问。本包接续 accepted 的连接工作区和共享应用边界，优先闭合凭据/锁屏/SFTP。原有工作树属于前置改动，基线记录逐文件摘要，不覆盖上一轮证据。Win7 保留 net462/WinForms；现代平台用 net10/Avalonia；同一业务源码、数据格式和安全规则。未执行的 Windows/macOS 真机测试保持待验，不用本地构建替代。

## 行为增量

- ADDED：现代端首次创建主密码和真实 kdbx；已有库解锁、错误反馈、手动/闲时锁定；锁定后敏感操作和输入暂停。
- ADDED：现代凭据列表、新建/编辑/删除、密码和加密私钥、连接显式引用及分组继承；继续由 CredentialResolver 按同一优先级解析。
- ADDED：现代 SFTP 页面复用 SftpService，支持目录浏览、上传下载、续传、创建目录、重命名、删除、权限、取消和断开清理。
- MODIFIED：共享密码库读写适配现代运行时，保持经典 kdbx 互通，不引入第二种凭据存储。

## 设计与契约

### 术语与结构

现状：WorkspaceWindow 组合连接树/SSH 页；KeePassService 通过旧库读写 kdbx，现代运行时无法创建 KcpPassword；SessionLockWorkflow 和 CredentialResolver 已共享；SftpService 已负责安全路径/串行操作和传输。
变化：复用同一 KeePassService，依赖按运行时适配；使用已核对源码的 KeePassLib.Standard 2.57.1，业务服务不直接调用界面 API。第三方库间接依赖 System.Drawing.Common（仅其自定义图标功能），不将其当作完全无传递界面依赖；使用库自带 KDBX3.1 导出开关保持旧端可读，版本钉住并有格式回归。主密码配置读写收敛在共享 Security 模块；现代 UI 只负责表单、调度与选择器，不复制校验、凭据匹配或 SFTP 规则。
新页面进入 Workspace/Security、Workspace/Files 子目录，避免根目录摊平。WorkspaceWindow 约 260 行，保留组合职责；SshPane 扩展以注入安全上下文和共用凭据解析为限。KeePassService 约 700 行，本包修复运行时/落盘失败语义，不做无关重构。

### 编排与异常

```mermaid
flowchart LR
  W[现代工作区] --> L[主密码表单]
  L --> S[SecurityManager / SessionLockWorkflow]
  S --> K[同源 KeePassService / kdbx]
  W --> C[凭据表单 / CredentialResolver]
  C --> K
  W --> F[SFTP 页面]
  F --> B[同源 SftpService]
```

首次设置：确认及强度校验→创建可回读 kdbx→保存哈希配置→解锁工作区；任一步失败保持锁定并显示错误。已有库不覆盖；无哈希时必须先成功验证已有 kdbx，不能以任意新密码接管。解锁串行、重锁使旧请求失效；锁定清临时秘密、取消传输和在途敏感对话框，遮罩及操作门均生效。凭据保存失败不显示成功；取消不写盘；编辑保留未改私钥，可明确移除。SFTP 独立连接只访问配置目标，当前 SSH 手动多跳文件功能继续走原会话传输。

挂载点：WorkspaceWindow 的安全工具栏、启动/输入/闲时锁定事件；连接编辑器的凭据选项；SSH 页的共享凭据解析与 SFTP 入口；Gdterm.Shared 的同源安全/KeePass/SFTP 编译清单。删除现代接线即可撤回 UI，保留经典兼容数据。

## 执行计划

- [x] S1：真实密码库现代运行时兼容、错误落盘、密码修改与 KDBX3 互通验证，许可和源码随包。
- [x] S2：共享主密码配置读写，现代首次设置/解锁/锁屏/凭据表单与引用继承接线，密码/私钥真实 SSH 验证。
- [x] S3：现代 SFTP 工作流及生命周期，真实 sshd 文件往返、冲突/取消/锁定验证。
- [x] S4：原生界面回归、共享契约/经典编译/发布门，按实际更新架构和路线图。

## 验收契约

1. 新库保存→锁定→重新解锁，条目 ID、密码、附件、分组一致；错误密码或坏文件不覆盖；修改密码后旧密码失败新密码成功。
2. kdbx 版本可由旧端读取；现代实现不直接引用 Forms/Avalonia/Drawing，第三方许可及对应源码有版本和校验。
3. 启动设置/错误输入/重新解锁真实操作；锁定后输入、连接、脚本、文件写操作均不能继续；旧异步解锁不能越过新锁定。
4. 凭据新建编辑取消删除、密码与私钥切换、显式引用/分组继承共用规则；秘密不出现在 connections.json。
5. 真实 SFTP 上传下载字节一致，目录/重命名/权限/删除生效；取消或关闭不遗留操作；不将目标 SFTP 假称为手动多跳 C 主机文件视图。
6. 现代构建、相关共享断言及经典编译通过；Linux 实际 UI 证据保留，其他平台未验项明确。

## 执行证据

- S1：真实 KDBX 创建/锁定/重开/改密、坏文件拒绝、落盘失败回滚、显式清除秘密已有回归；新库固定 KDBX3.1。对应源代码 ZIP 及许可已入包。Windows 旧库与现代库双向读写 fixture 已接 CI，已在 Windows CI run 46459228025 六条互读操作全部通过。
- S2/S3：Linux ARM64/X11 真窗口实测全部通过，结果见 native-ui-result.json；包含凭据私钥真实认证、锁定输入拦截、SSH 会话恢复、SFTP 上传下载字节一致、权限/改名/建目录/删除取消与确认、锁定关闭清理。
- `/tmp/gdterm-secure-native-final/result.json`：all suite 退出 0；后续小修重跑 secure suite 退出 0，证据见 secure-ui-result.json。
- 共享 net8/net10 最终各 684 条断言退出 0，包含显式清除秘密落盘断言。net462 逐个工程编译 14 个通过；此环境不是 Windows 原生 MSBuild。
- `dotnet publish ... -c Release -r linux-arm64 --self-contained true` 退出 0，53 组件/143 许可文件及源码快照校验通过；后续源码最终定版会重发包。
- L0、token、feature-map、sec-gate、i18n、层边界反例及编码守卫退出 0。

设计审阅：用户已明确授权推荐值全部实施；沿既有路线连续完成，无待用户决定项。可移植库以已核对 NuGet 实际框架/依赖和真实往返为准，避免引入界面依赖。

### 远端 CI 首次失败与修正

run 46443177693：三个现代平台的构建、共享契约及发布均通过。经典互读步骤误用 Debug 路径，而任务环境 CONFIGURATION=Release；修正为显式构建和读取同一配置。多跳入口通过 dotnet DLL 启动测试宿主，网络诊断自启动夹具误把 dotnet 当测试程序；改为按入口程序集定位 apphost，并继承实际运行时目录。本地以 `dotnet ZmodemSmoke.dll --contracts` 精确复现该启动方式，修复后退出 0。失败不是密码库格式或多跳协议本身的证据，互读仍待重跑实测。

### CI 截图核验（2026-11-30）

Run 46446891545：三平台 contracts/publish、ssh-jump 均成功；Windows vault interop 两库各 write/read-update/read-update 六条通过，经典测试 1305/0、UI smoke 10/0、127 控件树和矩阵 6×77=462 全过。唯一红项为 L3 三图：人工查看 ci-evidence 的 mainform（启动锁屏）、tool-action/tool-network（同源工具视图迁移后使用统一主题 token），布局正常，差异符合前次实现；仅更新这三项及新 editor-master-password 两字号基线，未放宽阈值。

### CI 生成物编码范围修正（2026-12-01）

Run 46453580807：全部运行测试和像素门已通过；静态编码门把未忽略的 targeting packs、dist 许可副本和 UI 证据当源码扫描，报 747 项 BOM。保留源码检查规则，在 .gitignore 明确忽略根目录构建证据/打包暂存/引用包/日志，仍检查所有未跟踪源码。

### 最终远端结果（2026-12-01）

提交 3bca5b7，run 46459228025 全部 5 jobs success：经典 Windows verify、ssh-jump、三系统现代 contracts/publish。Windows 1305 条断言、UI smoke 10/0、127 控件树及截图、6×77=462 矩阵全过。双向密码库互读六步全过。原始工作清单保持全程完成记录，汇总见 ci-result.json。此结论只覆盖本包，不代表后续现代工作区迁移或真机验收已完成。

## 验收结果

accepted：本包契约在提交 3bca5b7 的独立工作树复核通过；accept --check 与 --converge 退出 0。远端五任务全部成功，Windows 双向互读、经典界面矩阵、现代三系统构建和 Linux 原生操作均有本包证据。

## 遗留事项

各平台真机及完整现代工作区仍由后续路线推进；本包 accepted 不等于产品全部迁移完成。
