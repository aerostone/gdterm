# ===== FreeRDP 2.11.7 源码构建（wfreerdp 进程嵌入引擎）=====
# 背景：wfreerdp.exe 是唯一支持 /parent-window 嵌入的客户端（3.x 已删且
# sdl-freerdp 嵌入损坏 issue #12227），但官方不再发布 2.x Windows 二进制
# （夜间构建只留最近 5 个且已切 3.x；GitHub Releases 仅源码包），
# 故从官方源码自建并缓存。产物进 freerdp-bin\，打包阶段拷入 dist\gdterm\freerdp\。
$ErrorActionPreference = 'Stop'
$repoRoot = if ($env:APPVEYOR_BUILD_FOLDER) { $env:APPVEYOR_BUILD_FOLDER } else { (Get-Location).Path }
$frBin = "$repoRoot\freerdp-bin"
if ((Test-Path (Join-Path $frBin 'wfreerdp.exe')) -and
    (Test-Path (Join-Path $frBin 'LICENSE.FreeRDP.txt')) -and
    (Test-Path (Join-Path $frBin 'licenses\OpenSSL')) -and
    (Test-Path (Join-Path $frBin 'NOTICE.gdterm.txt'))) {
  Write-Host "FreeRDP cache hit: $frBin"
  # Normalize caches written by Windows PowerShell 5.1 (UTF8 adds a BOM).
  $noticePath = Join-Path $frBin 'NOTICE.gdterm.txt'
  [IO.File]::WriteAllText($noticePath, [IO.File]::ReadAllText($noticePath), (New-Object Text.UTF8Encoding($false)))
  return
}
New-Item -ItemType Directory -Path $frBin -Force | Out-Null
$ver = '2.11.7'
$zipUrl = "https://github.com/FreeRDP/FreeRDP/releases/download/$ver/freerdp-$ver.zip"
$zipFile = "$env:TEMP\freerdp-$ver.zip"
Write-Host "Downloading FreeRDP source: $zipUrl"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Invoke-WebRequest -Uri $zipUrl -OutFile $zipFile -UseBasicParsing
# 供应链校验（防同源自指）：主判据是 yml 内钉死的指纹——若只比远端 .sha256，
# 攻击者把 zip 和 .sha256 一起换掉校验照样通过。远端文件仅作交叉比对日志。
# 升级 FreeRDP 版本时必须人工核对官方发布页后更新此常量！
$shaPin = 'b773f36d3972199e799502bd3418daab74c573fa31e1e2c37c322f2b4d810a0e'
$actual = (Get-FileHash $zipFile -Algorithm SHA256).Hash.ToLower()
if ($actual -ne $shaPin) { throw "FreeRDP sha256 PIN mismatch pin=$shaPin actual=$actual" }
try {
  # DownloadString 恒返回字符串，避免 PS5.1 对非 HTML 内容把 Content 给成 byte[]
  $remoteSha = ((New-Object Net.WebClient).DownloadString("$zipUrl.sha256")).Trim().Split(' ')[0].ToLower()
  if ($remoteSha -ne $shaPin) { Write-Host "WARNING: remote .sha256 differs from pinned: $remoteSha (pin wins)" }
  else { Write-Host "FreeRDP source sha256 OK (pinned, remote agrees): $actual" }
} catch { Write-Host "NOTE: remote .sha256 fetch failed - pinned check already passed" }
$srcDir = "$env:TEMP\freerdp-src"
if (Test-Path $srcDir) { Remove-Item -Recurse -Force $srcDir }
Expand-Archive -Path $zipFile -DestinationPath $srcDir
$root = Get-ChildItem $srcDir | Select-Object -First 1 -ExpandProperty FullName

# ---- 补丁：未解析 PDU 落盘 hex dump ----
# 背景堡垒机常发送 FreeRDP 2.x 不认识的 PDU（logonErrorInfo 变体等），
# rdp.c 只打一句 "not properly parsed, N bytes remaining" 就跳过，
# 客户端看不到内容，无法判断踢出原因。在 WARN 后追加 winpr_HexDump，
# 输出剩余字节（随 FreeRdp.pdu 标签进 diag.log）。
# 定位锚点为 rdp.c 中 WLog_WARN(... "pduType %s not properly parsed ...") 块。
$rdpC = Join-Path $root 'libfreerdp\core\rdp.c'
$src = Get-Content $rdpC -Raw
$anchor = 'pdu_type_to_str(pduType), diff);'
if ($src -notlike "*$anchor*") { throw "patch anchor not found in rdp.c" }
$patched = $src -replace [regex]::Escape($anchor),
  "$anchor`n`t`t`t`t  winpr_HexDump(TAG, WLOG_WARN, Stream_Pointer(&sub), diff);"
# 补 winpr/print.h：winpr_HexDump 声明所在头文件，rdp.c 默认未包含
$patched = $patched -replace '#include <winpr/crt.h>',
  "#include <winpr/crt.h>`n#include <winpr/print.h>"
# ---- 补丁：rdp_write_header 使用标准 PER 长度编码（SEC_EXCHANGE 帧大小对齐 mstsc）----
# mstsc 对 MCS SendData 的 userData (OCTET_STRING) PER 长度在 <=0x7F 时用 1 字节，
# 而 FreeRDP 注释明说 "always encode length in two bytes"。
# Wire 证据（2026-09-04 五人 full parse）：
#   mstsc golden reconnect c57179: SEC_EXCHANGE = 94B, PER len = 0x50 (1B)
#   gdterm redirect c64267: SEC_EXCHANGE = 95B, PER len = 0x8050 (2B)
#   内部 SEC data 逐字节相同（flags=0x0201 key_len=72 + 64B RSA ClientRandom + 8B tail）
# 目标 Windows Server 对 2 字节 PER 长度解析错位，在 SEC_EXCHANGE 后立即
# DisconnectProviderUltimatum（c64267 F#21），Client Info 没机会发送。
$perAnchorPre = 'mcs_write_domain_mcspdu_header(s, MCSPDU, length, 0);'
if ($patched.Contains($perAnchorPre) -eq $false) { throw "perAnchorPre not found in rdp.c" }
$perFixPrefix = "`tint perUserDataLen = (int)(length - RDP_PACKET_HEADER_MAX_LENGTH);`n" +
  "`tif (perUserDataLen <= 0x7F)`n" +
  "`t`tlength--;`n`t"
$patched = $patched.Replace($perAnchorPre, $perFixPrefix + $perAnchorPre)
$perAnchorFull = "`t/*`n" +
  "`t * We always encode length in two bytes, even though we could use`n" +
  "`t * only one byte if length <= 0x7F. It is just easier that way,`n" +
  "`t * because we can leave room for fixed-length header, store all`n" +
  "`t * the data first and then store the header.`n" +
  "`t */`n" +
  "`tlength = (length - RDP_PACKET_HEADER_MAX_LENGTH) | 0x8000;`n" +
  "`tStream_Write_UINT16_BE(s, length); /* userData (OCTET_STRING) */"
if ($patched.Contains($perAnchorFull) -eq $false) { throw "perAnchorFull not found in rdp.c" }
$perFixFull = "`t/* gdterm patch: standard PER length encoding - 1 byte if <= 0x7F.`n" +
  "`t * Wire proof (2026-09-04): mstsc golden SEC_EXCHANGE=94B (1B PER len`n" +
  "`t * 0x50), gdterm was 95B (2B 0x8050); target server rejects the 2B`n" +
  "`t * form with DisconnectProviderUltimatum on SEC_EXCHANGE. */`n" +
  "`tper_write_length(s, perUserDataLen); /* userData (OCTET_STRING) */"
$patched = $patched.Replace($perAnchorFull, $perFixFull)

