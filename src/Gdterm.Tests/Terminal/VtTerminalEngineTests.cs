using System;
using System.Drawing;
using System.Linq;
using System.Text;
using Gdterm.Terminal.Rendering.Vt;

namespace Gdterm.Tests.Terminal
{
    /// <summary>
    /// Phase 0：VtNetCore 引擎接线验收（无需 UI / 无需真实 SSH）。
    /// Windows: msbuild 后跑 Gdterm.Tests.exe。
    /// </summary>
    public static class VtTerminalEngineTests
    {
        public static void Run()
        {
            Console.WriteLine("-- VtTerminalEngine (Phase 0) --");
            PlainTextAndCursor();
            HistorySnapshotBeforeRender();
            ShellIntegrationOscDoesNotSwallowOutput();
            WideCharacterCursorColumns();
            TrueColorRgb();
            Color256();
            AltScreenAndClear();
            ScrollAndHistoryCap();
            ParseWebColorHelper();
            SendToHostOnDeviceAttributes();
            ReportConfiguredTerminalName();
            AnswerWindowMetadataQueries();
            AnswerColorPaletteQueries();
            ClipboardOsc52RoundTrip();
            SwallowKittyGraphicsApcs();
            AnswerCursorPositionReports();
            CursorStyleAndBlinkProfile();
            XtGetTcapReplyFraming();
        }

        private static void ShellIntegrationOscDoesNotSwallowOutput()
        {
            foreach (string terminator in new[] { "\u0007", "\u001b\\" })
            foreach (int code in new[] { 133, 633, 1337, 3008 })
            {
                string marker = "\u001b]" + code + ";start=fixture;type=shell;user=runner;cwd=/home/runner" + terminator;
                foreach (int split in new[] { 1, marker.Length - 1, marker.Length })
                using (var eng = new VtTerminalEngine(58, 19, 20000))
                {
                    eng.Feed(marker.Substring(0, split)); eng.Feed(marker.Substring(split));
                    eng.Feed("\u001b[?2004hrunner@host:~$ printf marker\r\nworkflow-marker\r\n");
                    eng.Feed("\u001b]" + code + ";end=fixture;exit=success" + terminator);
                    eng.Feed("prompt> ");
                    Assert.True(eng.GetHistoryLines().Any(l => l.Contains("workflow-marker")), "shell integration OSC " + code + " keeps command output, split=" + split);
                    Assert.True(eng.GetScreenText().Contains("prompt> "), "shell integration OSC " + code + " keeps subsequent prompt");
                }
            }
        }

        private static void HistorySnapshotBeforeRender()
        {
            using (var eng = new VtTerminalEngine(80, 24, 20000))
            {
                eng.Resize(58, 18);
                eng.Feed("prompt> printf marker\r\nworkflow-marker\r\nprompt> ");
                Assert.True(eng.GetHistoryLines().Any(l => l.Contains("workflow-marker")), "history export includes live rows before first render");
                eng.Resize(58, 18);
                Assert.True(eng.GetHistoryLines().Any(l => l.Contains("workflow-marker")), "resize preserves exported history");
                eng.SnapshotVisible();
                Assert.True(eng.GetHistoryLines().Any(l => l.Contains("workflow-marker")), "render preserves exported history");
            }
        }

        private static void WideCharacterCursorColumns()
        {
            using (var eng = new VtTerminalEngine(40, 5, 100))
            {
                eng.Feed("中A😀B");
                // 中/emoji 各占 2 列，ASCII 各占 1 列：2 + 1 + 2 + 1 = 6。
                Assert.Equal(6, eng.CursorColumn, "cursor uses display columns after CJK and emoji");
                Assert.Equal("中A😀B", eng.GetScreenText().Substring(0, 5), "wide text remains user-visible without filler");
                var line = string.Concat(eng.SnapshotVisible().Lines[0].Spans.Select(s => s.Text));
                Assert.True(line.StartsWith("中" + WideText.Filler + "A😀B", StringComparison.Ordinal),
                    "snapshot keeps one model cell per UTF-16 unit including CJK filler");
            }
            // SSH/PTY 可以在四字节 UTF-8 的任一字节处拆包。
            for (int split = 1; split < 4; split++)
            {
                using (var eng = new VtTerminalEngine(40, 5, 100))
                {
                    var bytes = Encoding.UTF8.GetBytes("😀");
                    eng.Feed(bytes.Take(split).ToArray());
                    eng.Feed(bytes.Skip(split).ToArray());
                    eng.Feed("X");
                    Assert.Equal(3, eng.CursorColumn, "split emoji cursor at byte " + split);
                    Assert.True(eng.GetScreenText().StartsWith("😀X", StringComparison.Ordinal),
                        "split emoji survives at byte " + split);
                }
            }
        }

