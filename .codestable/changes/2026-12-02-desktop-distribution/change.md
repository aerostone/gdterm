---
doc_type: change
kind: feature
slug: 2026-12-02-desktop-distribution
status: accepted
mode: standard
summary: 现代自包含客户端的三平台发布包与原生启动入口
tags: [cross-platform, distribution, desktop]
risk:
  level: medium
  reasons: [发布产物完整性, Unix执行权限, 用户应用菜单写入]
model_route:
  strategy: retain-high
  reason: 发布完整性和跨平台启动需要结合实际构建与原生证据在当前会话实现验收
contract:
  include: [tools/desktop-distribution/**, desktop/Gdterm.Desktop/Gdterm.Desktop.csproj, .github/workflows/ci.yml, docs/CROSS-PLATFORM.md, .codestable/architecture/ARCHITECTURE.md, .codestable/roadmap/cross-platform/**, .codestable/changes/2026-12-02-desktop-distribution/**]
  exclude: [src/**, desktop/Gdterm.Shared/**, desktop/Gdterm.Platform/**]
  preexisting_changes: [.codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md, .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md]
  architecture_impact: update
  architecture_reason: 三平台发布流程增加平台容器与用户级Linux菜单入口，不复制业务逻辑
  architecture_refs: [ARCHITECTURE.md]
  requirement_impact: unchanged
  requirement_reason: 落实现有跨平台分发目标，不改变连接或安全业务规则
  requirement_refs: []
  context_refs:
    design: [.github/workflows/ci.yml, desktop/Gdterm.Desktop/Gdterm.Desktop.csproj]
    impl: [desktop/Gdterm.Desktop/Gdterm.Desktop.csproj, .github/workflows/ci.yml]
    accept: [desktop/Gdterm.Desktop/Gdterm.Desktop.csproj, docs/CROSS-PLATFORM.md]
  artifacts: []
  evidence_ledger: false
  baseline:
    git_head: fd408eaa3f1d46654209aa708fb46fd71240a0d8
    dirty_hashes:
      .codestable/changes/2026-11-30-ui-business-boundaries-audit/change.md: 18d29903f8022a659e539e5409e3976e3c410aafe0c70d978f17d7700e0a8c42
      .codestable/compound/2026-11-29-explore-multihop-upload-gaps.md: d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2
---

# 现代桌面三平台分发

## 目标与边界

现有CI已自包含发布Windows/Linux/macOS，用户无需另装.NET，但上传的散文件夹缺少原生启动容器，Unix执行权限也不能依赖artifact ZIP保留。本切片将现有发布目录包装为Windows便携ZIP、Linux tar.gz及macOS app tar.gz，并在对应系统验证解压后启动。

不实现安装器、签名/公证、自动升级、RDP或新连接协议；不改变默认数据路径或共享数据格式。现代入口继续使用现有用户数据根，显式`--data-dir`仍可指定便携数据。Win7产品和打包脚本保持原状。

## 0. 术语约定

- 发布目录：现有dotnet publish及PackageDistributionLicenses生成的自包含目录，含许可证、源码和运行时。
- 发布包：包装该目录的独立归档，不等于GitHub Release公开发行。
- Linux菜单安装：当前用户XDG数据目录中的gdterm.desktop，指向当前解压目录；卸载只移除本工具安装的菜单项，不删除程序或用户数据。

## 行为增量

- ADDED：Windows ZIP、Linux tar.gz和macOS `.app` tar.gz，附版本/RID/文件哈希清单及归档SHA-256；Unix包显式保留启动权限，macOS包含Info.plist及现有品牌图标。
- ADDED：Linux可从任意工作目录运行`gdterm`，可显式安装/卸载当前用户菜单项；空格、引号和百分号路径可用，不需要root或Python运行时。
- MODIFIED：CI对每个平台发布包运行解压/内容/实际启动验证，上传归档及证据；本地Linux以X11虚拟显示打开已打包的真实界面。

## 设计与契约

### 1. 决策与约束

沿用现有dotnet publish、许可与对应源码归档，再用Python标准库处理平台容器。不新增NuGet、打包框架或系统安装依赖。输入必须是完整自包含目录；缺少apphost、托管程序集、runtime或许可/源码证据时拒绝。包内拒绝符号链接和用户数据目录，不将开发机data/logs混入分发。输出不能覆盖源发布目录或现有用户文件。

Linux启动器只定位自身app目录并透传参数；菜单脚本只写当前用户applications目录，不复制程序、不用sudo、不注册URL协议、不隐式改PATH。已存在其他内容的菜单项拒绝覆盖；重复安装幂等，卸载仅删除与当前包路径匹配的菜单项。

Exec依次经过key-file字符串解码和参数解析，引号、美元和反引号必须覆盖两层转义，字面反斜线四层。验收用Linux菜单相同的GLib API加载原始文件、确认Exec存在，再真实启动；不能以desktop-file-validate对原始Exec的静态判定代替系统菜单解析。旧GLib 2.64接受了未覆盖两层的字符串，但2.80起实测无法读取Exec；该兼容差异以两版真实解析/启动回归及Ubuntu CI校验。

macOS使用标准Contents/MacOS与Resources容器，apphost及其依赖留在同目录；从现有256px PNG生成ICNS，保留同源商标素材。Windows为现有apphost设置已有ICO资源。包版本来自明确的构建版本参数，不以本机时间推测。仅接受明确支持的六种RID（win/linux/osx的x64/arm64），CI当前仍验证win-x64/linux-x64/osx-arm64。

### 2. 名词与编排

现状：CI发布目录 → 上传散文件；没有包级校验与解压启动门。
变化：现有发布及许可门 → 校验输入 → 构造平台目录/清单 → 临时文件写归档后原子发布 → 解压并验证清单与权限 → 启动同一apphost验证既有CLI退出码 → 上传包/证据。Linux另验证真实窗口和菜单安装往返。

名词与接口：`package.py --publish DIR --rid RID --version VERSION --output DIR`返回归档路径；输入错误非零且不产出看似有效的包。`smoke.py --packages DIR --rid RID --evidence-dir DIR [--native]`验证完整包和CLI拒绝未知参数的既有退出2；仅Linux `--native`在可用X11环境中打开真实`--ui-smoke`并关闭，缺显示不伪造成功。打包/测试留在tools/desktop-distribution，不向业务层新增类型。

挂载点：CI现代矩阵的Publish后增加打包与解压冒烟；现代csproj增加Windows apphost图标；Linux包的显式菜单脚本；macOS Info.plist的CFBundleExecutable。

### 3. 结构健康度与微重构

##### 评估

- 文件级：现代csproj约30行，仅发布属性与许可target；新增图标属性不混入业务。
- 文件级：ci.yml已有多个独立job，本次仅修改现代矩阵的发布/上传步骤，复用现有构建和环境。
- 目录级：tools按专项目录组织；新增desktop-distribution独立归属，不继续摊平根目录。模板与测试随本工具，不引入全局helper。
- convention搜索未发现相关目录/命名约定。

##### 结论：不做

### 4. 验收契约

- scenario-01：三平台真实自包含发布经打包后，解压清单哈希、运行时、原许可及源码内容均完整；Unix apphost/启动器有执行位；未知参数实际返回2而非缺运行时失败。
- scenario-02：Linux从包含空格/中文/引号/百分号的路径及不同工作目录启动，并保留显式参数；真实窗口含原生VT绘制，正常关闭退出0。
- scenario-03：隔离XDG用户目录安装菜单，再通过桌面文件执行程序；重复安装不重复，卸载只删除自己的菜单项，其他包路径/用户文件及数据保留；不合法XDG或冲突内容明确失败。
- scenario-04：缺运行时、许可证、源码或含symlink/data的输入不生成有效包；坏包/篡改清单验证失败；失败不覆盖已有包或现有目录。
- 反向核对：无新增业务副本、安装时无root/网络/密码输入、未把Win7迁到net10；macOS打包和apphost契约不声称Finder/Gatekeeper或签名/真机已验收。

### 5. 与架构文档的关系

回写现代发布链、平台容器及菜单与用户数据分离原则；路线图新增分发切片。platform-adapters整体保留in-progress，release-parity仍planned。

## 执行计划

- [x] S1：发布容器及失败边界（退出：包结构/输入/哈希/权限/原子发布回归通过）。
- [x] S2：Linux启动与菜单生命周期（退出：特殊路径、实际桌面文件启动、安装卸载冲突和数据保留验证通过）。
- [x] S3：三平台CI挂载和当前构建验证（退出：真实自包含包启动、Linux原生窗口、CI三平台包验证通过）。
- [x] S4：按证据更新架构/路线图并验收（退出：门禁通过且未覆盖项明确）。

## 执行证据

- S1 RED：`python3 tools/desktop-distribution/test_distribution.py`退出1，缺少打包模块；随后S1/S2纯契约回归10项退出0，包含六RID容器、缺失/篡改、路径穿越、无覆盖和Linux特殊路径启动/安装卸载。
- 本地现代linux-arm64自包含publish退出0，许可55组件147文件及当前源码归档校验通过；现有共享源码4条发布告警，未新增业务代码。真实linux-arm64发布包的原生专项在`/data/tmp/gdterm-distribution/evidence-04`退出0，401文件清单/权限、未知参数退出2、171参考像素、主窗口关闭退出0、特殊路径应用菜单启动、默认用户库初始化及菜单卸载保留数据通过。最终源码快照重打包后的专项在evidence-final继续核对。
- 原生失败及修正：首轮desktop-file-validate发现特殊路径引号转义多一层，按系统校验修正并用`/bin/sh`接脚本路径避免GLib对首个含百分号命令的发现问题。夹具Alt+F4偶发被送给客户端而未关闭；替换为真实WM_DELETE_WINDOW请求并等待进程结束，使用旧libxdo的close_window曾触发X_DestroyWindow错误，已移除。冷启动portal采用既有专项同样的就绪等待。未把任何失败运行记为通过。
- 契约补充：12项回归全部退出0，增加tar路径穿越/symlink和丢失Unix执行位反例。分层及反例、编码、安全门、i18n、UI静态门、token、feature-map、许可14项、Python语法和差异检查均通过。

用户已授权按推荐值继续全部实现、无需逐项询问；本设计沿已批准跨平台路线落实分发切片，范围和常规实现选择按现有授权推进。

- 最终本地：publish-final源码校验退出0；packages-final归档重建后，evidence-final原生专项退出0并确认菜单应用进程在关闭后结束。401文件完整性、执行位、系统菜单实际启动和数据保留通过，详见local-validation.json。

- 首轮远端9d006d8：GitHub 46770333721的经典Windows和三平台现代任务均成功；ssh-jump的完整原生all成功，但新增菜单专项gtk-launch退出2（no such application）。Ubuntu24.04/GLib2.80容器复现原文件Exec无法读取；全量双层转义后2.64/2.80均能实际启动特殊路径中的脚本。契约测试据此增加系统GLib解析/实际子进程及参数数量断言，保留原安装/冲突/卸载验证；静态工具对Exec和实际GLib解析不一致，不再将它用作该项的验收事实源。规范参考：https://specifications.freedesktop.org/desktop-entry/1.5/exec-variables.html 。容器默认seccomp因宿主close_range返回EPERM阻止子进程，独立验证容器使用seccomp=unconfined、无网络和只读仓库挂载后12项退出0；本机12项也退出0。修复后完整原生与远端重跑待确认，首轮失败不记作完成。

- 修复后本地：重发linux-arm64包并校验当前源码，evidence-glib-fixed-02原生专项退出0；GLib加载原文件、gtk-launch真实启动、401文件权限/哈希、171参考像素、正常关闭、进程结束及卸载保留密码库均通过。此前一次Xvfb被根分区满阻断，已将本任务旧验证缓存移动到/data并保留，释放空间后完整重跑成功；不把环境失败算通过。当前local-validation.json为修复后的包及结果，远端完整重跑待确认。

## 验收结果

- 构建与远端：实现9d006d8、菜单兼容修复d6a4021已推送；最终提交d6a4021的GitHub Actions 46774606283五项任务和AppVeyor 55205278（0.1.636）全部success。三平台真实Release自包含发布、许可55组件147文件及对应源码校验均通过；GitHub包版本0.1.194来自该workflow的run_number，与AppVeyor自身编号分别记录。
- 接口契约：六RID容器测试通过，实际启动范围win-x64/linux-x64/osx-arm64及本机linux-arm64。Windows归档400、Linux401、macOS400文件清单完整；缺少运行时/许可/源码、RID错配、篡改、路径穿越、symlink、执行权限丢失和覆盖现有文件均有拒绝回归。包与校验文件的上传目录也已通过HTTP范围读取核对，校验值吻合目标主机证据；未把该项说成再次下载全包校验。
- 行为与决策：Win7仍为net462/WinForms，现代端使用自包含net10/Avalonia；没有引入第二套业务实现或更改默认用户数据根。菜单只有显式安装/卸载；冲突拒绝、重复操作幂等、无root/网络/Python运行依赖；两层Exec转义由GLib实际加载和启动验证。
- 场景01通过：三平台解压后apphost在不存在的DOTNET_ROOT下实际执行既有CLI契约，均退出2并输出预期错误；macOS另以plutil验证Info.plist。证据distribution-validation.json。
- 场景02通过：Linux ARM64本机及x64 CI从包含中文、空格、百分号、引号、美元、反引号、反斜线的目录启动；终端171参考像素、正常关闭退出0。参数透传契约及GLib2.64/2.80真实脚本启动通过。
- 场景03通过：最终CI在Ubuntu26.04真实gtk-launch打开工作区、初始化默认用户密码库，正常关闭并确认进程结束；卸载菜单后密码库保留。冲突/重复/非法XDG/其他文件保留的契约通过。Windows共12项中的10项通过、2项Unix专属跳过，Linux/macOS各12项通过，未将跳过写作执行。
- 场景04通过：打包输入、解压路径、哈希、无覆盖和Unix权限反例均由最终代码回归。失败首轮保留记录并经修复重跑，最终没有未处理失败。
- 整体回归：net8/net10共享断言分别Linux各1365、macOS各1363、Windows各1349；经典Windows1844条单测零失败、10组UI冒烟、6组×78页=468份显示矩阵零失败。Linux完整原生all、三跳、SFTP、转发、多会话、tmux/screen及命令传输均通过。证据ci-log-validation.json和ci-native-all-result.json。
- 术语与结构：打包/验证工具归tools/desktop-distribution，平台容器与业务生命周期分离。architecture已更新分发链及GLib转义事实，roadmap仅desktop-distribution标done；requirement不改现有能力愿景。baseline_mode=off，无基线入队；telemetry未启用，不新增目录。用户已有全部实现、验证及提交推送授权，本切片按该授权验收。

命中项：跨平台发布容器、Linux菜单生命周期及桌面文件双层解析兼容。
留痕位置：architecture/ARCHITECTURE.md“现代平台分发（2026-12-02）”。
判定：非纯机械；结论已落架构文档，过程和失败重跑证据留在本包，不重复创建compound。

## 遗留事项

本切片没有失败遗留。Windows/macOS完整桌面交互、Win7 VM、Wayland及真实输入法/不同设备DPI尚未验收；macOS Finder/Gatekeeper、签名/公证、安装器、升级和剩余架构组合的真实启动仍单列。RDP适配未实现，platform-adapters与desktop-workspace保留in-progress，release-parity保留planned；不把三平台包交付等同于整个跨平台产品完成。
