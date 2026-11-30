# Third-party software

gdterm is GPL-3.0-or-later. Third-party works keep their original licenses.
This file describes component families, not a claim that every component
is present in every build. `licenses/manifest.json` in each binary package
records the restored package versions, copyrights, source repositories,
license files and their SHA-256 hashes for that build.

| Component | License | Source / attribution |
| --- | --- | --- |
| .NET runtime and Microsoft libraries | MIT, plus bundled third-party notices | https://github.com/dotnet/runtime; package repository metadata |
| Avalonia UI, Fluent theme | MIT | https://github.com/AvaloniaUI/Avalonia |
| ANGLE native assets | See bundled LICENSE, including third-party terms | https://github.com/AvaloniaUI/Angle.Windows.Natives |
| SSH.NET | MIT | https://github.com/sshnet/SSH.NET |
| Bouncy Castle C# | MIT, including acknowledgements in LICENSE.md | https://github.com/bcgit/bc-csharp |
| VtNetCore | MIT | Copyright 2018 Darren R. Starr - Telenor Inpli; `third_party/VtNetCore-src` |
| SkiaSharp, HarfBuzzSharp and native assets | MIT wrappers; bundled third-party notices also apply | https://github.com/mono/SkiaSharp |
| MicroCom | MIT | Copyright 2021 Nikita Tsukanov; https://github.com/kekekeks/MicroCom |
| Tmds.DBus.Protocol | MIT | Tom Deseyn; https://github.com/tmds/Tmds.DBus |
| KeePassLib 2.30.0 (classic Windows) | GPL-2.0-or-later | Copyright 2003-2015 Dominik Reichl; https://keepass.info/help/v2/license.html |
| KeePassLib.Standard 2.57.1 (modern desktop) | GPL-2.0-or-later | Dominik Reichl; .NET port by Daniel Moriarty; https://github.com/dmoriarty/KeePassLib.Standard; pinned source in licenses/upstream |
| SharpZipLib 1.4.2 | MIT | https://github.com/icsharpcode/SharpZipLib |
| AntdUI 2.4.8 (classic Windows) | Apache-2.0 | https://github.com/AntdUI/AntdUI |
| Porta.Pty 2.2.1 (modern PTY and native shims) | MIT | Copyright 2025 Tom Laird-McConnell; Microsoft-derived sources retain their notices; https://github.com/tomlm/Porta.Pty |
| Microsoft.Windows.Console.ConPTY 1.24.260710001 | MIT | Copyright Microsoft Corporation; https://github.com/microsoft/terminal |
| winpty (classic Windows) | MIT | Copyright 2011-2016 Ryan Prichard; https://github.com/rprichard/winpty |
| fd 10.2.0 (bundled CLI) | MIT OR Apache-2.0 | https://github.com/sharkdp/fd/tree/v10.2.0 |
| fzf 0.65.2 (bundled CLI) | MIT | https://github.com/junegunn/fzf/tree/v0.65.2 |
| FreeRDP 2.11.7, when bundled | Apache-2.0 and bundled component terms | https://github.com/FreeRDP/FreeRDP/tree/2.11.7; gdterm modifications in `tools/build-freerdp.ps1` |
| OpenSSL, when bundled with FreeRDP | Actual installed version's license | Its original license files must accompany the FreeRDP build |

The dependency inventory includes the restored graph, which may contain
platform-specific assets unused by a particular package. Build tools are
not relicensed by gdterm. System libraries and fonts installed by the OS
are not bundled unless explicitly recorded in the package.

Full texts are collected from the restored packages, supplemented by
reviewed upstream texts in `licenses/third-party/`. A new dependency or
version requires review in `licenses/dependencies.json`; an unreviewed
package or missing license fails packaging. License/NOTICE files must
never be removed as build noise, including when DLLs are merged or AOT
compilation is used.
