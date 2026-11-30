---
{
  "doc_type": "change",
  "kind": "issue",
  "slug": "2026-11-30-open-source-distribution",
  "status": "accepted",
  "phase": "analyzed",
  "mode": "standard",
  "severity": "P1",
  "risk": {
    "level": "medium",
    "reasons": [
      "distribution_license",
      "packaging"
    ]
  },
  "contract": {
    "include": [
      ".gitattributes",
      "LICENSE",
      "NOTICE",
      "THIRD-PARTY-NOTICES.md",
      "licenses/**",
      "tools/package-licenses.py",
      "tools/test-package-licenses.py",
      "tools/pack-source.py",
      "tools/pack-release.ps1",
      "tools/pack-release.sh",
      "tools/build-freerdp.ps1",
      "desktop/Gdterm.Desktop/Gdterm.Desktop.csproj",
      "appveyor.yml",
      ".github/workflows/ci.yml",
      "docs/LICENSING.md",
      "docs/BUILD.md",
      "docs/CROSS-PLATFORM.md",
      ".codestable/changes/2026-11-30-open-source-distribution/**"
    ],
    "exclude": [],
    "preexisting_changes": [
      ".codestable/architecture/ARCHITECTURE.md",
      ".codestable/changes/2026-11-30-shared-ssh-desktop/change.md",
      ".codestable/compound/2026-11-29-explore-multihop-upload-gaps.md",
      ".codestable/roadmap/cross-platform/cross-platform-items.yaml",
      ".codestable/roadmap/cross-platform/cross-platform-roadmap.md",
      ".github/workflows/ci.yml",
      "desktop/Gdterm.Desktop/Dialogs.cs",
      "desktop/Gdterm.Desktop/Gdterm.Desktop.csproj",
      "desktop/Gdterm.Desktop/Program.cs",
      "desktop/Gdterm.Desktop/SshWindow.cs",
      "desktop/Gdterm.Desktop/TerminalCanvas.cs",
      "desktop/Gdterm.Desktop/TerminalImeClient.cs",
      "desktop/Gdterm.Desktop/TerminalView.cs",
      "desktop/Gdterm.Shared/Gdterm.Shared.csproj",
      "docs/CROSS-PLATFORM.md",
      "src/Gdterm.Core/L10n/L10n.cs",
      "src/Gdterm.Terminal/Gdterm.Terminal.csproj",
      "src/Gdterm.Terminal/SshSessionFactory.cs",
      "src/Gdterm.Terminal/TerminalSessionFactory.cs",
      "src/Gdterm.Tests/Gdterm.Tests.csproj",
      "src/Gdterm.Tests/Program.cs",
      "src/Gdterm.Tests/Security/CommandPromptPolicyTests.cs",
      "src/Gdterm.UI/Gdterm.UI.csproj",
      "src/Gdterm.UI/Services/DangerousCommandPrompt.Policy.cs",
      "src/Gdterm.UI/Services/DangerousCommandPrompt.cs",
      "tools/check-i18n.py",
      "tools/check-sec-gate.py",
      "tools/cross-platform-smoke/run.py",
      "tools/zmodem-smoke/Program.cs",
      "tools/zmodem-smoke/ZmodemSmoke.csproj",
      "tools/zmodem-smoke/run.py"
    ],
    "baseline": {
      "git_head": "3fed47d445d9a8b9d63c3f037d51d73058c8dd84",
      "dirty_hashes": {
        ".codestable/architecture/ARCHITECTURE.md": "c6dd89ffe2f2ec39a3c74b928934d43597b145dce73823f70877b08a295a8afa",
        ".codestable/changes/2026-11-30-shared-ssh-desktop/change.md": "4b92789a83c90510b0e830a5ed412bfdbb14c133eee21be2fb6411dcda1eb667",
        ".codestable/compound/2026-11-29-explore-multihop-upload-gaps.md": "d5c9fc90fe329fec2292201b19b7c3fc867f120d3b43d871b19cfe2896fe9ef2",
        ".codestable/roadmap/cross-platform/cross-platform-items.yaml": "b334dc8a1b0991be7be426ff66eb76d940661e9cf6439d3007187e0aba1bb114",
        ".codestable/roadmap/cross-platform/cross-platform-roadmap.md": "780088f8ede6822124763be87eccdad48ede0ce169fcf171fd64e296bf59e290",
        ".github/workflows/ci.yml": "f475dcab8ec70f48c56fb21e08641bb1980e6bc236be7069a269769ce2e4e53e",
        "desktop/Gdterm.Desktop/Dialogs.cs": "def18d6fb77738590fc752f7958ae97ab8a0de4cc8da063bb373094a26d503a6",
        "desktop/Gdterm.Desktop/Gdterm.Desktop.csproj": "b05220aad6ab1dc652151598adb6d0bd2e46507e1d4e457b4e5718eaad274264",
        "desktop/Gdterm.Desktop/Program.cs": "167b5d7989f60554a690448fe4bfae88a099c64855cce2d11728d95e2760dc67",
        "desktop/Gdterm.Desktop/SshWindow.cs": "edbc628ef36984c109a7f24dfb42fea847758d1ffb9034427d92a14e9de54857",
        "desktop/Gdterm.Desktop/TerminalCanvas.cs": "52f10bb34884fb000de0721a8e282bb96dffa4393ea3bddff417392e0ac8a063",
        "desktop/Gdterm.Desktop/TerminalImeClient.cs": "54de6fe588ca4c376146d2a47417b0347ee5c750167838497beec02cf8f2204e",
        "desktop/Gdterm.Desktop/TerminalView.cs": "de15f9b948246f389e02b980842526a88473693a0b67a138e570a8b454be3802",
        "desktop/Gdterm.Shared/Gdterm.Shared.csproj": "f80f9f0ddb97b9e21f5c132e98ae8b623ca54f69ddabce86f2e35c46f2aa2af2",
        "docs/CROSS-PLATFORM.md": "616e9b7ac56eeebc88f10c84098d611e81a908aab308607f89459e59c900e9cb",
        "src/Gdterm.Core/L10n/L10n.cs": "3556ad510f8b00192be318bc124ebbf2bc0a05430ad5502a3ccc32b9e01e1306",
        "src/Gdterm.Terminal/Gdterm.Terminal.csproj": "978682eff1a85141434ed0577c73773f0c941d5899095d4049fc75eb149f00e6",
        "src/Gdterm.Terminal/SshSessionFactory.cs": "a401939edddf01535afbdbe69a98bb65c552d39c9eb6972bd5d9a244b0d5aeee",
        "src/Gdterm.Terminal/TerminalSessionFactory.cs": "cd43c59192aa85ae1b3e8baa1446841cc6367bc9ea8b7b77ff575ba077f5b6a6",
        "src/Gdterm.Tests/Gdterm.Tests.csproj": "52d9202826edde04cba4b244846aa475d14f5e8369a0549516498e3409073602",
        "src/Gdterm.Tests/Program.cs": "46bd696937fa95fc71aefe607a2bced63ef34c03022f9845a276e79dee836d39",
        "src/Gdterm.Tests/Security/CommandPromptPolicyTests.cs": "bae4e8eb68c7acf5263adf9a6dc52b6a00e952e40dccbaaf984212220149746b",
        "src/Gdterm.UI/Gdterm.UI.csproj": "9393ae32d858aef2e1005b61b82b1495d73e70e0a6f5de42713026d209224bb3",
        "src/Gdterm.UI/Services/DangerousCommandPrompt.Policy.cs": "366c17d3fd19c8557af444b832293a8f311bb7c86b968097f4a8ce36e0f3867b",
        "src/Gdterm.UI/Services/DangerousCommandPrompt.cs": "e0ad52b65d02ffd99bbbe2842a13fa6abcee994106127f743aa7de0460e89e32",
        "tools/check-i18n.py": "f9b22e67f6e1868bf44434b4e3cd01c6252737446b2ad65e62999b6d3159fead",
        "tools/check-sec-gate.py": "7c5cf0529682e5e2b2774e31227a55510c356a977fc4d93117e46e4547bf6add",
        "tools/cross-platform-smoke/run.py": "7529b1bd0d13f5fde317ab3f6544cba3db59d42ad4101fd8c06fc1786022c365",
        "tools/zmodem-smoke/Program.cs": "08209e57cb4b49faccda22bfe620010fe1db5328c932898ae8c3ef9b31146ebf",
        "tools/zmodem-smoke/ZmodemSmoke.csproj": "030c3bf11b9a6326cfb7e82d4c87e96e0f631ca9095689bd7c92fbb2479ab697",
        "tools/zmodem-smoke/run.py": "0786a11e8ec86ee56b1cbe63225741b2fd1b929bcccb57488af8bfac90f6dd17"
      }
    },
    "architecture_impact": "unchanged",
    "architecture_reason": "仅调整开源许可、许可证收集和发布源码/声明，不改变应用模块及业务接口。",
    "architecture_refs": [],
    "requirement_impact": "unchanged",
    "requirement_reason": "保留现有 KeePass 等功能；落实用户明确批准的开源分发。",
    "requirement_refs": [],
    "context_refs": {
      "design": [
        "appveyor.yml",
        "tools/pack-release.ps1"
      ],
      "impl": [
        "desktop/Gdterm.Desktop/Gdterm.Desktop.csproj",
        "tools/build-freerdp.ps1"
      ],
      "accept": [
        "docs/LICENSING.md"
      ]
    },
    "artifacts": [],
    "evidence_ledger": false
  }
}
---

