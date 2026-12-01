---
doc_type: change
kind: issue
slug: 2026-12-01-master-password-transaction
status: accepted
phase: analyzed
mode: standard
summary: 修复两宿主主密码修改的异步完成、数据一致性与既有秘密重加密
risk: {level: high, reasons: [credential_integrity, cross_module, crash_recovery]}
contract:
  include: [src/Gdterm.Security/**, src/Gdterm.Application/**, src/Gdterm.Core/**, src/Gdterm.AI/AiModelStore.cs, src/Gdterm.Connections/ConnectionHostProtection.cs, src/Gdterm.KeePass/KeePassService.cs, src/Gdterm.UI/Forms/ChangeMasterPasswordForm.cs, src/Gdterm.UI/Services/ToolsDialogsLauncher.cs, src/Gdterm.UI/Program.cs, src/Gdterm.Tests/**, desktop/**, tools/**, .github/workflows/ci.yml, docs/CROSS-PLATFORM.md, .codestable/architecture/**, .codestable/changes/2026-12-01-master-password-transaction/**, .codestable/changes/2026-12-01-desktop-local-pty/**, .codestable/roadmap/cross-platform/**]
  exclude: []
  architecture_impact: update
  architecture_reason: 主密码修改由共享应用流程协调，两个宿主只负责输入、异步等待和状态显示
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 保持既有修改主密码及安全锁定承诺，补齐现代入口
  requirement_refs: []
  context_refs:
    impl: [src/Gdterm.UI/Forms/ChangeMasterPasswordForm.cs, src/Gdterm.UI/Services/ToolsDialogsLauncher.cs, src/Gdterm.KeePass/KeePassService.cs, src/Gdterm.Security/SecurityManager.cs]
    accept: [src/Gdterm.Tests/Application/VaultPersistenceTests.cs, tools/cross-platform-smoke/run.py]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  baseline:
    git_head: dc50267d12f476191af35fedc5b346c7eac819e7
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 主密码修改一致性

## 目标与边界

用户已授权全部修复、按推荐方案持续实施和推送，不需要重新选择。当前PTY提交的CI独立监控，本包不替代其验收。修复安全数据风险，两个宿主必须调用同源工作流。

## 已确认根因

1. 经典 ChangeMasterPasswordForm.OnOkClick 同步触发事件后立即关闭；ToolsDialogsLauncher 的 async void 处理器仍在重加密，异常不能回到表单且可能访问已释放窗口。
2. 重加密KDBX后才调用SetMasterPassword强度校验；弱密码或配置写入失败会留下库与验证哈希不一致。
3. SetMasterPassword未更新解锁会话内缓存的主密码；AI gdk2/gdk3、OTP gdo1、连接gdh2依赖旧主密码，直接换库密码会使这些字段无法解密。
4. KeePass.ChangeMasterPasswordAsync使用可建库的UnlockAsync，修改缺失密码库不应新建空库。
5. AI配置构造时先Load，之后才注入主密码；首次解析密文得到空ApiKey，立即Upgrade保存会清掉原密钥。提供者注入后必须重新读盘，未解锁/解密失败不能变成空值后覆盖。

## 行为增量

- MODIFIED：密码变更等待持久化全部完成才报告成功；校验/保存失败恢复旧数据。
- ADDED：两个宿主启动时恢复中断事务，现代桌面提供与经典同源的主密码修改入口。
- MODIFIED：既有依赖主密码的秘密随密码变更重加密，锁定不被后台完成动作解除。

## 设计与契约

- SecurityManager提供先校验/生成候选配置、持久化回调完成后才提交内存状态的密码修改入口；单次修改，失败保留旧配置，锁定始终清空缓存且修改完成不解锁。
- 应用层共享工作流在后台完成KDBX重加密、已有相关JSON秘密重包和master-password.ini写入。沿用现有密码保护算法，抽取同源密码载荷编解码；未知JSON字段和数字、字符串内容保持，密文损坏则整体拒绝。
- 事务目录只保存固定白名单文件的原始字节、存在标记和摘要，准备完成后才开始修改。异常恢复原始文件；进程中断时两宿主启动前恢复未提交事务，提交标记已落盘则保留新数据。保留排他锁，恢复错误保留证据并拒绝继续启动。绝不把密码明文写入事务或日志，不承诺损坏介质/断电写缓存的物理原子性。
- 经典表单改为awaitable委托，弱密码先拒绝、忙时禁输入/取消/关窗，失败留窗。现代新增修改主密码入口，调用相同工作流；锁定关闭敏感表单，后台完成/回滚后仍保持锁定。
- 不在此包改代理字段格式；其独立密钥方案随后处理，避免改变主密码后无法恢复旧连接。
- 附属AI保存沿原配置入口修复先载入后注入的顺序；缺少主密码保留已有密文，错误密码/损坏配置失败关闭，原子写入且不吞保存异常。对实际AiModelStore和固定旧载荷增加回归，避免只测编解码替身。

## 执行计划

- [x] S1：共享载荷编解码与JSON字段保真变换、事务及SecurityManager提交边界。
- [x] S2：两宿主接入同源修改流程、启动恢复与异步表单生命周期。
- [x] S3：真实KDBX/配置/AI/OTP往返、弱密码/错误旧密码/保存失败/中断恢复/锁定回归，经典编译和现代原生窗口与CI。

## 验收契约

弱密码/错误旧密码/取消不改任何文件；成功后旧密码拒绝、新密码可重新打开库，原凭据及加密附属字段不丢。失败回滚精确原始字节并保持旧会话可用；进程中断恢复事务且重启可用；锁定期间结束修改不解锁。现代窗口实际取消/校验/提交/锁定/重开验证，三OS同源契约和经典编译通过后才能验收。

## 执行证据

根因已由当前调用链确认；Astrolabe无C#语言服务器，引用结果为词法，按源码与项目编译验证影响面。

- 最终AI存储实现后的net8/net10共享契约各987断言、命令退出0：`/tmp/gdterm-password-ai-contracts8.log`、`/tmp/gdterm-password-ai-contracts10.log`。实际AiModelStore覆盖注入后重读、gdk2/gdk3迁移往返、锁定保存、错误密码/损坏配置不覆盖、保存IO失败恢复内存、不可变模型快照及跨文化数字/时间。主密码成功后用真实Store重读全部原密钥。
- 同批测试包含真实KDBX旧/新密码与原凭据、全部阶段失败精确回滚、真实只读目录IO失败、修改中锁定/并发拒绝、子进程在vault/secrets/config/committed四阶段退出后的恢复与提交保持、备份摘要损坏拒绝。旧格式固定密文由独立Python/OpenSSL生成，不以当前编解码器互相验证替代兼容性证据。
- 经典14工程独立编译退出0：`/tmp/gdterm-password-ai-classic.log`。现代产品和DesktopContracts构建退出0：`/tmp/gdterm-password-ai-desktop-build.log`。经典异步窗体生命周期测试必须继续由Windows CI执行，未以Linux编译替代。
- i18n、层边界及9个禁止依赖夹具、编码、危险命令门、14工程源码清单、功能映射、UI规范、14项分发许可、diff检查与impl合规检查均退出0。完整原生all及本提交CI继续验收。
- 最终完整回归首轮`/tmp/gdterm-password-ai-all2.log`退出1，保留`secure-workspace-failure.png`：SFTP远端重命名已经完成，但紧接着的新建目录快捷键没打开窗口。源码Run在重命名后仍等待Refresh并保持busy，远端文件存在不能作为界面就绪证据；X11模态关闭也可能先于焦点恢复。测试改为重新聚焦并有界重试只打开输入框的快捷键，15秒仍不能打开则失败，不重试任何文件写入或放宽功能断言。
- `bb05fff`对应的最终完整原生回归`/tmp/gdterm-password-ai-all3/result.json`、进程退出0，已核对result内产品/共享/平台三个程序集SHA256与实际构建一致。SSH、两跳、SFTP与新建目录、完整传输、旧库恢复、工具/脚本、本地PTY、选择器锁定及密码专项全部通过。仓内留`native-ui-result.json`；人工查看password-fields/password-weak截图，三密码框与显示密码、长错误折行及底部按钮均可见且无重叠。
- 已推送`bb05fff`，CI run `46546028837`继续监控；本地通过不代替经典Windows窗口及三平台验证。
- `bb05fff`的三OS现代矩阵和ssh-jump任务全部success。经典verify的构建、单元、互读、界面操作与控件树均success；像素门仅change-masterpwd一页因挂载输入框及错误区变高而变化。矩阵另确认14pt/100%下两个标签与输入框重叠：原固定boxX=120未给大字号标签留空间，改用既有FormFontPolicy.LabelColumn实测列宽。未放宽任何门禁阈值，下一提交重跑Windows矩阵；像素基线只更新人工核对的该页。

## 遗留事项

Win7及Windows/macOS桌面真机仍未具备，不以编译和CI代替。代理密码旧混淆及未迁移协议等由后续独立包持续处理。

## 验收结果

最终`121e09c` / [CI run 46548696911](https://github.com/aerostone/gdterm/actions/runs/46548696911)五项全部success：经典verify、ssh-jump及Windows/Linux/macOS现代矩阵。经典界面操作、控件树、127页像素指纹及DPI/字号/主题矩阵均通过，14pt标签重叠已经修复。`bb05fff`失败记录保留，未以其余任务成功代替整体成功。

两个运行时共享各987断言、14经典工程编译、Linux完整原生all与最终CI共同覆盖成功、失败、取消、锁定和中断恢复。原生证据记录最终产品/共享/平台程序集摘要；121e09c只改经典标签列与其基线，不改变现代程序集。

命中项：两宿主共享安全应用流程、异步界面完成边界、持久化失败及进程中断的数据一致性。
留痕位置：本包及native-ui-result.json、架构现状、跨平台使用说明和路线图。
判定：非平凡修复已留痕；代理秘密保护、剩余现代工作区和平台真机仍继续独立推进，不据本包宣称全产品迁移完成。