        private static void CursorStyleAndBlinkProfile()
        {
            using (var eng = new VtTerminalEngine(80, 24, 100))
            {
                eng.SetCursorProfile("Underline", true);
                Assert.Equal(3, eng.CursorShape, "profile underline blink default");

                eng.SetCursorProfile("Bar", false);
                Assert.Equal(6, eng.CursorShape, "profile disables default bar blink");

                eng.Feed("\u001b[3 q");
                Assert.Equal(4, eng.CursorShape, "profile disables remote underline blink");

                eng.SetCursorProfile("Block", true);
                eng.Feed("\u001b[5 q");
                Assert.Equal(5, eng.CursorShape, "remote cursor shape overrides profile default");

                eng.Feed("\u001b[0 q");
                Assert.Equal(1, eng.CursorShape, "DECSCUSR default is blinking block");
            }
        }

        /// <summary>配置的 TERM 要进 XTVERSION / XTGETTCAP TN（远端靠这个判断客户端身份）。</summary>
        private static void ReportConfiguredTerminalName()
        {
            using (var eng = new VtTerminalEngine(80, 24, 100))
            {
                var sb = new StringBuilder();
                eng.SendToHost += (s, data) => sb.Append(Encoding.ASCII.GetString(data));

                Assert.Equal("xterm-256color", eng.TerminalName, "default TerminalName");

                eng.TerminalName = "screen-256color";

                sb.Length = 0;
                eng.Feed("\u001b[>q");     // XTVERSION
                Assert.True(sb.ToString().Contains("screen-256color"), "XTVERSION echoes configured TERM");

                sb.Length = 0;
                eng.Feed("\u001bP+q544e\u001b\\");   // XTGETTCAP TN（hex 编码应答）
                var hex = HexDecode(sb.ToString());
                Assert.True(hex.Contains("screen-256color"), "XTGETTCAP TN = configured TERM");
            }
        }

        /// <summary>
        /// XTGETTCAP 应答必须严格是 DCS 1+r&lt;hexname&gt;=&lt;hexvalue&gt; ST（"1+r" 与名字紧贴），
        /// 能力名按大小写不敏感匹配；不支持的能力回 0+r 且不带值。
        /// </summary>
        private static void XtGetTcapReplyFraming()
        {
            using (var eng = new VtTerminalEngine(80, 24, 100))
            {
                var sb = new StringBuilder();
                eng.SendToHost += (s, data) => sb.Append(Encoding.UTF8.GetString(data));

                eng.Feed("\u001bP+q544e\u001b\\");            // TN
                var reply = sb.ToString();
                Assert.True(reply.StartsWith("\u001bP1+r544e=", StringComparison.Ordinal), "XTGETTCAP success framing (no space after 1+r)");
                Assert.True(reply.EndsWith("\u001b\\", StringComparison.Ordinal), "XTGETTCAP ST terminator");

                sb.Length = 0;
                eng.Feed("\u001bP+q726762\u001b\\");          // rgb（小写能力名）
                Assert.Equal("\u001bP1+r726762=382f382f38\u001b\\", sb.ToString(), "XTGETTCAP lookup is case-insensitive");

                sb.Length = 0;
                eng.Feed("\u001bP+q7878\u001b\\");            // xx：不支持
                Assert.Equal("\u001bP0+r7878\u001b\\", sb.ToString(), "XTGETTCAP failure framing");
            }
        }