# 开源许可与发布声明修复

## 目标与边界

用户“目前无需闭源，那请你开始实施吧”授权采用兼容现有依赖的开源方案，保留 KeePassLib。
采用 GPL-3.0-or-later，第三方代码保留原许可。不改产品业务功能，不发布/推送。

## 行为增量

MODIFIED：发布包保留许可证和版权声明，并提供同版本源码获取信息；未知依赖和缺失声明使打包失败。
ADDED：项目 GPL-3.0-or-later 授权、第三方许可清单及打包回归验证。
UNCHANGED：终端、SSH、KeePass 和跨平台业务行为。

## 设计与契约

- 工程无项目许可证；经典端直接引用/合并 GPL-2.0-or-later 的 KeePassLib 2.30.0。
- appveyor.yml:303-307 把包含许可证的 .txt 当噪声删除。
- tools/pack-release.ps1 仅拷 VT/winpty 许可；现代 Publish 不附版权及第三方声明。
- 方案：完整 GPLv3 文本及项目授权声明；集中第三方许可和精确来源；依据恢复依赖收集许可，未知组件/版本或缺文本则失败；经典与现代发布共用检查；提供同版本项目源码及 KeePass 源码的分发路径，记录实际验证边界。

## 执行计划

- [x] S1：项目 GPL-3.0-or-later、第三方原文及来源清单。
- [x] S2：统一收集/验证，修复经典打包及现代 Publish 接线。
- [x] S3：源码分发、文档与 CI 门禁。
- [x] S4：真实 Linux 发布、故障注入回归、旧构建静态/编译检查。