# ---- 补丁：rdp_write_header 1字节PER 的调用者长度核算修复 ----
# PER 补丁把小帧(userData<=0x7F)的 MCS 头从 15 字节缩到 14 字节(TPKT 同步-1)，
# 但 4 个发送调用者(rdp_send/rdp_send_pdu/rdp_send_data_pdu/rdp_send_message_channel_pdu)
# 在 rdp_write_header 之后仍用【旧 length】做两件事，导致 v0.1.183 首连回归：
#   1) rdp_security_stream_out(旧length) -> body 长度多算 1 -> MAC/加密多覆盖
#      1 个陈旧缓冲字节 -> 服务器 MAC 校验失败(堡垒机 level=1 校验客户端 MAC)
#   2) Stream_SetPosition(旧length) -> transport_write 多写 1 个垃圾字节
#      -> 线上流失步(wire 证据 c60454: F#15 后多出 1 个 0x03 字节)
# 修复：security_stream_out 之前重算实际线上帧长
#   length = Stream_GetPosition(s)[头实际字节数 14/15] + (旧length - 15)[userData]
# 注意：rdp_write_share_control_header / rdp_write_share_data_header 两行
# 保留旧 length——其内部 -RDP_PACKET_HEADER_MAX_LENGTH 与流预留 15 恰好
# 抵消，语义(share 层 totalLength)不随 MCS 头编码变化。
# wire 依据：mstsc c57136/c57179 成功会话全程小帧 1B-PER(48B/52B/60B)，
# SEC_EXCHANGE 路径(connection.c rdp_client_establish_keys 用 SealLength 封口)
# 不经这 4 个调用者，v0.1.183 已验证其 94B 帧正确。
# 锚A: send_pdu/send_data_pdu 共 2 处(sec_hold 恢复后)，Replace 全替换正是所需。
$perCallerA = "`tStream_SetPosition(s, sec_hold);`n`n" +
  "`tif (!rdp_security_stream_out(rdp, s, length, 0, &pad))"
if ($patched.Contains($perCallerA) -eq $false) { throw "perCallerA not found in rdp.c" }
$perCallerAFix = "`tStream_SetPosition(s, sec_hold);`n" +
  "`tlength = Stream_GetPosition(s) + (length - RDP_PACKET_HEADER_MAX_LENGTH); /* gdterm: actual wire length after 1B PER */`n`n" +
  "`tif (!rdp_security_stream_out(rdp, s, length, 0, &pad))"
$patched = $patched.Replace($perCallerA, $perCallerAFix)
# 锚B: rdp_send(channel_id 变量名唯一)
$perCallerB = "`trdp_write_header(rdp, s, length, channel_id);`n`n" +
  "`tif (!rdp_security_stream_out(rdp, s, length, 0, &pad))"
if ($patched.Contains($perCallerB) -eq $false) { throw "perCallerB not found in rdp.c" }
$perCallerBFix = "`trdp_write_header(rdp, s, length, channel_id);`n" +
  "`tlength = Stream_GetPosition(s) + (length - RDP_PACKET_HEADER_MAX_LENGTH); /* gdterm: actual wire length after 1B PER */`n`n" +
  "`tif (!rdp_security_stream_out(rdp, s, length, 0, &pad))"
$patched = $patched.Replace($perCallerB, $perCallerBFix)
# 锚C: rdp_send_message_channel_pdu(messageChannelId 唯一)
$perCallerC = "`trdp_write_header(rdp, s, length, rdp->mcs->messageChannelId);`n`n" +
  "`tif (!rdp_security_stream_out(rdp, s, length, sec_flags, &pad))"
if ($patched.Contains($perCallerC) -eq $false) { throw "perCallerC not found in rdp.c" }
$perCallerCFix = "`trdp_write_header(rdp, s, length, rdp->mcs->messageChannelId);`n" +
  "`tlength = Stream_GetPosition(s) + (length - RDP_PACKET_HEADER_MAX_LENGTH); /* gdterm: actual wire length after 1B PER */`n`n" +
  "`tif (!rdp_security_stream_out(rdp, s, length, sec_flags, &pad))"
$patched = $patched.Replace($perCallerC, $perCallerCFix)
Set-Content -Path $rdpC -Value $patched -NoNewline
Write-Host "Patched rdp.c: unhandled PDU hex dump enabled"

