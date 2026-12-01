---
doc_type: change
kind: feature
slug: 2026-12-01-shared-otp
status: accepted
mode: standard
summary: 两宿主共享安全 OTP 存储和完整动态码管理
risk: {level: high, reasons: [secrets, persistence, cross_module]}
contract:
  include: [src/Gdterm.Security/**, src/Gdterm.Application/MasterPasswordChange.cs, src/Gdterm.Core/L10n/L10n.cs, src/Gdterm.UI/Program.cs, src/Gdterm.UI/Forms/OtpManagerForm.cs, src/Gdterm.UI/Forms/AddOtpForm.cs, src/Gdterm.UI/Services/ToolsDialogsLauncher.cs, src/Gdterm.Tests/**, desktop/**, tools/**, docs/CROSS-PLATFORM.md, .codestable/architecture/**, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-01-shared-otp/**, .codestable/changes/2026-12-01-proxy-secret-protection/**]
  exclude: []
  architecture_impact: update
  architecture_reason: OTP 密码提供者改为实例注入，同源持久化与表单校验由两宿主调用
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 补齐既有 OTP 工作流的跨平台入口和安全契约
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Security/Otp/OtpStoreJson.cs, src/Gdterm.Security/Otp/OtpEntry.cs]
    impl: [src/Gdterm.Security/Otp/OtpStoreJson.cs, src/Gdterm.UI/Forms/OtpManagerForm.cs]
    accept: [src/Gdterm.Tests/Security/OtpTests.cs, tools/cross-platform-smoke/run.py]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  baseline:
    git_head: 41ac475bdddf691b976539482388ce48c43ca5a9
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 同源 OTP 工作流

## 目标与边界

用户已明确授权按推荐值持续完成全部修复和迁移，不存在待询问的常规实现选择。本包修复 OTP 保护失败明文降级、截断写入、HOTP 计数器溢出，并补齐现代 OTP 管理入口。上一代理包先等待自己的 CI 后验收，不提前标记。

## 行为增量

- MODIFIED：OTP 新写入使用 gdo2 认证加密；无密码或保护失败拒绝写入，坏文件与坏密文显式报错。
- MODIFIED：旧明文和 gdo1 可在解锁后读取，正常保存升级 gdo2；修改主密码事务重包所有格式，失败恢复原字节。
- ADDED：现代 OTP 添加、筛选、倒计时、复制、确认删除、HOTP 手动下一码；经典端共用校验和计数推进。锁定关闭敏感窗口，清除缓存。

## 设计与契约

沿 PasswordCipher 的 AES-CBC+HMAC 和现有主密码事务，独立 gdo2 前缀，保留 gdo1 解码。OtpStoreJson 接受实例 Func<string>，移除静态保护器和 Program 重复加密函数；锁定可保留已有密文，新秘密不得明文落盘。文件先完整序列化，临时文件替换，失败原文件不变。Add/Delete/AdvanceCounter 在同一锁内读改写，拒绝重复 ID、错误数据、负值或溢出计数；计数为 long，不能重置为零。JSON 先严格校验，按顶层属性解析，坏形状不默认为空列表。

输入解析、Base32 最小长度、digits/period/algorithm/counter 验证由 OtpEntry 共享入口完成，URI 非法参数不能静默回退。现代窗口不重新实现 OTP 算法；沿 WorkspaceSecurity 跟踪活动和锁定，经典端订阅 ISecurityManager 锁定。计时器只重新计算缓存动态码，不每秒解密整个文件。HOTP 复制保持当前值，下一码单独明确推进，保存失败不推进界面。剪贴板采用现有宿主机制，敏感码不写日志。旧客户端不支持 gdo2，文档记录兼容边界。

## 执行计划

- [x] O1：共享安全存储、输入校验、64 位 HOTP 和主密码重包，真实密码与坏数据回归。
- [x] O2：现代管理窗口与经典端共用、锁定关闭、失败反馈和 HOTP 推进。
- [x] O3：两运行时契约、经典构建、原生往返/取消/失败/锁定/重启、五项 CI 与独立验收。

## 验收契约

RFC 4226/6238 向量仍通过；明文/gdo1读取后保存升级；gdo2无明文、篡改/错密码拒绝；锁定新秘密保存失败原字节不变；坏 JSON/重复 ID/大计数不默默丢数据。主密码成功后 OTP 仍可读取，失败和中断恢复原字节。原生界面添加/取消/复制/倒计时/HOTP推进/删除取消与确认、重启、锁定均有证据，未实测平台明确保留。

## 执行证据

Astrolabe 无 C# LSP，find_refs 已实际调用；仅词法结果漏调用，回退源码和项目工具。用户继续授权支持本包设计和执行。

- RED：旧实现大计数测试失败，`/tmp/gdterm-otp-red.log` 显示 expected=4294967297 / actual=0。
- 共享实现补齐 gdo2、实例密码提供者、严格 JSON/字段校验、原子保存、读改写互斥、URI参数和表单共用校验。经典/现代取消、保存失败留窗；定时器仅刷新缓存，锁定关闭子窗并清理码值。
- 原生专项 `/tmp/gdterm-otp-native1/result.json` 退出0；查看窄窗口/非法输入截图，真实键盘完成添加/取消/非法输入、独立HMAC对比TOTP及跨周期刷新、64位HOTP推进取消/确认、删除取消/确认、锁定、解锁与重启。旧主密码中断夹具已扩成gdo1/明文/gdo2三个真实条目；继续最终契约和全套回归。
- 代理包41ac475五项CI全绿，并在`/tmp/gdterm-proxy-accept-final`独立工作树converge/archive通过；验收记录随本包提交。

- 最终net8/net10共享各1131断言退出0：`/tmp/gdterm-otp-final8.log`、`/tmp/gdterm-otp-final10.log`；包含真实文件提交失败清理、并行实例添加不丢数据、OTP三种格式的主密码成功/失败/中断恢复。经典14工程编译、现代DesktopContracts构建、i18n/源码清单/安全闸门/编码/分层反例/token/功能映射/UI规范/14项许可回归退出0。
- 完整原生首跑在旧渲染窗口关闭超时处失败（未通过，不标绿）；第二跑继续检查全部工作流，结果待收集。

- 最终完整原生`/tmp/gdterm-otp-all2/result.json` all suite退出0，产物Gdterm.Desktop/Shared/Platform摘要与运行代码一致。真实OTP流程及主密码修改后OTP解密通过，全部原有SSH/SFTP/路由/代理/传输/脚本/工具/PTY/选择器锁定场景一起通过。经典新增UI操作断言覆盖URI预填后名称编辑、64位HOTP保留、真实落盘加密与锁定关闭管理器；最终经典14工程编译退出0（`/tmp/gdterm-otp-ui-classic.log`）。

## 验收结果

最终代码 b3798ac 的 GitHub Actions run 46594753844 五项任务全部 success，AppVeyor 55199193 / 0.1.625 success。包括经典构建/单测、新旧密码库互读、UI/tree/128张像素、6格×78页矩阵、性能与静态门，以及三 OS 现代构建/契约/真实PTY/许可发布和 Linux 原生、多跳传输集成。初始 dabc704 的超时不作通过证据，后续 CI 测试夹具修复在设备包记录。

独立工作树 /tmp/gdterm-accept-a5f997a 的产品、锁定测试宿主和凭据夹具构建退出0；完整原生 all 退出0（native-ui-result.json），实际添加/取消/错误输入、认证加密、独立HMAC动态码跨周期刷新、64位HOTP复制/推进/取消、删除取消/确认、锁定/解锁及重启全部通过。a5f997a 至 b3798ac 无 OTP 或其他产品源码变化；最后 net8/net10 共享各1203断言退出0，真实主密码重包与四个中断点恢复包含三种OTP格式。接口、失败语义、同源存储/校验与 UI 归属均符合契约。

命中项：OTP认证加密、安全旧格式升级、64位计数器和两宿主共用工作流。
留痕位置：ARCHITECTURE.md 的“同源 OTP 存储与宿主适配”、docs/CROSS-PLATFORM.md 的“OTP 动态码”。
判定：非平凡安全与跨宿主改动已有当前架构事实；baseline_mode=off，无正式基线入队要求。

## 遗留事项

Win7 VM、Windows/macOS 真机原生UI与Linux Wayland未执行；这些属于release-parity，不能用三OS契约/发布成功替代。现代宏、日志、RDP和其他工作区仍按路线图推进。本包只验收OTP能力；gdo2旧客户端不兼容的升级边界已记在用户文档。