        /// <summary>
        /// DSR：CSI 6n 必须回 ESC[row;colR，CSI 5n 回 ESC[0n。库两者都不答（实测无任何回写），
        /// 答案还必须是“喂到该字节为止”的光标位置——同包前面的文本要算进去，查询本身不能上屏。
        /// </summary>
        private static void AnswerCursorPositionReports()
        {
            CprCase("空屏 CPR", "", "\u001b[6n", "\u001b[1;1R");
            CprCase("打印 abc 后 CPR", "abc", "\u001b[6n", "\u001b[1;4R");
            CprCase("同包 abc+CPR（前面的文本要算）", "", "abc\u001b[6n", "\u001b[1;4R");
            CprCase("中文后 CPR（宽字符占 2 列）", "中文", "\u001b[6n", "\u001b[1;5R");
            CprCase("同包中文+CPR", "", "中文\u001b[6n", "\u001b[1;5R");
            CprCase("CUP 定位后 CPR", "\u001b[4;7H", "\u001b[6n", "\u001b[4;7R");
            CprCase("换行后 CPR", "ab\r\ncd", "\u001b[6n", "\u001b[2;3R");
            CprCase("DSR 5n", "", "\u001b[5n", "\u001b[0n");

            using (var eng = new VtTerminalEngine(40, 10, 100))
            {
                eng.Feed("AB\u001b[6nCD");
                var text = eng.GetScreenText();
                Assert.True(text.StartsWith("ABCD"), "DSR query must not reach the screen");
            }
        }

        private static void CprCase(string label, string pre, string query, string expected)
        {
            using (var eng = new VtTerminalEngine(40, 10, 100))
            {
                var sb = new StringBuilder();
                eng.SendToHost += (s, data) => sb.Append(Encoding.UTF8.GetString(data));
                if (pre.Length > 0)
                {
                    eng.Feed(pre);
                    sb.Length = 0;
                }
                eng.Feed(query);
                Assert.Equal(expected, sb.ToString(), "CPR: " + label);
            }
        }

        /// <summary>像素/字符尺寸/文本区字符数必须与窗口一致（tmux、neovim 靠这个排版）。</summary>
        private static void AnswerWindowMetadataQueries()
        {
            using (var eng = new VtTerminalEngine(120, 32, 100))
            {
                eng.SetQueryMetadata(null, null, null, 9, 18);   // 单元 9x18px → 120 列 576px 宽、32 行 576px 高
                var sb = new StringBuilder();
                eng.SendToHost += (s, data) => sb.Append(Encoding.ASCII.GetString(data));

                eng.Feed("\u001b[14t");    // 像素尺寸
                Assert.True(sb.ToString().Contains("\u001b[4;576;1080t"), "CSI 14t pixel size 576x1080");
                sb.Length = 0;
                eng.Feed("\u001b[16t");    // 字符尺寸
                Assert.True(sb.ToString().Contains("\u001b[6;18;9t"), "CSI 16t cell size 18x9");
                sb.Length = 0;
                eng.Feed("\u001b[18t");    // 文本区字符数
                Assert.True(sb.ToString().Contains("\u001b[8;32;120t"), "CSI 18t text area 32x120");
            }
        }

        /// <summary>OSC 10/11/4 查询按主题回色；未知索引不乱答。</summary>
        private static void AnswerColorPaletteQueries()
        {
            using (var eng = new VtTerminalEngine(80, 24, 100))
            {
                var sb = new StringBuilder();
                eng.SendToHost += (s, data) => sb.Append(Encoding.ASCII.GetString(data));

                eng.Feed("\u001b]11;?\u0007");
                Assert.True(sb.ToString().Contains("rgb:"), "OSC 11 background answered as rgb:");
                sb.Length = 0;
                eng.Feed("\u001b]4;1;?\u0007");
                Assert.True(sb.ToString().Contains("rgb:"), "OSC 4 palette index answered as rgb:");
            }
        }