# ---- 补丁：转发到目标服务器时清空凭据（默认自协商，零配置）----
# 堡垒机场景：首连用 keepass 凭据自动登录；但 FreeRDP 内部 redirect 重连
# （rdp_client_redirect）会把命令行 /u /p 原样带到转发目标服务器——
# rdp.c 只对 Username/Domain 做 LB_ 标志替换，Password 永不变，
# 目标收到旧的自动登录凭据 → LOGOFF_BY_USER 踢线。
# 补丁：无论 redirect 类型（含 LB_LOAD_BALANCE_INFO 路由 token），
# 重连前清空 Username/Password/Domain 并关闭 AutoLogonEnabled，目标自协商显示自己的登录界面
# （与 mstsc 行为一致）；会话路由由 LB token 本身承载，与凭据无关。
# 实测：v0.1.149 日志显示 LB token 重连仍带旧 AUTOLOGON 凭据 0.1s 内被踢，
# 故清除必须无条件执行；网关通过 LB_* 标志下发的权威新凭据则保留。
# 锚点：rdp_client_redirect 内 `status = rdp_client_connect(rdp);`
# （后随 reconnect_channels(rdp, TRUE) 的只有 redirect，reconnect 用 FALSE）。
$connC = Join-Path $root 'libfreerdp\core\connection.c'
$src2 = Get-Content $connC -Raw
$anchor2 = "status = rdp_client_connect(rdp);`n`n`tif (status)`n`t`tstatus = rdp_client_reconnect_channels(rdp, TRUE);"
if ($src2 -notlike "*$anchor2*") { throw "patch anchor not found in connection.c" }
$clearBlock = "`t/* gdterm patch: MS-RDPBCGR 2.2.13.1 - on server redirection,`n`t * only fields the server flagged (LB_USERNAME/LB_DOMAIN/LB_PASSWORD) are`n`t * authoritative; unflagged fields MUST NOT be reused. FreeRDP bug:`n`t * rdp_client_redirect never clears Password, so the stale first-connect`n`t * /u /p reaches the redirect reconnect and gets LOGOFF_BY_USER (verified`n`t * 2026-08-30: with LB_LOAD_BALANCE_INFO token the reconnect re-sent the`n`t * old autologon credentials and was kicked in 0.1s). Clear unflagged`n`t * credential fields unconditionally so the target self-negotiates its`n`t * login (mstsc behavior); session routing is carried by the LB token. */`n`tWLog_INFO(TAG, `"gdterm redirect: flags=0x%x LB=%d USER=%d DOMAIN=%d PASS=%d AutoLogon=%d LBI=%d`", (unsigned)settings->RedirectionFlags, !!(settings->RedirectionFlags & LB_LOAD_BALANCE_INFO), !!(settings->RedirectionFlags & LB_USERNAME), !!(settings->RedirectionFlags & LB_DOMAIN), !!(settings->RedirectionFlags & LB_PASSWORD), (int)settings->AutoLogonEnabled, (int)settings->LoadBalanceInfoLength);`n`tif (settings->LoadBalanceInfo && (settings->LoadBalanceInfoLength > 0))`n`t{`n`t`tWLog_INFO(TAG, `"gdterm redirect LB token bytes (gdterm hexdump):`");`n`t`twinpr_HexDump(TAG, WLOG_INFO, settings->LoadBalanceInfo, (int)settings->LoadBalanceInfoLength);`n`t}`n`tif (!(settings->RedirectionFlags & LB_USERNAME))`n`t{`n`t`tfree(settings->Username);`n`t`tsettings->Username = NULL;`n`t}`n`tif (!(settings->RedirectionFlags & LB_DOMAIN))`n`t{`n`t`tfree(settings->Domain);`n`t`tsettings->Domain = NULL;`n`t}`n`tif (!(settings->RedirectionFlags & LB_PASSWORD))`n`t{`n`t`tfree(settings->Password);`n`t`tsettings->Password = NULL;`n`t}`n`tsettings->AutoLogonEnabled = FALSE;`n`n`t/* gdterm patch: lock reconnect security to the already-negotiated mode.`n`t * Wire proof (v0.1.161 rdp-dump): this gateway's LB-token resumption ONLY`n`t * continues sessions in the first leg's security mode - a token CR asking`n`t * for SSL|NLA (0x3) is DPU-kicked right after client info (c57074), while a`n`t * token CR asking legacy RDP (0x0) runs the full session (c57179 = mstsc).`n`t * FreeRDP rebuilds nego from the Tls/Nla settings flags on every connect,`n`t * so the redirect reconnect would re-request 0x3 and die. mstsc reuses the`n`t * first session's negotiated protocol; do the same for LB-token redirects. */`n`tif ((settings->RedirectionFlags & LB_LOAD_BALANCE_INFO) &&`n`t    (settings->SelectedProtocol == PROTOCOL_RDP))`n`t{`n`t`tWLog_INFO(TAG, `"gdterm redirect: lock reconnect to negotiated legacy RDP`");`n`t`tsettings->TlsSecurity = FALSE;`n`t`tsettings->NlaSecurity = FALSE;`n`t`tsettings->ExtSecurity = FALSE;`n`t`tsettings->RdpSecurity = TRUE;`n`t}`n`t/* gdterm patch: for LB_LOAD_BALANCE_INFO routing, the sessionID in the`n`t * redirect PDU header is NOT a session-resume ID - the routing is carried`n`t * by the LB token. FreeRDP unconditionally copies redirection->sessionID`n`t * to settings->RedirectedSessionId (redirection.c:226), which makes`n`t * gcc_write_client_cluster_data set REDIRECTED_SESSIONID_FIELD_VALID (0x02)`n`t * in CS_CLUSTER. The target server sees a non-zero RedirectedSessionId and`n`t * treats it as a session-resume request, sending LOGOFF_BY_USER when no`n`t * such session exists (wire proof v0.1.174: first connect flags=0x15`n`t * sessionId=0 succeeds; redirect flags=0x17 sessionId=1 gets LOGOFF_BY_USER`n`t * 53ms after client info). Zero it out for LB routing to match first connect. */`n`tif (settings->RedirectionFlags & LB_LOAD_BALANCE_INFO)`n`t{`n`t`tWLog_INFO(TAG, `"gdterm redirect: LB routing - clearing RedirectedSessionId=%u (not a session-resume ID)`", (unsigned)settings->RedirectedSessionId);`n`t`tsettings->RedirectedSessionId = 0;`n`t}`n`t/* gdterm patch: clear the salted-checksum flag that persists across redirect.`n`t * rdp_reset does not reset rdp->do_secure_checksum (only calloc in rdp_new does),`n`t * and rdp_client_establish_keys only SETS it (if SaltedChecksum is TRUE) and never`n`t * clears it. After the first connection (SaltedChecksum=TRUE default) sets it to`n`t * TRUE, the redirect reconnect's SEC_EXCHANGE (settings->SaltedChecksum=FALSE now)`n`t * skips the conditional, leaving do_secure_checksum=TRUE. The redirect Client Info`n`t * then carries SEC_SECURE_CHECKSUM (0x0848) while mstsc sends 0x0048; a target`n`t * server that does not advertise ENC_SALTED_CHECKSUM cannot verify the salted MAC`n`t * and kicks LOGOFF_BY_USER ~52ms after Client Info. Clear it here to match mstsc. */`n`tWLog_INFO(TAG, `"gdterm redirect: clear do_secure_checksum=%d do_crypt=%d SaltedChecksum=%d`", (int)rdp->do_secure_checksum, (int)rdp->do_crypt, (int)settings->SaltedChecksum);`n`trdp->do_secure_checksum = FALSE;`n`tsettings->SaltedChecksum = FALSE;`n`n`t/* gdterm patch: log ClientAddress for diagnostic (actual override is in info.c`n`t * rdp_write_extended_info_packet, because tcp.c:1175 clobbers it on connect). */`n`t{`n`t`tconst char* envAddr = getenv(`"GDTERM_CLIENT_ADDR`");`n`t`tWLog_INFO(TAG, `"gdterm redirect: clientAddr env=%s current=%s`", envAddr ? envAddr : `"(null)`", settings->ClientAddress ? settings->ClientAddress : `"(null)`");`n`t}`n"
$patched2 = $src2 -replace [regex]::Escape($anchor2), ($clearBlock + $anchor2)
# winpr/print.h: winpr_HexDump declaration, connection.c does not include it
$patched2 = $patched2 -replace '#include <winpr/crt.h>', "#include <winpr/crt.h>`n#include <winpr/print.h>"
Set-Content -Path $connC -Value $patched2 -NoNewline
Write-Host "Patched connection.c: redirect clears unflagged credentials unconditionally"

# ---- info.c: 重连（redirect）后 Client Info Packet 实际内容诊断 ----
# FreeRDP 重连时 info_send_client_info_packet 会把 settings->Username/Password 写进包；
# 我们的 connection.c patch 已清空凭据；这里打印实际写入包的 flags/cbUser/cbPass 验证。
$infC = Join-Path $root 'libfreerdp\core\info.c'
$src3 = Get-Content $infC -Raw
$anchor3 = "cbWorkingDir = cbWorkingDir >= 2 ? cbWorkingDir - 2 : cbWorkingDir;`n`tStream_Write_UINT32(s, settings->KeyboardCodePage); /* CodePage (4 bytes) */"
if ($src3 -notlike "*$anchor3*") { throw "patch anchor not found in info.c" }
$infoLog = "`tWLog_INFO(TAG, `"gdterm redirect client info: flags=0x%x AUTOLOGON=%d cbUser=%d cbPass=%d user=%s usedCookie=%d cbArc=%d dom=%d`", flags, !!(flags & INFO_AUTOLOGON), cbUserName, cbPassword, settings->Username ? settings->Username : `"(null)`", usedPasswordCookie, (int)settings->ServerAutoReconnectCookie->cbLen, (int)cbDomain);"
$patched3 = $src3.Replace($anchor3, $infoLog + $anchor3)
# ---- info.c: SAVE_SESSION_INFO infoType (does the bastion send an ARC cookie) ----
$anchor6 = "Stream_Read_UINT32(s, infoType); /* infoType (4 bytes) */"
if ($src3.Contains($anchor6) -eq $false) { throw "patch anchor6 not found in info.c" }
$ssLog = "`tWLog_INFO(TAG, `"gdterm redirect save session info: type=0x%x`", infoType);`n"
$patched3 = $patched3.Replace($anchor6, ($anchor6 + "`n" + $ssLog))
# ---- info.c: LogonErrorInfo (server-side logon error notification) ----
$anchor7 = "Stream_Read_UINT32(s, errorNotificationData); /* errorNotificationData (4 bytes) */"
if ($src3.Contains($anchor7) -eq $false) { throw "patch anchor7 not found in info.c" }
$leLog = "`tWLog_INFO(TAG, `"gdterm redirect logon error info: type=0x%x data=0x%x`", errorNotificationType, errorNotificationData);`n"
$patched3 = $patched3.Replace($anchor7, ($anchor7 + "`n" + $leLog))
Set-Content -Path $infC -Value $patched3 -NoNewline
Write-Host "Patched info.c: client info + save-session-info + LogonErrorInfo diagnostics"
# ---- info.c: hex dump full Client Info PDU (before rdp_send) ----
# rdp_send_client_info builds the stream via rdp_write_info_packet (basic) +
# rdp_write_extended_info_packet (extraInfo). Dump the full PDU before sending.
$anchor11 = "return rdp_send(rdp, s, MCS_GLOBAL_CHANNEL_ID);"
if ($patched3.Contains($anchor11) -eq $false) { throw "patch anchor11 not found in info.c" }
$secLog = "`tWLog_INFO(TAG, `"gdterm redirect client info sec: wire=0x%04x do_crypt=%d do_secure_checksum=%d SaltedChecksum=%d clientAddr=%s`",`n`t`t(SEC_INFO_PKT | (rdp->do_crypt ? SEC_ENCRYPT : 0) | (rdp->do_secure_checksum ? SEC_SECURE_CHECKSUM : 0)),`n`t`t(int)rdp->do_crypt, (int)rdp->do_secure_checksum, (int)rdp->settings->SaltedChecksum,`n`t`trdp->settings->ClientAddress ? rdp->settings->ClientAddress : `"(null)`");`n"
$ciDump = $secLog + "`tWLog_INFO(TAG, `"gdterm redirect client info pdu (%d bytes) (gdterm hexdump):`", (int)Stream_Length(s));`n`twinpr_HexDump(TAG, WLOG_INFO, Stream_Buffer(s), (int)Stream_Length(s));`n"
$patched3 = $patched3.Replace($anchor11, ($ciDump + $anchor11))
# winpr/print.h for winpr_HexDump in info.c
$patched3 = $patched3 -replace '#include <winpr/crt.h>', "#include <winpr/crt.h>`n#include <winpr/print.h>"
Set-Content -Path $infC -Value $patched3 -NoNewline
Write-Host "Patched info.c: client info PDU hex dump"

# ---- info.c: override ClientAddress in rdp_write_extended_info_packet (post-TCP) ----
# tcp.c:1175 sets settings->ClientAddress from the socket local address on every
# connect, so any override before rdp_client_connect is clobbered. The only safe
# point is AFTER the TCP connect, right before the extended info packet encodes it.
# C# passes the real non-loopback IPv4 via GDTERM_CLIENT_ADDR env var.
$aExtended = "clientAddressFamily = settings->IPv6Enabled ? ADDRESS_FAMILY_INET6 : ADDRESS_FAMILY_INET;`n`trc = ConvertToUnicode(CP_UTF8, 0, settings->ClientAddress, -1, &clientAddress, 0);"
if ($patched3.Contains($aExtended) -eq $false) { throw "extended-info anchor not found in info.c" }
$extAddrPatch = "clientAddressFamily = settings->IPv6Enabled ? ADDRESS_FAMILY_INET6 : ADDRESS_FAMILY_INET;`n`t/* gdterm patch: force real non-loopback client address (post-TCP override). */`n`t{`n`t`tconst char* envAddr = getenv(`"GDTERM_CLIENT_ADDR`");`n`t`tif (envAddr && envAddr[0] != '\0' && strncmp(envAddr, `"127.`", 4) != 0) {`n`t`t`tWLog_INFO(TAG, `"gdterm redirect extended: clientAddr override %s -> %s`", settings->ClientAddress ? settings->ClientAddress : `"(null)`", envAddr);`n`t`t`tfree(settings->ClientAddress);`n`t`t`tsettings->ClientAddress = _strdup(envAddr);`n`t`t}`n`t}`n`trc = ConvertToUnicode(CP_UTF8, 0, settings->ClientAddress, -1, &clientAddress, 0);"
$patched3 = $patched3.Replace($aExtended, $extAddrPatch)
Set-Content -Path $infC -Value $patched3 -NoNewline
Write-Host "Patched info.c: extended-info ClientAddress override"


# ---- negotiation.c: X.224 请求实际携带的 routing token / cookie 诊断 ----
$negoC = Join-Path $root 'libfreerdp\core\nego.c'
$src4 = Get-Content $negoC -Raw
$anchor4 = "`tif (nego->RoutingToken)`n`t{`n`t`tStream_Write(s, nego->RoutingToken, nego->RoutingTokenLength);"
if ($src4 -notlike "*$anchor4*") { throw "patch anchor not found in nego.c" }
$negoLog = "`tWLog_INFO(TAG, `"gdterm redirect x224: token=%d cookie=%s proto=0x%x`", (int)nego->RoutingTokenLength, nego->cookie ? nego->cookie : `"(null)`", (unsigned)nego->RequestedProtocols);`n`tif (nego->RoutingToken)`n`t{`n`t`tWLog_INFO(TAG, `"gdterm redirect x224 token bytes (gdterm hexdump):`");`n`t`twinpr_HexDump(TAG, WLOG_INFO, nego->RoutingToken, (int)nego->RoutingTokenLength);`n`t}`n"
$patched4 = $src4.Replace($anchor4, $negoLog + $anchor4)
# winpr/print.h for nego.c (winpr_HexDump)
$patched4 = $patched4 -replace '#include <winpr/crt.h>', "#include <winpr/crt.h>`n#include <winpr/print.h>"
Set-Content -Path $negoC -Value $patched4 -NoNewline
Write-Host "Patched nego.c: x224 routing token diagnostics"
# ---- nego.c: hex dump full X.224 CR (before transport_write) + X.224 CC (after receive) ----
# X.224 CR dump: stream is fully built (tpkt_write_header, tpdu_write_connection_request,
# cookie/token, RDP_NEG_REQ) — sealed and ready to transmit. Dump BEFORE transport_write.
$anchor9 = "rc = (transport_write(nego->transport, s) >= 0);"
if ($patched4.Contains($anchor9) -eq $false) { throw "patch anchor9 not found in nego.c" }
$x224CrDump = "`tWLog_INFO(TAG, `"gdterm redirect x224 cr (%d bytes) (gdterm hexdump):`", (int)Stream_Length(s));`n`twinpr_HexDump(TAG, WLOG_INFO, Stream_Buffer(s), (int)Stream_Length(s));`n"
$patched4 = $patched4.Replace($anchor9, ($x224CrDump + $anchor9))
# X.224 CC dump: stream has just been read via transport_read_pdu, before nego_recv parses it.
$anchor10 = "status = nego_recv(nego->transport, s, nego);"
if ($patched4.Contains($anchor10) -eq $false) { throw "patch anchor10 not found in nego.c" }
$x224CcDump = "`tWLog_INFO(TAG, `"gdterm redirect x224 cc (%d bytes) (gdterm hexdump):`", (int)Stream_Length(s));`n`twinpr_HexDump(TAG, WLOG_INFO, Stream_Buffer(s), (int)Stream_Length(s));`n"
$patched4 = $patched4.Replace($anchor10, ($x224CcDump + $anchor10))
# ---- nego.c: token CR 恒带 RDP_NEG_REQ（对齐 mstsc 黄金样本）+ 协商结果诊断 ----
# v0.1.161 黄金样本（被接受的 token 重连 c57179）：80B CR = 19B 头 + 61B token +
# 8B RDP_NEG_REQ(requestedProtocols=0x0)。RDP-only 重连 RequestedProtocols=0 时
# 原条件不会写 NEG 块（72B CR），与网关期望的形状不符，故 token 存在时恒写。
$anchor13 = "if ((nego->RequestedProtocols > PROTOCOL_RDP) || (nego->sendNegoData))"
if ($patched4.Contains($anchor13) -eq $false) { throw "patch anchor13 not found in nego.c" }
$negoCond = "`t/* gdterm patch: mstsc sends RDP_NEG_REQ(requestedProtocols=0) even for a`n`t * legacy-RDP token reconnect (v0.1.161 golden CR: 19B header + 61B token +`n`t * 8B NEG_REQ 01 00 0008 00000000). Without this an RDP-only token CR omits`n`t * the NEG block (72B CR) and no longer matches the gateway's expected shape. */`n`tif ((nego->RequestedProtocols > PROTOCOL_RDP) || nego->sendNegoData || (nego->RoutingTokenLength > 0))"
$patched4 = $patched4.Replace($anchor13, $negoCond)
# 协商结果诊断（req/sel）：sel=0x0 = 网关只回 li==6（legacy RDP）。
# C# FreeRdpClient 据此在 token 进程级重启时附 /sec:rdp 重放 0x0 请求。
$anchor14 = "settings->NegotiationFlags = nego->flags;"
if ($patched4.Contains($anchor14) -eq $false) { throw "patch anchor14 not found in nego.c" }
$negoDone = "`tWLog_INFO(TAG, `"gdterm redirect nego done: req=0x%x sel=0x%x`", (unsigned)nego->RequestedProtocols, (unsigned)nego->SelectedProtocol);`n"
$patched4 = $patched4.Replace($anchor14, ($anchor14 + "`n" + $negoDone))
Set-Content -Path $negoC -Value $patched4 -NoNewline
Write-Host "Patched nego.c: full X.224 CR + CC hex dumps + token CR carries RDP_NEG_REQ + nego done diag"


# ---- connection.c: auto-reconnect 循环重挂 routing token（rdp_reset 释放 nego 会丢 token）----
$anchor5 = "`tstatus = rdp_client_connect(rdp);`n`n`tif (status)`n`t`tstatus = rdp_client_reconnect_channels(rdp, FALSE);"
if ($src2.Contains($anchor5) -eq $false) { throw "patch anchor5 not found in connection.c" }
$tokenFix = "`tif ((rdp->settings->RedirectionFlags & LB_LOAD_BALANCE_INFO) && rdp->settings->LoadBalanceInfo &&`n`t    (rdp->settings->LoadBalanceInfoLength > 0))`n`t{`n`t`tWLog_INFO(TAG, `"gdterm redirect: auto-reconnect re-attaching routing token (%d bytes)`", (int)rdp->settings->LoadBalanceInfoLength);`n`t`tnego_set_routing_token(rdp->nego, rdp->settings->LoadBalanceInfo, rdp->settings->LoadBalanceInfoLength);`n`t}`n`t/* gdterm patch: auto-reconnect targets the same gateway - it must also`n`t * reuse the negotiated security mode for LB-token resume (see the lock in`n`t * the redirect path above). */`n`tif (rdp->settings->SelectedProtocol == PROTOCOL_RDP)`n`t{`n`t`tWLog_INFO(TAG, `"gdterm redirect: reconnect locked to legacy RDP`");`n`t`trdp->settings->TlsSecurity = FALSE;`n`t`trdp->settings->NlaSecurity = FALSE;`n`t`trdp->settings->ExtSecurity = FALSE;`n`t`trdp->settings->RdpSecurity = TRUE;`n`t}`n"
$reconDiag = "`tWLog_INFO(TAG, `"gdterm redirect: reconnect status=%d proto=0x%x`", status, (unsigned)nego_get_selected_protocol(rdp->nego));`n"
$patched2b = $patched2.Replace($anchor5, ($tokenFix + $anchor5 + "`n" + $reconDiag))
Set-Content -Path $connC -Value $patched2b -NoNewline
Write-Host "Patched connection.c: auto-reconnect re-attaches LB routing token"

# ---- client.c: LOGOFF_BY_USER 也走 auto-reconnect（mstsc 被踢后静默重连的仿真）----
# 堡垒机对 token 重连的处理是注销被路由的会话并发 LOGOFF_BY_USER；
# mstsc 不看错误码照样静默重连（第二次全新连接重新拿登录页），
# FreeRDP 的 client_auto_reconnect_ex 对 LOGOFF_BY_USER 走 default: return FALSE 直接退出。
$clientC = Join-Path $root 'client\common\client.c'
$src5 = Get-Content $clientC -Raw
$anchor8 = "`t`tdefault:`n`t`t`treturn FALSE;`n`t}`n`n`tif (!settings->AutoReconnectionEnabled)"
if ($src5.Contains($anchor8) -eq $false) { throw "patch anchor8 not found in client.c" }
$logoffCase = "`t`tcase ERRINFO_LOGOFF_BY_USER:`n`t`t`t/* gdterm: bastion gateways log off the parked LB-token session when the`n`t`t`tredirect reconnect arrives; mstsc recovers by silently reconnecting. Drop`n`t`t`tthe routing token so retries open a fresh session, and let the retry loop run. */`n`t`t`tsettings->LoadBalanceInfoLength = 0;`n`t`t`tWLog_WARN(TAG, `"gdterm redirect: LOGOFF_BY_USER - dropped routing token, retrying`");`n`t`t`tbreak;`n"
$patched5 = $src5.Replace($anchor8, ($logoffCase + $anchor8))
Set-Content -Path $clientC -Value $patched5 -NoNewline
Write-Host "Patched client.c: auto-reconnect retries on LOGOFF_BY_USER (mstsc-like)"

# ---- gdterm: redirect 重连前恢复客户端原始身份指纹 ----
# 抓包实证（v0.1.161 rdp-dump）：wfreerdp 首连 CI 为 RDP10.7/2296x1217/0x1b 加密组，
# 被 NetScaler 类网关停靠的会话即以此指纹登记；redirect 重连的 CI 却变成
# RDP5/1024x768/0x1（首段会话中 ServerCore/caps 把 settings 降级），网关指纹
# 不匹配 → LOGOFF_BY_USER。mstsc 重连 CI 与首连一致所以存活。
# 补丁：首次 rdp_client_connect 入口快照 RdpVersion/Width/Height/ColorDepth/
# EncryptionMethods 到 rdpRdp 新增字段；rdp_client_redirect 重连前恢复。
$rdpH = Join-Path $root 'libfreerdp\core\rdp.h'
$srcH = Get-Content $rdpH -Raw
$aH = "`tUINT64 outPackets;"
$snapH = "`t/* gdterm: original client identity snapshot (redirect reconnect) */`n`tUINT32 gds_RdpVersion;`n`tUINT32 gds_Width;`n`tUINT32 gds_Height;`n`tUINT32 gds_ColorDepth;`n`tUINT32 gds_EncMethods;`n`tUINT32 gds_SnapValid;"
if ($srcH -notlike "*$aH*") { throw "patch anchor not found in rdp.h" }
if ($srcH.Contains('gds_RdpVersion') -eq $false) {
  $patchedH = $srcH.Replace($aH, $aH + "`n" + $snapH)
  Set-Content -Path $rdpH -Value $patchedH -NoNewline
}
$connC2 = Join-Path $root 'libfreerdp\core\connection.c'
$srcC = Get-Content $connC2 -Raw
# a) 快照：首次 rdp_client_connect 入口（FIPS 块之前），仅当无重定向历史
$aSnap = "`tif (settings->FIPSMode || winpr_FIPSMode())"
if ($srcC.Contains($aSnap) -eq $false) { throw "snapshot anchor not found in connection.c" }
if ($srcC.Contains('gds_SnapValid') -eq $false) {
  $snapC = "/* gdterm: snapshot original client identity before first negotiation */`n`tif ((settings->RedirectionFlags == 0) && !rdp->gds_SnapValid) {`n`t`t/* gdterm: spoof mstsc-like client identity (ver165 golden proof) */`n`t`tsettings->ClientBuild = 19041;`n`t`tsettings->ConnectionType = 7; /* CONNECTION_TYPE_AUTODETECT */`n`t`tsettings->SupportStatusInfoPdu = TRUE;`n`t`tsettings->SupportGraphicsPipeline = TRUE;`n`t`tsettings->SupportDynamicTimeZone = TRUE;`n`t`tsettings->RdpVersion = 0x0008000D;`n`t`tfree(settings->ClientProductId);`n`t`tsettings->ClientProductId = _strdup(`"b87232e6-fe1b-44a2-9802-02b5a49`");`n`t`trdp->gds_RdpVersion = settings->RdpVersion; rdp->gds_Width = settings->DesktopWidth;`n`t`trdp->gds_Height = settings->DesktopHeight; rdp->gds_ColorDepth = settings->ColorDepth;`n`t`trdp->gds_EncMethods = settings->EncryptionMethods; rdp->gds_SnapValid = 1;`n`t}`n"
  $srcC = $srcC.Replace($aSnap, $snapC + $aSnap)
}
# b) 恢复：rdp_client_redirect 的 rdp_client_connect 之前（锚点=已被 credential-clear 补丁改写后的块）
$aRest = "status = rdp_client_connect(rdp);`n`n`tif (status)`n`t`tstatus = rdp_client_reconnect_channels(rdp, TRUE);"
if ($srcC.Contains($aRest) -eq $false) { throw "restore anchor not found in connection.c" }
if ($srcC.Contains('restore identity') -eq $false) {
  $restC = "`tif (rdp->gds_SnapValid) {`n`t`tWLog_INFO(TAG, `"gdterm redirect: restore identity w=%u h=%u ver=0x%08x depth=%u enc=0x%08x`", rdp->gds_Width, rdp->gds_Height, rdp->gds_RdpVersion, rdp->gds_ColorDepth, rdp->gds_EncMethods);`n`t`tsettings->RdpVersion = rdp->gds_RdpVersion; settings->DesktopWidth = rdp->gds_Width;`n`t`tsettings->DesktopHeight = rdp->gds_Height; settings->ColorDepth = rdp->gds_ColorDepth;`n`t`tsettings->EncryptionMethods = rdp->gds_EncMethods;`n`t`t/* gdterm: restore mstsc identity (gcc_read_client_core_data clobbers these) */`n`t`tsettings->ClientBuild = 19041;`n`t`tfree(settings->ClientProductId);`n`t`tsettings->ClientProductId = _strdup(`"b87232e6-fe1b-44a2-9802-02b5a49`");`n`t`tWLog_INFO(TAG, `"gdterm restore: build=%u productId=%s`", settings->ClientBuild, settings->ClientProductId);`n`t}`n`t/* gdterm: pre-connect GCC settings diagnostic */`n`tWLog_INFO(TAG, `"gdterm redirect: pre-connect enc=0x%08x useRdpSec=%d local=%s host=%s:%d rdpVer=0x%08x earlyCaps=0x%04x build=%u w=%u h=%u depth=%u connType=%u`",`n`t          settings->EncryptionMethods, settings->UseRdpSecurityLayer, settings->LocalConnection ? `"yes`" : `"no`",`n`t          settings->ServerHostname, settings->ServerPort, settings->RdpVersion, settings->EarlyCapabilityFlags,`n`t          settings->ClientBuild, settings->DesktopWidth, settings->DesktopHeight, settings->ColorDepth, settings->ConnectionType);`n`t/* gdterm: pre-connect productId productId=%s */`n`tWLog_INFO(TAG, `"gdterm redirect: pre-connect productId=%s`", settings->ClientProductId ? settings->ClientProductId : `"(null)`");`n`t/* gdterm: post-connect GCC settings diagnostic */`n`tstatus = rdp_client_connect(rdp);`n`tif (status)`n`t{`n`t`tWLog_INFO(TAG, `"gdterm redirect: post-connect enc=0x%08x useRdpSec=%d encLevel=%d local=%s selProto=0x%x`",`n`t`t          settings->EncryptionMethods, settings->UseRdpSecurityLayer, settings->EncryptionLevel,`n`t`t          settings->LocalConnection ? `"yes`" : `"no`", settings->SelectedProtocol);`n`t`t/* gdterm: post-connect server encryption method + level */`n`t`tWLog_INFO(TAG, `"gdterm redirect: post-connect serverEncMethod=0x%08x serverEncLevel=%d`",`n`t`t          settings->EncryptionMethods, settings->EncryptionLevel);`n`t}`n`n`tif (status)`n`t`tstatus = rdp_client_reconnect_channels(rdp, TRUE);`n"
  $srcC = $srcC.Replace($aRest, $restC)
}
Set-Content -Path $connC2 -Value $srcC -NoNewline
Write-Host "Patched rdp.h+connection.c: identity snapshot/restore on redirect + mstsc UA spoof"
# ---- gdterm: redirect 前先向旧会话发 MCS ultimatum（mstsc 行为，ver165 实证根因）----
# 抓包实证（tmp/rdp-dump/ver165 vs 08:03 mstsc 黄金样本）：
#   mstsc 首连收 redirect 后先发 9 字节 MCS DisconnectProviderUltimatum
#   (02f0802180) 再 token 重连 → 被接受；wfreerdp 静默关 TCP 直接重连
#   → 0.05s 内 LOGOFF_BY_USER。X.224/CS_CORE 已对齐 mstsc 后仍被踢，
#   唯一剩余行为差异就是旧会话收尾方式。
# rdp_client_redirect 入口处旧 transport/mcs 仍存活（rdp.c:1728 同步调用），
# 在 disconnect_and_clear 之前补发 ultimatum（FreeRDP 现成函数 mcs.c:1219）。
$connC3 = Join-Path $root 'libfreerdp\core\connection.c'
$srcU = Get-Content $connC3 -Raw
$aUlt = "`tsettings = rdp->settings;`n`n`tif (!rdp_client_disconnect_and_clear(rdp))"
if ($srcU.Contains($aUlt) -eq $false) { throw "ultimatum anchor not found in connection.c" }
if ($srcU.Contains('ultimatum before redirect') -eq $false) {
  $ultBlock = "`t/* gdterm patch: send MCS DisconnectProviderUltimatum on the OLD session`n`t * before tearing it down for the redirect reconnect (mstsc does this;`n`t * ver165 wire proof: without it the gateway LOGOFF_BY_USERs the token`n`t * reconnect 0.05s after client info). mcs_write_domain_mcspdu_header +`n`t * per_write_enumerated(0x80) = 02f0802180, identical to mstsc bytes. */`n`tif (rdp->mcs && rdp->mcs->transport)`n`t{`n`t`tWLog_INFO(TAG, `"gdterm redirect: ultimatum before redirect reconnect`");`n`t`tmcs_send_disconnect_provider_ultimatum(rdp->mcs);`n`t}`n"
  $srcU = $srcU.Replace($aUlt, $ultBlock + $aUlt)
}
Set-Content -Path $connC3 -Value $srcU -NoNewline
Write-Host "Patched connection.c: ultimatum before redirect reconnect"

# ---- gdterm: gcc.c earlyCapabilityFlags 补 0x0008 (STRONG_ASYMMETRIC_KEYS) ----
# mstsc 黄金样本早期标志位包含 0x0008，FreeRDP 2.11.7 没有 settings 布尔值控制它，
# 必须直接在 gcc_write_client_core_data 的 earlyCapabilityFlags 构建后 OR 入。
$gccC = Join-Path $root 'libfreerdp\core\gcc.c'
$srcG = Get-Content $gccC -Raw
$aGcc = "`t`tearlyCapabilityFlags |= RNS_UD_CS_SUPPORT_STATUSINFO_PDU;`n`n`tStream_Write_UINT16(s, highColorDepth);"
if ($srcG.Contains($aGcc) -eq $false) { throw "gcc patch anchor not found in gcc.c" }
if ($srcG.Contains('STRONG_ASYMMETRIC_KEYS') -eq $false) {
  $gccBlock = "`t`tearlyCapabilityFlags |= RNS_UD_CS_SUPPORT_STATUSINFO_PDU;`n`t`t/* gdterm patch: OR in STRONG_ASYMMETRIC_KEYS (0x0008) to match mstsc identity */`n`t`tearlyCapabilityFlags |= RNS_UD_CS_STRONG_ASYMMETRIC_KEYS;`n`t`tWLog_INFO(TAG, `"gdterm identity: earlyCaps=0x%04x build=%u connType=%u`", earlyCapabilityFlags, settings->ClientBuild, settings->ConnectionType);`n`n`tStream_Write_UINT16(s, highColorDepth);"
  $srcG = $srcG.Replace($aGcc, $gccBlock)
}
Set-Content -Path $gccC -Value $srcG -NoNewline
Write-Host "Patched gcc.c: STRONG_ASYMMETRIC_KEYS + identity diag"

# ---- gdterm: gcc.c CS_CLUSTER flags 对齐 mstsc（REDIRECTION_VERSION5 + 0x04）----
# 抓包差异：wfreerdp 写 0x0d/0x0f（V4），mstsc 写 0x15/0x17（V5 + 0x04）。
# 0x04 = REDIRECTED_VERSION，mstsc 的额外标志位。
$gccC2 = Join-Path $root 'libfreerdp\core\gcc.c'
$srcG2 = Get-Content $gccC2 -Raw
$aCluster = "flags = REDIRECTION_SUPPORTED | (REDIRECTION_VERSION4 << 2);"
if ($srcG2.Contains($aCluster) -eq $false) { throw "gcc cluster anchor not found in gcc.c" }
if ($srcG2.Contains('gdterm cluster') -eq $false) {
  $clusterBlock = "/* gdterm patch: mstsc CS_CLUSTER flags (VERSION5 + 0x04 REDIRECTED_VERSION) */`n`tflags = REDIRECTION_SUPPORTED | (REDIRECTION_VERSION5 << 2) | 0x04;`n`tWLog_INFO(TAG, `"gdterm cluster: flags=0x%08x sessionId=%u`", flags, settings->RedirectedSessionId);"
  $srcG2 = $srcG2.Replace($aCluster, $clusterBlock)
}
Set-Content -Path $gccC2 -Value $srcG2 -NoNewline
Write-Host "Patched gcc.c: CS_CLUSTER flags -> mstsc style"

# ---- gdterm: gcc.c gcc_write_client_data_blocks 完整 GCC 数据块 hex dump ----
# 重连路径的 GCC 交换（MCS Connect Initial → GCC CS_CORE/CS_SEC/CS_CLUSTER/CS_NET）
# 在 diag.log 中没有任何日志，无法判断服务器看到的是否与首次连接一致。
# 在 gcc_write_client_data_blocks 末尾添加 stream buffer hex dump，
# 捕获客户端发送给服务器的完整 GCC 数据块内容。
$gccC3 = Join-Path $root 'libfreerdp\core\gcc.c'
$srcG3 = Get-Content $gccC3 -Raw
$aGccDump = "`treturn TRUE;`n}`n`nBOOL gcc_read_server_data_blocks"
if ($srcG3.Contains($aGccDump) -eq $false) { throw "gcc dump anchor not found in gcc.c" }
if ($srcG3.Contains('gdterm gcc data blocks') -eq $false) {
  $gccDumpBlock = "`t/* gdterm patch: hex dump complete GCC client data blocks before sending */`n`tWLog_INFO(TAG, `"gdterm gcc data blocks (%d bytes) (gdterm hexdump):`", (int)Stream_Length(s));`n`twinpr_HexDump(TAG, WLOG_INFO, Stream_Buffer(s), (int)Stream_Length(s));`n`treturn TRUE;`n}`n`nBOOL gcc_read_server_data_blocks"
  $srcG3 = $srcG3.Replace($aGccDump, $gccDumpBlock)
}
# winpr/print.h for gcc.c (winpr_HexDump)
$srcG3 = $srcG3 -replace '#include <winpr/crt.h>', "#include <winpr/crt.h>`n#include <winpr/print.h>"
Set-Content -Path $gccC3 -Value $srcG3 -NoNewline
Write-Host "Patched gcc.c: GCC data blocks hex dump"

# ---- gdterm: gcc.c gcc_read_server_security_data 服务器加密方法诊断 ----
# 记录服务器实际选择的加密方法和级别，特别关注重连时的 "non-advertised" 警告。
$gccC4 = Join-Path $root 'libfreerdp\core\gcc.c'
$srcG4 = Get-Content $gccC4 -Raw
$aGccSec = "`tsettings->EncryptionMethods = serverEncryptionMethod;`n`n`t/* Verify encryption level/method combinations"
if ($srcG4.Contains($aGccSec) -eq $false) { throw "gcc security anchor not found in gcc.c" }
if ($srcG4.Contains('gdterm server encryption') -eq $false) {
  $gccSecBlock = "`t/* gdterm patch: log server-selected encryption method and level */`n`tWLog_INFO(TAG, `"gdterm server security enc: method=0x%08x level=%d`", serverEncryptionMethod, settings->EncryptionLevel);`n`tsettings->EncryptionMethods = serverEncryptionMethod;`n`n`t/* Verify encryption level/method combinations"
  $srcG4 = $srcG4.Replace($aGccSec, $gccSecBlock)
}
Set-Content -Path $gccC4 -Value $srcG4 -NoNewline
Write-Host "Patched gcc.c: server encryption method diagnostic"

# ---- gdterm: rdpdr 通道选项对齐 mstsc（去掉 CHANNEL_OPTION_ENCRYPT_RDP）----
# 抓包差异：wfreerdp 写 0xc0800000（INITIALIZED|ENCRYPT_RDP|COMPRESS_RDP），
# mstsc 写 0x80800000（INITIALIZED|COMPRESS_RDP）。去掉 ENCRYPT_RDP 位，
# 通道数据退回到 MCS 层加密（默认行为），不影响功能。
$rdpdrC = Join-Path $root 'channels\rdpdr\client\rdpdr_main.c'
$srcR = Get-Content $rdpdrC -Raw
$aRdpdr = "CHANNEL_OPTION_INITIALIZED | CHANNEL_OPTION_ENCRYPT_RDP | CHANNEL_OPTION_COMPRESS_RDP;"
if ($srcR.Contains($aRdpdr) -eq $false) { throw "rdpdr anchor not found in rdpdr_main.c" }
if ($srcR.Contains('gdterm rdpdr') -eq $false) {
  $rdpdrBlock = "/* gdterm patch: drop ENCRYPT_RDP to match mstsc (0x80800000) */`n`t    CHANNEL_OPTION_INITIALIZED | CHANNEL_OPTION_COMPRESS_RDP;"
  $srcR = $srcR.Replace($aRdpdr, $rdpdrBlock)
}
Set-Content -Path $rdpdrC -Value $srcR -NoNewline
Write-Host "Patched rdpdr_main.c: channel options -> mstsc style"

# ---- gdterm: ber.c BER 整数编码最小化（匹配 mstsc 的 02 02 ff ff）----
# 抓包差异：wfreerdp 写 02 03 00 ff ff（3 字节），mstsc 写 02 02 ff ff（2 字节）。
# FreeRDP 的 ber_write_integer 对值 >= 0x8000 保守地加前导零字节以保证正数，
# 但 MCS 域参解码器视为无符号整数，2 字节编码（MSB=1）同样正确且与 mstsc 一致。
$berC = Join-Path $root 'libfreerdp\crypto\ber.c'
$srcB = Get-Content $berC -Raw
$aBer = "else if (value < 0x800000)`n`t{`n`t`tber_write_universal_tag(s, BER_TAG_INTEGER, FALSE);`n`t`tber_write_length(s, 3);`n`t`tStream_Write_UINT8(s, (value >> 16));`n`t`tStream_Write_UINT16_BE(s, (value & 0xFFFF));`n`t`treturn 5;`n`t}"
if ($srcB.Contains($aBer) -eq $false) { throw "ber anchor not found in ber.c" }
if ($srcB.Contains('gdterm ber') -eq $false) {
  $berBlock = "/* gdterm patch: minimal BER encoding for values 0x8000-0xFFFF (2 bytes, MSB=1) */`n`telse if (value < 0x10000)`n`t{`n`t`tber_write_universal_tag(s, BER_TAG_INTEGER, FALSE);`n`t`tber_write_length(s, 2);`n`t`tStream_Write_UINT16_BE(s, value);`n`t`treturn 4;`n`t}`n`telse if (value < 0x800000)`n`t{`n`t`tber_write_universal_tag(s, BER_TAG_INTEGER, FALSE);`n`t`tber_write_length(s, 3);`n`t`tStream_Write_UINT8(s, (value >> 16));`n`t`tStream_Write_UINT16_BE(s, (value & 0xFFFF));`n`t`treturn 5;`n`t}"
  $srcB = $srcB.Replace($aBer, $berBlock)
}
Set-Content -Path $berC -Value $srcB -NoNewline
Write-Host "Patched ber.c: minimal BER integer encoding -> mstsc style"


# ---- FreeRDP 旧补丁已移除 ----
# 原补丁在 nego_recv li==6 分支强制 redirect 重连 FAIL（RoutingToken>0 && HYBRID），
# 但 NetScaler 只支持 legacy RDP（li==6 是常态），补丁阻止了唯一可行的 legacy RDP 路径。
# C# 层已改：/sec:nla 仅 ForceNLA=true 时传，redirect 重连走自由协商（li==6 → FINAL）。

# ---- OpenSSL 开发库（探测预装路径，否则 choco 安装；2.x 强制依赖 OpenSSL）----
function Find-OpenSslRoot {
  foreach ($p in @('C:\OpenSSL-Win64','C:\Program Files\OpenSSL-Win64','C:\Program Files\OpenSSL',
                   'C:\OpenSSL-v111-win64','C:\OpenSSL-v30-win64','C:\OpenSSL-v3-win64')) {
    if (Test-Path (Join-Path $p 'include\openssl\ssl.h')) { return $p }
  }
  return $null
}
$ossl = Find-OpenSslRoot
if (-not $ossl) {
  Write-Host "Installing OpenSSL via Chocolatey..."
  choco install openssl --yes --no-progress | Out-Null
  $ossl = Find-OpenSslRoot
}
if (-not $ossl) { throw "OpenSSL development libraries not found after choco install" }
Write-Host "OpenSSL root: $ossl"

# ---- CMake 配置 + 编译（静态 CRT 免 VC redist、静态通道、最小依赖）----
# 坑：CMake 把警告写到 stderr，PS5.1 在 EAP=Stop 下会把原生进程的 stderr
# 输出当 ErrorRecord 终止 —— 此段切回 Continue，只以 $LASTEXITCODE 判定成败
$ErrorActionPreference = 'Continue'
$bld = "$env:TEMP\freerdp-build"
if (Test-Path $bld) { Remove-Item -Recurse -Force $bld }
# CMake 4.x 移除了对 cmake_minimum_required(<3.5) 的兼容，
# FreeRDP 2.11.7 声明的是 2.8 —— 用官方逃生门变量放行；
# 静态 CRT 要求全静态（BUILD_SHARED_LIBS=OFF）→ 产物为单个自包含 wfreerdp.exe，
# OpenSSL 同步用 /MT 静态库，避免 /MT 主程序混链 /MD 库的 CRT 状态问题
cmake -S $root -B $bld -G "Visual Studio 17 2022" -A x64 `
  "-DCMAKE_BUILD_TYPE=Release" `
  "-DCMAKE_POLICY_VERSION_MINIMUM=3.5" `
  "-DOPENSSL_ROOT_DIR=$($ossl -replace '\\','/')" `
  "-DWITH_CLIENT_COMMON=ON" "-DWITH_CLIENT=ON" `
  "-DWITH_SERVER=OFF" "-DWITH_SERVER_CHANNELS=OFF" `
  "-DBUILD_TESTING=OFF" "-DWITH_SAMPLE=OFF" "-DWITH_MANPAGES=OFF" `
  "-DWITH_CAIRO=OFF" "-DWITH_JPEG=OFF" "-DWITH_SWSCALE=OFF" "-DWITH_DSP_FFMPEG=OFF" `
  "-DWITH_GSSAPI=OFF" "-DWITH_ICU=OFF" "-DCHANNEL_URBDRC=OFF" `
  "-DBUILTIN_CHANNELS=ON" "-DMSVC_RUNTIME=static" `
  "-DBUILD_SHARED_LIBS=OFF" "-DOPENSSL_USE_STATIC_LIBS=ON"
if ($LASTEXITCODE -ne 0) { throw "cmake configure failed exit=$LASTEXITCODE" }
cmake --build $bld --config Release -- /m /v:m
if ($LASTEXITCODE -ne 0) { throw "FreeRDP build failed exit=$LASTEXITCODE" }

# ---- 收集产物 ----
# 主程序 exe：全静态构建产物，来自构建树 Release 目录
$f = Get-ChildItem -Path $bld -Recurse -Filter 'wfreerdp.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($f) { Copy-Item $f.FullName $frBin -Force; Write-Host "Collected $($f.FullName) ($([math]::Round($f.Length/1MB,1)) MB)" }
else { throw "Build output missing: wfreerdp.exe" }
# OpenSSL 运行时 DLL 必须随包分发：FreeRDP 2.x 自带的 cmake/FindOpenSSL.cmake
# 覆盖了 CMake 内置 FindOpenSSL 模块，OPENSSL_USE_STATIC_LIBS=ON 对它无效 ——
# wfreerdp.exe 实际动态导入 libcrypto-1_1-x64.dll/libssl-1_1-x64.dll（0.1.92–0.1.107
# 全部版本 PE 导入表已验证）。放在 exe 同目录由加载器按「应用程序目录」优先命中；
# DLL 名称随 OpenSSL 大版本漂移（1_1 → 3-x），故递归通配收集而非硬编码文件名。
$osslDlls = Get-ChildItem -Path $ossl -Recurse -Include 'libcrypto*.dll','libssl*.dll' -ErrorAction SilentlyContinue
if (-not $osslDlls) { throw "No OpenSSL runtime DLLs found under $ossl" }
$seen = @{}
foreach ($d in $osslDlls) {
  if ($seen.ContainsKey($d.Name)) { continue }
  $seen[$d.Name] = $true
  Copy-Item $d.FullName (Join-Path $frBin $d.Name) -Force
  Write-Host "Collected $($d.Name) <- $($d.FullName)"
}

# ---- 冒烟测试：/version 能正常退出 ⇒ 加载器依赖完整 ----
# 缺 DLL 时加载器默认弹模态错误框会挂死 CI —— 先 SetErrorMode(3)，
# 子进程继承后缺 DLL 直接退码 STATUS_DLL_NOT_FOUND 而非弹框。
Add-Type -Namespace Native -Name Kernel32 -MemberDefinition '
  [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint uMode);'
[Native.Kernel32]::SetErrorMode(3) | Out-Null   # SEM_FAILCRITICALERRORS|SEM_NOOPENFILEERRORBOX
$wfe = Join-Path $frBin 'wfreerdp.exe'
$pi = New-Object System.Diagnostics.ProcessStartInfo
$pi.FileName = $wfe; $pi.Arguments = '/version'
$pi.UseShellExecute = $false; $pi.CreateNoWindow = $true; $pi.RedirectStandardOutput = $true
$proc = [System.Diagnostics.Process]::Start($pi)
$verOut = $proc.StandardOutput.ReadToEnd()
if (-not $proc.WaitForExit(20000)) { try { $proc.Kill() } catch {}; throw "wfreerdp /version timed out (20s)" }
Write-Host "Smoke: wfreerdp /version => exit=$($proc.ExitCode) out=$($verOut.Trim().Substring(0, [Math]::Min(120, $verOut.Trim().Length)))"
if ($proc.ExitCode -ne 0) { throw "wfreerdp smoke FAIL exit=$($proc.ExitCode) — loader/runtime deps incomplete (missing DLL?)" }

# 保留本次原生构建的原始声明，涵盖静态合入的第三方代码和 OpenSSL。
$lic = Join-Path $root 'LICENSE'
if (-not (Test-Path $lic)) { throw 'FreeRDP source LICENSE missing' }
Copy-Item $lic (Join-Path $frBin 'LICENSE.FreeRDP.txt') -Force
foreach ($pair in @(@($root, 'FreeRDP'), @($ossl, 'OpenSSL'))) {
  $sourceRoot = $pair[0]
  $licenseRoot = Join-Path $frBin (Join-Path 'licenses' $pair[1])
  $licenseFiles = @(Get-ChildItem $sourceRoot -Recurse -File |
    Where-Object { $_.Name -match '(?i)license|licence|notice|copying|copyright|authors' -and $_.Extension -notin '.dll','.exe','.pdb' })
  if ($licenseFiles.Count -eq 0) { throw "No license texts found for $($pair[1]) in $sourceRoot" }
  foreach ($file in $licenseFiles) {
    $relative = $file.FullName.Substring($sourceRoot.TrimEnd('\').Length + 1)
    $destination = Join-Path $licenseRoot $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item $file.FullName $destination -Force
  }
}
$notice = @'
FreeRDP 2.11.7 is distributed under Apache-2.0 and its bundled component licenses.
This build includes gdterm modifications to RDP redirection, security negotiation,
wire encoding, channel options and diagnostic output. It is not an unmodified
upstream binary. The exact patches and build instructions are in
tools/build-freerdp.ps1 in the accompanying SOURCE-CODE.zip.
Upstream: https://github.com/FreeRDP/FreeRDP/releases/tag/2.11.7
Original FreeRDP and OpenSSL notices are preserved under licenses/.
'@
[IO.File]::WriteAllText((Join-Path $frBin 'NOTICE.gdterm.txt'), $notice, (New-Object Text.UTF8Encoding($false)))
Write-Host "===== FreeRDP engine ready: $((Get-ChildItem $frBin -File).Count) files ====="

# classic csproj + PackageReference：先 nuget restore，再 MSBuild Restore