## 验证计划

使用真实 restore/publish 文件生成分发目录；删除/篡改许可证、未知依赖必须非零。
运行现代自包含 Publish、许可证回归测试、编码/差异/YAML 检查；经典打包不具备 Windows 环境，配置 CI 验证并保留未执行边界。

## 执行证据

- 根目录 LICENSE 为完整 GPLv3，NOTICE 明确自有代码 GPL-3.0-or-later、第三方保留原许可。
- 经审查登记 45 个 NuGet 依赖版本；实际发布按恢复图收集原始 LICENSE/NOTICE、版权和 nuspec。
- KeePass 2.30 官方 SourceForge 源码完整随包：4,767,753 字节、1,270 个 ZIP 条目，CRC 校验通过，PwDefs.cs 确认 2.30；本地 SHA-256 钉入 sources.json（不冒充上游签名）。
- AppVeyor 不再删 .txt；FreeRDP 原始许可及 OpenSSL 声明递归保留；缺原生声明时打包失败。
- 新增统一收集器及源码快照生成器，未知依赖/版本、许可表达式变化、缺失或篡改声明、源码快照不匹配均失败。
- 现代 Publish 自动收集并复核；经典 PowerShell 和 AppVeyor 接同一入口。Linux/macOS 默认 python3，Windows 默认 python；仅构建机依赖。

