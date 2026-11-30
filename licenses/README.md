# Third-party license sources

Unmodified license texts are pinned by `text-hashes.json`. NuGet license/notice files are read from the actual restored package; repository metadata is retained in the generated manifest.

| Text | Source |
| --- | --- |
| Avalonia.txt | https://github.com/AvaloniaUI/Avalonia/blob/8b60a941a12784e11aa93d97ef5aba1e3ad12c50/licence.md |
| SSH.NET.txt | https://github.com/sshnet/SSH.NET/blob/7b2fd3dbf2c86a80a7b06cea020aa5f821c9902e/LICENSE |
| Tmds.DBus.txt | https://github.com/tmds/Tmds.DBus/blob/8cb04f66c330b64244e996ff68f685f27f7381a0/COPYING |
| MicroCom.txt | https://github.com/kekekeks/MicroCom/blob/master/LICENSE (2021 Nikita Tsukanov, matches 0.11.0 package attribution; text SHA-256 pinned) |
| fzf.txt | https://github.com/junegunn/fzf/blob/v0.65.2/LICENSE |
| VtNetCore.txt | lib/LICENSE.VtNetCore.txt; third_party/VtNetCore-src/LICENSE |
| AntdUI.txt | lib/AntdUI.LICENSE; AntdUI 2.4.8 |
| winpty.txt | lib/winpty/LICENSE.winpty.txt |
| fd-MIT.txt / fd-APACHE.txt | vendor/fd/LICENSE-MIT and LICENSE-APACHE; fd 10.2.0 |
| dotnet.txt | Microsoft.NETCore.App.Runtime.linux-arm64 10.0.15 / LICENSE.TXT; .NET Foundation and Contributors |
| KeePass.txt | https://keepass.info/help/v2/license.html; KeePassLib 2.30.0 NuGet licenseUrl and copyright; GPLv2 text from /usr/share/common-licenses/GPL-2 |

Project LICENSE is the complete GNU GPL version 3 text (https://www.gnu.org/licenses/gpl-3.0.txt); NOTICE selects version 3 or any later version for gdterm-owned code.

Upstream source archives and their provenance are in `upstream/sources.json`. No private user data, signing keys or package caches belong in this directory.

FreeRDP 2.11.7 官方 release ZIP（SHA-256 b773f36d3972199e799502bd3418daab74c573fa31e1e2c37c322f2b4d810a0e，与 tools/build-freerdp.ps1 一致）中，`packaging/deb/freerdp-nightly/copyright` 是唯一 0 字节版权占位文件。分发保留其原始空字节；仅该精确路径例外，主 LICENSE/OpenSSL 声明及其他空声明仍拒绝。
