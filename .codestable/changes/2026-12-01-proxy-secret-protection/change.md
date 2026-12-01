---
doc_type: change
kind: issue
slug: 2026-12-01-proxy-secret-protection
status: accepted
phase: analyzed
mode: standard
summary: 两宿主共享代理密码认证加密及旧数据安全迁移
risk: {level: high, reasons: [secrets, cross_module, persistence]}
contract:
  include: [src/Gdterm.Connections/**, src/Gdterm.Tunnel/SshConnectionInfoFactory.cs, src/Gdterm.Application/MasterPasswordChange.cs, src/Gdterm.UI/Program.cs, src/Gdterm.UI/Forms/MainForm.cs, src/Gdterm.UI/Services/ConnectionOpenCoordinator.cs, src/Gdterm.Tests/**, desktop/Gdterm.Desktop/Workspace/WorkspaceWindow.cs, tools/**, docs/CROSS-PLATFORM.md, .codestable/architecture/**, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-01-proxy-secret-protection/**, .codestable/changes/2026-12-01-master-password-transaction/**]
  exclude: []
  architecture_impact: update
  architecture_reason: 代理密码与非秘密主机字段分开处理，由实例密码提供者调用共享载荷保护
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 修复代理凭据持久化保护，保留既有路由与导入导出行为
  requirement_refs: []
  context_refs:
    impl: [src/Gdterm.Connections/ConnectionStoreJson.cs, src/Gdterm.Connections/ConnectionWorkspace.cs, src/Gdterm.Application/MasterPasswordChange.cs]
    accept: [src/Gdterm.Tests/Connections/ConnectionWorkspaceTests.cs, tools/cross-platform-smoke/routes.py]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  baseline:
    git_head: 121e09c2032184d0ebbac179de09a08892fa245d
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 代理密码存储保护

## 目标与边界

用户已授权全部修复、按推荐方案继续实施和验证，无待询问项。上一主密码包121e09c五项CI全绿、独立工作树converge/archive均pass；本包同时提交其验收记录。

## 已确认根因

ConnectionStoreJson.SerializeProxy的password调用ProtectField，与host/username共用ConnectionHostProtection固定XOR；且ProtectField吞异常回退原值。路由密码属于真实秘密，不应只混淆或在保护失败时写明文。两个宿主实际都使用这一保存路径。

## 行为增量

- MODIFIED：新保存代理密码使用gdp1认证加密，保护失败不写原文件。
- MODIFIED：旧明文/gdh1/gdh2保持可读，解锁后的下一次正常保存升级；锁定读取保留gdp1密文且禁止其作为网络认证密码。
- MODIFIED：主密码事务重包gdp1，导出仍省略代理密码，两个宿主同源。

## 设计与契约

推荐沿已有PasswordCipher使用主密码派生AES-CBC+HMAC，给代理字段独立gdp1前缀，并接入已有修改主密码事务。相比新增KDBX随机配置密钥，它无需新建密钥生命周期、库写入和恢复契约；当前应用已有完整秘密重包事务，能在同一边界验证。保持XOR只作非秘密字段混淆。不得沿用保护失败明文降级。

ConnectionStoreJson实例接受可选主密码提供者；生产两宿主显式注入动态解锁密码，不新增全局静态秘密提供者。静态序列化用于内存签名比较仍保留确定性，真正SaveAll必须显式保护代理秘密。原生导入沿实例密码提供者读取，未解锁/坏密文在执行路由前拒绝。保存先序列化再临时文件替换，异常不截断原配置。经典端在解锁后重读连接树、实际打开已保存连接前重读最新配置，避免启动锁定时缓存密文随后误作认证；现代端已有解锁Refresh。未知既有格式不作猜测。旧版本无法读取新gdp1，文档声明升级兼容范围，降级前保留外部备份。

## 执行计划

- [x] P1：实例代理秘密编解码、失败不降级、原子保存、导入与路由密文防误用。
- [x] P2：两宿主注入、主密码重包及成功/失败/锁定/旧数据/导出回归。
- [x] P3：编译、共享契约、原生路由与主密码回归、五CI及独立验收。

## 验收契约

正常保存不出现明文或gdh1代理密码；旧文件读取值一致、下次保存升级；锁定新秘密保存失败且原文件不变，已有密文可原样保留；错误密码/篡改不覆盖。修改主密码成功后代理密钥仍可读取，失败恢复原字节。导出不含密码，未解锁密文不得进入网络认证。两宿主使用相同实现，最终检查与CI退出0才验收。

## 执行证据

Astrolabe无C#语言服务器，find_refs结果漏跨文件调用；直接源码和项目编译回退。

- net8/net10共享各1016断言退出0：`/tmp/gdterm-proxy-final-contracts8.log`、`/tmp/gdterm-proxy-final-contracts10.log`。覆盖真实Store的旧明文/XOR/AES读取及升级、gdp1往返、未配置提供者拒绝明文、锁定保存旧密文、新秘密失败且原字节不变、错误密码/篡改、真实目标目录IO失败、导出排除秘密、导入和SSH认证拒绝未解锁密文。原主密码全阶段失败/子进程中断夹具包含gdp1附属字段。
- 经典14工程编译及新增网络夹具编译退出0：`/tmp/gdterm-proxy-fixture-classic.log`；现代DesktopContracts/产品build退出0：`/tmp/gdterm-proxy-final-desktop-build.log`。
- i18n、层边界自测、编码、危险命令、源码清单、功能映射、UI规范、14项许可回归退出0。完整原生all加入真实SOCKS5密码认证到隔离SSH执行命令、路由密码保存与主密码改后读取，继续验证。
- `41ac475`最终完整原生`/tmp/gdterm-proxy-all1/result.json`退出0；产品/共享/平台程序集摘要已核对一致。SOCKS5夹具确实要求用户名密码认证、只转发隔离本机SSH，实际验证主机密钥并运行远端命令；路由窗口输入密码后落盘gdp1、同源Store重读值一致，主密码窗口修改后gdp1仍能解密。全部既有SSH/SFTP/传输/脚本/本地PTY/锁定场景一起通过。仓内留native-ui-result.json。
- 已推送41ac475，CI run 46554606183继续监控，尚不以本地成功替代远端验收。

## 遗留事项

本包不把主机名混淆称为加密，不修改OTP旧格式；不替代各平台真机与剩余现代工作区迁移。

## 验收结果

41ac475 / CI run 46554606183 五个任务全部 success：经典 verify、ssh-jump 和 Windows/Linux/macOS 现代契约/发布。实现、安全格式、失败不降级、主密码重包与真实 SOCKS5/SSH 认证契约一致。native-ui-result.json 保存最终同摘要原生 all 证据。

命中项：代理密码真实认证加密、旧格式安全升级、失败原字节保留与锁定密文防误用。留痕位置：ARCHITECTURE.md、docs/CROSS-PLATFORM.md。
判定：非平凡安全改动已记录当前边界，baseline_mode=off。Win7 VM 和 Windows/macOS 真机、剩余工作区沿路线图继续。
