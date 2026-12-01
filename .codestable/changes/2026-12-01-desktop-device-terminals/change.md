---
doc_type: change
kind: feature
slug: 2026-12-01-desktop-device-terminals
status: accepted
mode: standard
summary: 两宿主同源 Telnet 和串口终端及现代设备连接工作流
risk: {level: high, reasons: [network_protocol, hardware_io, cross_module, session_lifecycle]}
contract:
  include: [src/Gdterm.Terminal/**, src/Gdterm.Core/Models/SerialConfig.cs, src/Gdterm.Core/L10n/L10n.cs, src/Gdterm.Connections/**, src/Gdterm.Tests/**, desktop/**, tools/**, .github/workflows/ci.yml, docs/CROSS-PLATFORM.md, .codestable/architecture/**, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-01-desktop-device-terminals/**, .codestable/changes/2026-12-01-shared-otp/**]
  exclude: []
  architecture_impact: update
  architecture_reason: 现代端复用既有Telnet/Serial会话和协议工厂，输入仍经共享TerminalView和CommandGate
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 补齐既有设备终端的跨平台工作区和存储完整性
  requirement_refs: []
  context_refs:
    design: [src/Gdterm.Terminal/TelnetSession.cs, src/Gdterm.Terminal/SerialSession.cs, src/Gdterm.Core/Models/SerialConfig.cs]
    impl: [src/Gdterm.Terminal/TelnetSession.cs, src/Gdterm.Terminal/SerialSession.cs, src/Gdterm.Connections/ConnectionWorkspace.cs]
  accept: [tools/cross-platform-smoke/run.py, tools/cross-platform-smoke/devices.py, src/Gdterm.Tests/Connections/ConnectionStoreJsonTests.cs]
  artifacts: []
  evidence_ledger: false
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  baseline:
    git_head: dabc70427f558ef07114942854a274084864124b
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---
# 同源设备终端

## 目标与边界

用户已授权按推荐值连续完成和验证。OTP提交dabc704自己的CI仍在跑，尚不提前验收。本包复用原Telnet/Serial源码，修复分包/编码/生命周期/串口字段丢失，再接现代界面。RDP与发布、宏日志等工作区继续后续迁移。

## 行为增量

- MODIFIED：Telnet IAC协商与子协商跨包保留，UTF-8/配置编码增量解码、IAC转义、读写错误退出且仅一次断开。
- MODIFIED：串口增量编码解码、失败资源回收和断开竞态保护；串口完整选项保存重开不丢失。
- ADDED：现代Telnet/Serial新建编辑、已有配置打开、终端输入/缓冲搜索、手动重连/断开、串口Break及锁定控制。

## 设计与契约

Telnet保持原最小NVT策略：DO回WONT、WILL回DONT，DONT/WONT不循环应答；IAC/SB/SE/转义状态跨字节块保留，未知单字节命令不吞随后文本。现有配置编码提供Decoder，双字节中文不得变Latin1或半字符；SendBytes的IAC数据字节转义，发送失败不可吞掉。Connect/Dispose互斥安装资源，网络等待不占UI锁；关闭/连接失败回收socket/串口，断开只通知一次，后台读取不从被清空的字段取资源。输出缓存有界并包含未换行尾部，不在持锁状态调用事件。

新增DeviceSessionFactory只负责Telnet/Serial选择，经典TerminalSessionFactory与现代DevicePane共用，避免把Windows本地PTY代码链接到现代端。串口校验归SerialConfig.Validate，两宿主及ConnectionWorkspace调用；完整保留port/baud/data/stop/parity/handshake/read/write/dtr/rts/newline。ConnectionWorkspace.SaveDevice在不改变已有协议的前提下保存，保留凭据/路由/metadata，输入错误不落盘；Telnet已有跳板继续沿TunnelManager和CredentialResolver，不把有路由配置默默改直连。

现代新增设备编辑入口，协议只提供Telnet/Serial，SSH编辑继续原入口；设备页只做布局与调度，真正会话沿原ITerminalSession。TerminalView仍负责VT、键鼠和CommandGate；Telnet明示明文连接，串口权限/不存在端口给出真实错误。配置/会话锁定重验，连接中关闭不留下后台已连接会话。串口Break显式按钮，无法由普通按键误触。手动重连创建新session，不复用已Dispose对象。串口硬件测试通过Unix伪终端进行实际双向字节往返，不能代替各OS物理设备验收。

## 执行计划

- [x] D1：Telnet/Serial共享传输修复、增量协议/编码与失败/关闭/真实网络回归。
- [x] D2：串口完整持久化、共享设备保存/校验、现代编辑/会话/路由适配。
- [x] D3：两运行时契约、经典构建、真实TCP/伪串口与原生保存/取消/锁定/重开、CI和独立验收。

## 验收契约

Telnet每种分包边界、协商不循环、SB与IAC转义、中文编码、真实socket双向与断开；串口实际PTY中文分包和回写、读写失败与释放。所有串口属性磁盘往返，坏数据拒绝不覆盖，已有其他字段不丢；现代UI创建/重开/取消/真实设备页和锁定通过。原有SSH/传输等回归、net462编译和五项CI均有结果，未验硬件平台保留。

## 执行证据

Astrolabe find_refs已调用，当前无C# LSP且词法漏调用；按项目约定回退源码和项目工具。SerialConfig原有ReadTimeout/WriteTimeout/DtrEnable/RtsEnable/NewLine均未参与ConnectionStoreJson序列化；Telnet FilterIac丢截断IAC、逐字节转char，SerialSession逐包UTF8.GetString，已确认根因。

- D1/D2 RED：`/tmp/gdterm-devices-red1.log` 的 `all serial options survive disk roundtrip` 失败；新增传输回归确认旧单包 IAC/UTF-8 模型不满足分包契约。修复后真实 TCP 协商/中文/IAC 转义、Linux Unix PTY 中文和反向输入均通过。
- 原生输入失败 `/tmp/gdterm-device-native8/devices.log` 显示全部键盘字符已进入会话；测试服务端误把 TCP `recv` 当成完整消息。改成累积字节后 `/tmp/gdterm-device-native9/result.json` 退出 0。临时逐键日志已移除，产品不记录输入内容。
- 编辑器 RED：`/tmp/gdterm-device-protocol-red2` 尝试切换已有协议后保存，窗口未关闭；已有连接协议在共享保存层固定，现编辑器同步禁用切换。GREEN：`/tmp/gdterm-device-complete2/result.json` 退出 0，包含新建取消/无效输入/真实提交、已有协议固定、串口完整字段保存、Telnet/串口真实输入、串口锁定阻止输入并释放端口、解锁重开及正常退出。
- 最终 net8/net10 共享契约各 1203 条断言通过，退出 0：`/tmp/gdterm-device-contracts-net8-final.log`、`/tmp/gdterm-device-contracts-net10.log`。现代桌面与 DesktopContracts 构建退出 0；`tools/csc-check.sh` 退出 0，经典 441 个源文件和 14 个工程清单通过。
- 分层门及九项反例、i18n、命令闸门、编码、UI 规范、token 和功能映射检查退出 0。未运行物理串口、Win7 VM 和 Win/macOS 原生 UI；这些不纳入本包的硬件完成声明。
- 全量原生首次在 GTK 目录选择器文本读取处失败，截图显示路径已正确输入但 CLIPBOARD 仍是 sentinel；增加对实际选中文本 PRIMARY 的精确核对，仍校验选择器提交后返回路径。`/tmp/gdterm-device-routes2/result.json` 专项退出 0；完整原生复跑中，不把首跑失败标为通过。
- 旧 OTP 提交 dabc704 的五项 Actions 中四项通过，Windows verify 因 UI smoke 外层 6 分钟超时失败；日志确认前 5 分钟重复运行单测、余下仍有采集进展。专用 `--ui-smoke`/`--ui-matrix` 路由提前，单测由独立步骤执行，外层兜底 15 分钟，保留内部无进度看门狗。AppVeyor 55198057 的 UI 和测试通过，但 FreeRDP NOTICE 由 PS5.1 写入 BOM 后被编码门拒绝；改为显式无 BOM UTF-8，并归一化缓存中的同一 NOTICE。均等待新提交 CI 复验。

- 完整原生最终 `/tmp/gdterm-device-all-final/result.json` 退出 0；渲染像素、SSH、主机密钥、凭据、SFTP、登录脚本、路由/代理、目录和命令输出传输、工具/缓冲、本地 PTY、设备、选择器锁定、OTP、主密码修改全部通过。结果与构建摘要留存在 `evidence/native-result.json`。经典 14 工程分别编译退出 0（`/tmp/gdterm-device-projects-final.log`）；14 项许可回归退出 0（`/tmp/gdterm-device-license-tests.log`）。CI 和独立验收待完成，因此 D3 仍不勾选。

- CI 38ad1f5：三个 OS 契约/PTY/许可发布与 Linux 完整原生/多跳集成通过；AppVeyor 55198823 / 0.1.620 通过，NOTICE 无 BOM 修复有效。Windows verify 的构建、单测、UI/tree 和八格矩阵通过，仅像素门 notification-center 一张失败：专用 UI 路由不再执行 ObservabilityTests，原基线隐式依赖该单测的两条随机通知。测试侧增加锁内快照/替换/恢复的固定通知夹具，有数据场景保持原像素基线，并独立覆盖空态与对应已审图基线；不修改产品清空接口或放宽像素阈值。旧有数据截图与新空态截图分别匹配基线；等待新提交真实 Windows UI 复验，D3 继续保持未完成。

- AppVeyor a5f997a / 55198984 单测失败，不能标绿：主密码真实中断子进程超过 30 秒时调用 Kill 后未 WaitForExit，Windows 异步退出仍持有 `.master-password-change.lock`，finally 清理目录异常掩盖超时原因。将正常等待改为有界 60 秒，终止后再有界等待 10 秒回收，并在错误中记录中断阶段；保持测试失败真实可见，不捕获后当通过。仅修测试进程生命周期，主密码产品事务不变。GitHub 同提交已通过对应单测，继续等待通知像素结果后推送此修复。

- 832ab3a 仍未通过：Linux routes 截图显示第二个目标 `[127.0.0.1]:port` 的主机确认框已出现，`wait_gone` 按相同标题将下一跳误认为上一窗口仍未关闭。新增可选窗口 ID 匹配，连续主机确认仅等待当前窗口关闭，不改变产品主机密钥校验。AppVeyor 55199032 的锁占用清理异常仍然存在，说明前次终止回收修复不足以确认根因；增加中断阶段/子进程退出/恢复日志，临时目录清理最多重试 5 秒，原始测试异常始终保留。产品失败不会因清理容错变成通过。继续用真实 routes 和新 CI 验证，不提前验收。

- 1d0dd4d 的原生/路由/SSH/SFTP/转发/多会话通过；ZMODEM 外层 60 秒失败，日志显示耗时仍在主密码契约而非传输，尚未启动 sz。tools/zmodem-smoke/Program 将完整共享契约收至显式 `--contracts` 分支，普通 sz/CRC16 和三跳传输按原协议检查直接运行；各 OS 原有独立契约步骤保持完整，传输 watchdog 不放宽。AppVeyor 已完成 vault/secrets/config/committed 四个真实中断点退出与恢复，继续跑其余检查。

- Windows 矩阵实际 6 格 × 78 页 = 468 dumps 全部布局断言通过，失败原因是新加 notification-center-empty 未同步登记 `tools/ui-matrix-ratchet.txt`；已补登记，保留棘轮规则。ZMODEM 本地 `GDT_FRAMEWORK=net10.0 GDT_SZ=/tmp/gdterm-lrzsz/root/usr/bin/sz python3 tools/zmodem-smoke/run.py` 退出 0，CRC16/32、三层交互 SSH、免安装 Python、目录、命令输出、取消、断线与续传全部通过；显式共享契约仍 1203 断言退出 0。AppVeyor 55199088 / 0.1.623 全部通过。

- ea53cb8 AppVeyor 55199164 的原始异常终于可见：`Password change did not enter its transaction.`，来自并发用例 `entered.Wait(10000)`，不是中断子进程。原 finally 仅释放检查点，等待 pending 写在 finally 外，入口超时时跳过等待，后台事务仍持锁而目录清理失败；前述子进程修复未覆盖此路径。将 pending 等待放入 finally，保证失败也等事务回滚结束后再 Dispose 事件/清理目录；进入和释放检查点均保持有界 60 秒，兼容 AppVeyor 较慢的真实 KDBX 重加密。产品事务不变，原始超时仍判失败。

## 验收结果

最终产品代码 b3798ac：GitHub Actions run 46594753844 的五个任务全部 success；AppVeyor 55199193 success。经典 net462 构建/单测、双向密码库、UI/tree/128张像素、6格×78页矩阵、性能和静态门全部通过，三OS现代契约/真实PTY/许可发布与Linux完整原生、多跳SSH/SFTP/转发/多会话/ZMODEM集成全部通过。中间失败及根因保留在执行证据，不将取消/失败的旧run当通过。

独立干净工作树 /tmp/gdterm-accept-a5f997a 重新构建产品、锁定宿主和凭据夹具退出0，完整原生all退出0；本包 evidence/acceptance-result.json 留档实际结果、构建摘要和最终CI状态。设备表单取消/非法输入/保存、已有协议固定、串口所有字段往返、真实TCP/UnixPTY双向输入、锁定阻止输入与释放端口、解锁重开与退出均通过。a5f997a以后仅测试/文档调整，产品源码与独立原生证据一致。最后net8/net10共享各1203断言退出0，经典14工程分别编译退出0，14项许可回归和分层九项反例通过。

接口、增量协议/编码、生命周期、失败不默默直连、存储完整性与界面分层符合设计。通知测试固定数据隔离恢复，连续主机提示按窗口ID等待，异步事务测试在失败路径仍等待结束；下载实际Windows矩阵产物重跑全绿，不放宽产品或视觉容差。

命中项：同源设备传输、完整配置持久化、跨宿主状态与测试生命周期。
留痕位置：ARCHITECTURE.md 的设备终端与验证约定、docs/CROSS-PLATFORM.md 的设备范围。
判定：非平凡协议/生命周期与跨宿主改动已有架构和证据记录；baseline_mode=off。

## 遗留事项

串口实测使用Linux UnixPTY，未运行物理串口、Win7 VM、Windows/macOS真机原生UI和Linux Wayland。CI的三OS构建/契约不能替代这些硬件验收。宏/日志、RDP、发布系统集成和release-parity继续在跨平台路线图中保持未完成；OTP与设备两切片验收不代表全部跨平台改造完成。
