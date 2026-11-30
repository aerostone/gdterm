# 开源许可与分发

gdterm 自有代码采用 **GPL-3.0-or-later**，完整条款见根目录 `LICENSE`，授权范围见 `NOTICE`。
第三方文件保留原许可，不因放进同一仓库、合并 DLL 或使用 Native AOT 而重新授权。
GPL 允许商用、收费和修改；对外分发时必须同时履行相应的源码和许可义务。

## 为什么选择 GPLv3 或更高版本

经典 Windows 客户端直接使用 KeePassLib 2.30.0，其许可是 GPL-2.0-or-later。
AntdUI 等组件采用 Apache-2.0；选择 GPLv3 或更高版本使这些组件可以组合分发。
现代 Avalonia/.NET 客户端同样采用本项目许可，使用 GPL-2.0-or-later 的 KeePassLib.Standard 2.57.1 运行时移植版。两个目标编译同一业务服务，保留各自对应上游源码。
本次保留密码库、SSH 和终端功能，无须替换 KeePassLib。

## 二进制包必须包含什么

- `LICENSE`、`NOTICE`、`THIRD-PARTY-NOTICES.md`、`LICENSING.md`。
- `licenses/manifest.json` 及其引用的全部原始许可证、版权和第三方声明。
- `SOURCE-CODE.zip` 和 `SOURCE-INFO.json`：本次构建的源码快照、Git 基点和逐文件 SHA-256。
  源码快照包含本地未提交的产品修改、构建脚本、工程文件、随源码提供的资源和库。
- 源码快照中的 `licenses/upstream/KeePass-2.30-Source.zip`：实际使用的 KeePass 版本源码，
  包括 KeePassLib 工程、构建输入及原始许可；上游 URL 和校验值在 `sources.json`。
- 现代包源码快照还包含 `licenses/upstream/KeePassLib.Standard-2.57.1-source.zip`，对应 NuGet 仓库提交；其传递依赖也按实际还原图登记（包括 SharpZipLib 和 System.Drawing.Common）。
- 若包含 FreeRDP，必须包含该构建的 FreeRDP、内嵌组件和 OpenSSL 许可证及 gdterm 修改说明。

项目地址：<https://github.com/aerostone/gdterm>。
发布者应将源码包与二进制放在同一发布位置并保持可获得；离线转发时一起转发整个目录。
不要用项目首页、最新分支或失效链接替代对应版本源码。构建依赖的精确版本和上游源码仓库/提交
记录在 `licenses/manifest.json` 与 NuGet 元数据；还原方式见 `docs/BUILD.md`。
依赖源码若采用上游托管获取方式，发布者仍须保证对应源码持续可获得；上游失效时应镜像对应版本。

本流程收集实际还原图，可能附带当前系统没有加载的平台组件许可证；这不表示那些二进制已打包。
系统自带字体、系统库和开发 SDK 不属于此包。后来额外打包字体、插件、编解码器或原生库时，
必须同时登记其许可证及必要源码，不能从主框架 MIT 推断所有组件都是 MIT。

## 生成与验证

现代桌面 `dotnet publish` 自动运行收集器，构建机需要 Python 3.9+，用户运行应用不需要 Python：

```sh
dotnet publish desktop/Gdterm.Desktop/Gdterm.Desktop.csproj -c Release -r linux-arm64 --self-contained true
```

经典 Windows：`tools/pack-release.ps1` 和 AppVeyor 都在打包后运行同一收集/校验工具。
对已有分发目录可执行：

```sh
python tools/package-licenses.py --profile classic --output dist/gdterm --check
python tools/pack-source.py --output dist/gdterm --check
python tools/test-package-licenses.py
```

现代包单独检查需要传入该次发布的 `project.assets.json` 和 RID：

```sh
python tools/package-licenses.py --profile desktop --output /path/to/publish \
  --assets desktop/Gdterm.Desktop/obj/project.assets.json --runtime linux-arm64 --check
```

检查会重新对照本次构建输入，缺失/篡改的许可证、不匹配的源码快照、未审核的新依赖或版本都会非零退出。
该门禁验证已登记的分发输入，不替代新增依赖时的许可证审核。

## 维护依赖

1. 修改版本时先核对该版本完整许可、版权、内嵌组件声明及源代码。
2. 更新 `licenses/dependencies.json` 中的准确版本和来源，不能用通配符自动批准未来版本。
3. NuGet 包有原文时直接收集；没有原文时使用 `licenses/third-party/` 的经核对副本，
   原文来源见 `licenses/README.md`，修改后同步 `text-hashes.json`。
4. KeePass 版本变化必须同步对应源码压缩包及 `sources.json`，并验证密码库功能兼容。
5. 重新打包并运行检查。不要删除 LICENSE/NOTICE、只保留许可证名称，或把 GPL 简化成“免费软件”。

尚未在本地执行的 Windows/macOS 构建由 CI 配置承接；配置门禁不等于远端已经运行通过。