        /// <summary>OSC 52 不落盘、只发事件给宿主（免密剪贴板桥）。</summary>
        private static void ClipboardOsc52RoundTrip()
        {
            using (var eng = new VtTerminalEngine(80, 24, 100))
            {
                string got = null;
                eng.ClipboardSetRequested += (s, text) => got = text;
                eng.Feed("\u001b]52;c;" + Convert.ToBase64String(Encoding.UTF8.GetBytes("hello-clip")) + "\u0007");
                // 事件带的是 base64，解码落剪贴板由 UI 做（TerminalControl.OnCellClipboardSetRequested）
                Assert.Equal("hello-clip", got == null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(got)), "OSC 52 → host event → decode");
            }
        }

        /// <summary>不支持的 kitty 图形必须整段吞掉，绝不能把 APC 内容漏到屏幕上。</summary>
        private static void SwallowKittyGraphicsApcs()
        {
            using (var eng = new VtTerminalEngine(80, 24, 100))
            {
                eng.Feed("A\u001b_Gf=32,s=2,v=2;QUJDRA==\u001b\\B");
                var screen = eng.GetScreenText();
                Assert.True(screen.Contains("AB"), "text around kitty APC survives");
                Assert.True(screen.IndexOf("QUJDRA", StringComparison.Ordinal) < 0, "kitty payload not on screen");
            }
        }

        private static string HexDecode(string s)
        {
            var sb = new StringBuilder();
            int i = s.IndexOf('=');
            if (i < 0) return s;
            for (i++; i + 1 < s.Length; i += 2)
            {
                int v;
                if (!int.TryParse(s.Substring(i, 2), System.Globalization.NumberStyles.HexNumber, null, out v)) break;
                sb.Append((char)v);
            }
            return sb.ToString();
        }

        private static void PlainTextAndCursor()
        {
            using (var eng = new VtTerminalEngine(40, 10, 200))
            {
                eng.Feed("Hello");
                var screen = eng.GetScreenText();
                Assert.True(screen.Contains("Hello"), "plain text Hello visible");
                Assert.Equal(5, eng.CursorColumn, "cursor after Hello");
                Assert.Equal(0, eng.CursorRow, "cursor row 0");

                // CSI 左移 2 + 覆写
                eng.Feed("\u001b[2DXX");
                screen = eng.GetScreenText();
                Assert.True(screen.Contains("HelXX") || screen.Contains("XX"), "cursor move + overwrite");
            }
        }

        private static void TrueColorRgb()
        {
            using (var eng = new VtTerminalEngine(40, 5, 100))
            {
                // ESC[38;2;R;G;Bm — 24-bit foreground
                eng.Feed("\u001b[38;2;255;0;0mR\u001b[38;2;0;255;0mG\u001b[38;2;0;0;255mB\u001b[0m");
                var page = eng.SnapshotVisible();
                Assert.True(page != null && page.Lines != null && page.Lines.Count > 0, "truecolor page non-empty");

                var spans = page.Lines[0].Spans;
                Assert.True(spans != null && spans.Count >= 1, "truecolor has spans");

                // 在 span 中找接近纯红/绿/蓝的前景
                bool sawRed = false, sawGreen = false, sawBlue = false;
                foreach (var sp in spans)
                {
                    if (string.IsNullOrEmpty(sp.Text)) continue;
                    if (sp.Text.IndexOf('R') >= 0 && sp.Foreground.R >= 200 && sp.Foreground.G < 80 && sp.Foreground.B < 80)
                        sawRed = true;
                    if (sp.Text.IndexOf('G') >= 0 && sp.Foreground.G >= 200 && sp.Foreground.R < 80 && sp.Foreground.B < 80)
                        sawGreen = true;
                    if (sp.Text.IndexOf('B') >= 0 && sp.Foreground.B >= 200 && sp.Foreground.R < 80 && sp.Foreground.G < 80)
                        sawBlue = true;
                }

                Assert.True(sawRed, "truecolor red 38;2;255;0;0");
                Assert.True(sawGreen, "truecolor green 38;2;0;255;0");
                Assert.True(sawBlue, "truecolor blue 38;2;0;0;255");

                using (var colon = new VtTerminalEngine(40, 5, 100))
                {
                    colon.Feed("\u001b[38:2::255:80:120mC\u001b[0m");
                    var cp = colon.SnapshotVisible();
                    var c = cp.Lines[0].Spans.FirstOrDefault(s => s.Text != null && s.Text.IndexOf('C') >= 0);
                    Assert.True(c != null && c.Foreground.R == 255 && c.Foreground.G == 80 && c.Foreground.B == 120,
                        "colon SGR truecolor 38:2::r:g:b");
                }

                Console.WriteLine("   truecolor spans: " + string.Join(" | ",
                    spans.Where(s => !string.IsNullOrWhiteSpace(s.Text))
                         .Select(s => s.Text.Trim() + "@" + s.Foreground.R + "," + s.Foreground.G + "," + s.Foreground.B)));
            }
        }