| 命令/对象 | 退出码 | 证据 |
| --- | --- | --- |
| 修复前 Linux 产物执行 package-licenses --check | 1（预期） | 缺 licenses/manifest.json，证实既有分发未附声明 |
| `python3 tools/test-package-licenses.py` | 0 | 11 项，含许可证遗漏/篡改、新依赖、许可变更、runtime 第三方声明、源代码变更/ZIP 篡改、私有数据排除、FreeRDP/OpenSSL 缺失与嵌套声明保留 |
| `dotnet publish desktop/Gdterm.Desktop/Gdterm.Desktop.csproj -c Release -r linux-arm64 --self-contained true --no-restore --artifacts-path /tmp/gdterm-deployment-size-20261130 -o /tmp/gdterm-licensed-publish -p:DebugType=None -p:DebugSymbols=false` | 0 | 默认 python3；36 个依赖条目、94 份许可/元数据；源码 634 文件；收集及复核自动通过 |
| 发布源码解压到独立无 Git 目录，使用缓存 NuGet 重新 `dotnet publish -c Release -r linux-arm64 --self-contained true` | 0 | 默认输出路径、默认 Python 选择、自包含 runtime 声明和源码再次打包均成功；一条既存未用字段警告 |
| 经典恢复图 package-licenses 生成及 --check | 0 | 19 个组件条目、44 份许可/元数据，含 KeePassLib、AntdUI、winpty、fd、fzf；未冒充 Windows 二进制构建 |
| 自包含 apphost 未知参数验证 | 2（预期） | DOTNET_ROOT 指向不存在目录，应用执行自身参数校验并退出；未要求系统共享运行时 |
| `bash tools/csc-check.sh` | 0 | 401 源文件无编译错误，5 条既存警告；13 工程清单 0 问题 |
| `bash tools/pack-release.sh` | 0 | Linux 布局检查，新许可和源码输入存在；未执行 Windows MSBuild |
| py_compile、编码、git diff --check、YAML/XML 与 CI 接线核对 | 0 | 三 OS/RID 发布矩阵，校验发生在校验和生成前，FreeRDP 子目录递归复制 |

本地最终分发目录为 `/tmp/gdterm-licensed-publish`；约 120.6 MiB（含约 10.5 MiB 源码 ZIP），未压缩。
验证元数据保存在本包 evidence/verification.json。旧的跨平台功能包及用户既存 compound 保持原状。


## 验收结果

accept converge 退出 0，contract 与完成项检查通过。

本地实现及验证完成：GPL-3.0-or-later 授权、原始许可证和版本/哈希清单、对应构建源码快照、KeePass 原始源码均进入分发；失败路径可复现且被门禁拒绝。
本轮不修改业务架构、不替换 KeePass、不提交、不推送、不发布。CI 配置新增三系统发布验证，尚无远端执行结论。

## 遗留事项

- Windows MSBuild/AppVeyor/FreeRDP 原生重编与 macOS 发布未在本机执行；不得宣称三平台 CI 已绿。
- 许可门禁验证已登记的依赖和输入，新增组件仍需人工核对许可及源代码，不将此实现宣称为无限范围的法律审计。
- 上游源码采用引用获取的组件，发布者仍需持续保证对应版本来源可获得，必要时同址镜像；KeePass 对应源码已直接随包提供。

命中项：发布不得丢弃第三方声明，GPL 分发必须提供对应源码，源码快照须与实际构建工作树一致。
留痕位置：docs/LICENSING.md、licenses/README.md；无需重复建 compound。

提交复核补充：Git 换行转换会改变钉住的上游许可字节；新增 `.gitattributes` 保留原文，Windows autocrlf=true 临时仓库回归先失败、修复后通过；共 12 项许可回归通过。