        private static void Color256()
        {
            using (var eng = new VtTerminalEngine(40, 5, 100))
            {
                // ESC[38;5;196m — 256-color bright red (cube)
                eng.Feed("\u001b[38;5;196mX\u001b[0m");
                var page = eng.SnapshotVisible();
                var spans = page.Lines[0].Spans;
                bool saw = false;
                foreach (var sp in spans)
                {
                    if (sp.Text != null && sp.Text.IndexOf('X') >= 0 && sp.Foreground.R > 150)
                    {
                        saw = true;
                        Console.WriteLine("   256-color X fg=" + sp.Foreground.R + "," + sp.Foreground.G + "," + sp.Foreground.B);
                    }
                }
                Assert.True(saw, "256-color index 196 produces red-ish cell");
            }
        }

        private static void AltScreenAndClear()
        {
            using (var eng = new VtTerminalEngine(20, 8, 100))
            {
                eng.Feed("LINE1\r\nLINE2\r\nLINE3");
                Assert.True(eng.GetScreenText().Contains("LINE1"), "before alt: LINE1");

                // DECSET 1049 — alternate screen + clear (xterm)
                eng.Feed("\u001b[?1049h");
                eng.Feed("TUI-APP");
                var alt = eng.GetScreenText();
                Assert.True(alt.Contains("TUI-APP"), "alt screen shows TUI-APP");

                // Exit alt screen
                eng.Feed("\u001b[?1049l");
                var normal = eng.GetScreenText();
                // 回到主缓冲后 LINE1 应仍在（或至少不是只有 TUI-APP）
                Assert.True(normal.Contains("LINE1") || !normal.Contains("TUI-APP"),
                    "exit alt restores primary buffer");
            }
        }

        private static void ScrollAndHistoryCap()
        {
            using (var eng = new VtTerminalEngine(10, 5, 30))
            {
                Assert.Equal(30, eng.MaximumHistoryLines, "history cap set");
                for (int i = 0; i < 40; i++)
                    eng.Feed("R" + i + "\r\n");

                // 不应崩溃；可见区仍有内容
                var text = eng.GetScreenText();
                Assert.True(!string.IsNullOrEmpty(text), "scrolled screen non-empty");
                Assert.True(eng.MaximumHistoryLines <= 2000, "history hard cap");
            }
        }

        private static void ParseWebColorHelper()
        {
            var c = VtTerminalEngine.ParseWebColor("#FF0000", Color.Black);
            Assert.Equal(255, c.R, "parse R");
            Assert.Equal(0, c.G, "parse G");
            Assert.Equal(0, c.B, "parse B");

            var fb = VtTerminalEngine.ParseWebColor(null, Color.Blue);
            Assert.Equal(Color.Blue.B, fb.B, "null fallback");
        }

        private static void SendToHostOnDeviceAttributes()
        {
            using (var eng = new VtTerminalEngine(40, 10, 100))
            {
                byte[] got = null;
                eng.SendToHost += (s, data) => { got = data; };

                // CSI c — Device Attributes primary
                eng.Feed("\u001b[c");
                Assert.True(got != null && got.Length > 0, "DA response via SendToHost");
                var resp = Encoding.ASCII.GetString(got);
                Console.WriteLine("   DA response: " + resp.Replace("\u001b", "<esc>"));
                Assert.True(resp.IndexOf('[') >= 0 || resp.IndexOf("\u001b") >= 0, "DA looks like CSI");
            }
        }
    }
}
