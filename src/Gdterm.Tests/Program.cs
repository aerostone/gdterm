using System;
using System.Windows.Forms;
using Gdterm.Tests.Ai;
using Gdterm.Tests.Connections;
using Gdterm.Tests.Core;
using Gdterm.Tests.Logging;
using Gdterm.Tests.Scanning;
using Gdterm.Tests.Security;
using Gdterm.Tests.Sftp;
using Gdterm.Tests.Terminal;
using Gdterm.Tests.Ui;

namespace Gdterm.Tests
{
    /// <summary>
    /// 控制台测试入口。Windows:
    ///   msbuild gdterm.sln /p:Configuration=Release
    ///   src\Gdterm.Tests\bin\Release\Gdterm.Tests.exe
    /// 退出码 0=全过，1=有失败。
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// 复刻生产入口的全局渲染初始化：视觉样式、文本渲染、AntdUI 暗色、ToolStrip 渲染器。
        /// 缺任何一项，"测试里的界面"就不是"用户的界面"。
        /// </summary>
        private static void InitUiHost()
        {
            try { Application.EnableVisualStyles(); } catch { }
            // WinForms 原生控件（拖放/OLE/剪贴板）要求 STA。补这一步是幂等的：
            // 线程本来就是 STA（Main 上的 [STAThread]）时直接返回。
            try { Application.OleRequired(); } catch { }
            try { Application.SetCompatibleTextRenderingDefault(false); } catch { }
            try { AntdUI.Config.IsDark = true; } catch { }
            try { ToolStripManager.Renderer = new Gdterm.UI.Diagnostics.GdtermToolStripRenderer(); } catch { }
        }

        private static int RunUiHost(Func<int> run)
        {
            // DoEvents 的临时消息循环结束后会卸载 WinForms 同步上下文。
            // 在它之后直接启动 await 会落到线程池，隐藏空态首次显示时甚至会在
            // MTA 线程创建拖放句柄。使用与产品一致的持久消息循环执行所有 UI 用例。
            int result = 1;
            using (var context = new ApplicationContext())
            using (var dispatcher = new Control())
            {
                var handle = dispatcher.Handle;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    try { result = run(); }
                    catch (Exception ex) { Console.WriteLine("UI host failed: " + ex); }
                    finally
                    {
                        Gdterm.UI.Diagnostics.CrashLog.FlushSync();
                        context.ExitThread();
                    }
                }));
                Application.Run(context);
            }
            return result;
        }
        // [STAThread] 不是可选装饰：WinForms 原生控件（TreeView 的拖放注册、剪贴板、
        // OLE 相关消息）在 MTA 线程上会卡死在句柄创建里。CI 实证（2026-11-12）：
        // ui-smoke 主线程一直跑在 MTA 上，connection-tree 这一页在
        // Controls.Add(TreeView) 处永久挂住（AllowDrop=true 触发 RegisterDragDrop），
        // 而 MainForm 那一路因为自带 STA 线程所以照常通过——掩盖了这个缺口。
        // 产品入口 Gdterm.UI.Program.Main 本来就是 STA，测试宿主必须一致，
        // 否则"测试里的界面"就不是"用户的界面"。
        [STAThread]
        public static int Main(string[] args)
        {
            if (Gdterm.Tests.ApplicationServices.MasterPasswordChangeTests.RunFixture(args)) return 0;
            if (Gdterm.Tests.ApplicationServices.ProxyPasswordTests.RunFixture(args)) return 0;
            if (Tools.NetworkDiagnosticsExecutionTests.RunFixture(args)) return 0;
            if (args.Length > 0 && args[0] == "--vault-interop") return ApplicationServices.VaultInteropFixture.Run(args);
            // 全局 UI 初始化必须和 Gdterm.UI.Program.Main 一致——2026-11-07 发现宿主漏了这一步：
            // AntdUI 用的是浅色色板（截图里底栏按钮是一片白块）、原生控件走 classic 渲染，
            // 于是所有 dump/截图的尺寸与颜色都不是用户实际看到的那套。证据本身失真，门禁再绿也没意义。
            InitUiHost();

            // 渲染性能基准：--perf-bench [out.json]（P2-8 基线；Windows GDI 路径）。
            // 放在单测之前：CI 里单测已经单独跑过，基准模式不必重复。
            int perfIdx = Array.IndexOf(args, "--perf-bench");
            if (perfIdx >= 0)
            {
                string perfOut = perfIdx + 1 < args.Length ? args[perfIdx + 1] : null;
                return PerfBench.Run(perfOut);
            }

            // 专用 UI 模式直接进入各自宿主；CI 的 Unit tests 步骤单独验证共享逻辑。
            Assert.Reset();
            // L2 矩阵：--ui-matrix [outDir] 才跑（DPI × 字号 × 主题，要桌面会话；比冒烟更慢）
            int mxIdx = Array.IndexOf(args, "--ui-matrix");
            if (mxIdx >= 0)
            {
                string[] mxArgs = new string[args.Length - mxIdx - 1];
                Array.Copy(args, mxIdx + 1, mxArgs, 0, mxArgs.Length);
                return RunUiHost(() => UiMatrixSmoke.Run(mxArgs));
            }

            // UI 冒烟：--ui-smoke [outDir] 才跑（要桌面会话，默认单元测试不跑）
            int uiIdx = Array.IndexOf(args, "--ui-smoke");
            if (uiIdx >= 0)
            {
                string[] smokeArgs = new string[args.Length - uiIdx - 1];
                Array.Copy(args, uiIdx + 1, smokeArgs, 0, smokeArgs.Length);
                return RunUiHost(() => UiSmokeRunner.Run(smokeArgs));
            }

            Console.WriteLine("=== gdterm unit tests (zero-NuGet runner) ===");

            // 单测抛异常不允许拖死整个进程——GHA 实证（0.1.4xx）：一个测试的
            // IndexOutOfRange 未捕获，后续全部测试未跑、证据只剩第一个失败。
            void RunTest(string name, Action run)
            {
                try { run(); }
                catch (Exception ex)
                {
                    Assert.True(false, name + " threw: " + ex.GetType().Name + ": " + ex.Message);
                    Console.WriteLine(ex.StackTrace);
                }
            }

            RunTest("DefaultPorts", DefaultPortsTests.Run);
            RunTest("LogSanitizer", LogSanitizerTests.Run);
            RunTest("LogonScriptWorkflow", ApplicationServices.LogonScriptWorkflowTests.Run);
            RunTest("SessionLockWorkflow", ApplicationServices.SessionLockWorkflowTests.Run);
            RunTest("PlatformCredentials", ApplicationServices.PlatformCredentialTests.Run);
            RunTest("CredentialResolver", ApplicationServices.CredentialResolverTests.Run);
            RunTest("VaultPersistence", ApplicationServices.VaultPersistenceTests.Run);
            RunTest("MasterPasswordStore", ApplicationServices.MasterPasswordStoreTests.Run);
            RunTest("ConnectionWorkspace", ConnectionWorkspaceTests.Run);
            RunTest("LogonScriptStore", LogonScriptStoreTests.Run);
            RunTest("ConnectionHostProtection", ConnectionHostProtectionTests.Run);
            RunTest("ConnectionStoreJson", ConnectionStoreJsonTests.Run);
            RunTest("JsonRoundTrip", JsonRoundTripTests.Run);
            RunTest("ConnectionConfigCopy", ConnectionConfigCopyTests.Run);
            RunTest("ChatHistoryStore", ChatHistoryStoreTests.Run);
            RunTest("AiAssistantService", AiAssistantServiceTests.Run);
            RunTest("CommandHistoryStore", CommandHistoryStoreTests.Run);
            RunTest("CommandHistoryQuery", CommandHistoryQueryTests.Run);
            RunTest("ExternalFormatImporter", ExternalFormatImporterTests.Run);
            RunTest("SshConnectionInfoFactory", Gdterm.Tests.Tunnel.SshConnectionInfoFactoryTests.Run);
            RunTest("SshKeyAuthentication", SshKeyAuthenticationTests.Run);
            RunTest("NetworkDiagnosticsExecution", Tools.NetworkDiagnosticsExecutionTests.Run);
            RunTest("NetworkDiagnosticsTool", Gdterm.Tests.Tools.NetworkDiagnosticsToolTests.Run);
            RunTest("OnlineLinks", OnlineLinksTests.Run);
            RunTest("Otp", OtpTests.Run);
            RunTest("CredentialPayload", CredentialPayloadTests.Run);
            RunTest("SecretFinding", SecretFindingTests.Run);
            RunTest("SecurityManagerHash", SecurityManagerHashTests.Run);
            RunTest("MasterPasswordChange", Gdterm.Tests.ApplicationServices.MasterPasswordChangeTests.Run);
            RunTest("CommandGate", CommandGateTests.Run);
            RunTest("CommandPromptPolicy", CommandPromptPolicyTests.Run);
            RunTest("HostKeyVerification", HostKeyVerificationTests.Run);
            RunTest("SftpSyncPlanner", SftpSyncPlannerTests.Run);
            RunTest("SftpPermission", SftpPermissionTests.Run);
            RunTest("TerminalProfile", TerminalProfileTests.Run);
            RunTest("VtTerminalEngine", VtTerminalEngineTests.Run);
            RunTest("MultiSession", MultiSessionTests.Run);
            RunTest("TerminalOutputTail", TerminalOutputTailTests.Run);
            RunTest("ReverseVideo", ReverseVideoTests.Run);
            RunTest("TerminalSelection", TerminalSelectionTests.Run);
            RunTest("ToolWorkflow", Gdterm.Tests.Tools.ToolWorkflowTests.Run);
            RunTest("TerminalSearchEngine", TerminalSearchEngineTests.Run);
            RunTest("TerminalPasteContent", TerminalPasteContentTests.Run);
            RunTest("MouseWheelDeltaAccumulator", MouseWheelDeltaAccumulatorTests.Run);
            RunTest("TerminalNotification", TerminalNotificationTests.Run);
            RunTest("TriggerAndLimits", TriggerAndLimitsTests.Run);
            RunTest("ZmodemReceiver", ZmodemReceiverTests.Run);
            RunTest("PortableDownload", PortableDownloadTests.Run);
            RunTest("DeviceSessions", DeviceSessionTests.Run);
            RunTest("SessionTransfer", SessionTransferTests.Run);
            RunTest("MacroRecorder", MacroRecorderTests.Run);
            RunTest("TerminalCapture", TerminalCaptureTests.Run);
            RunTest("ScanPlugin", ScanPluginTests.Run);
            RunTest("AiSettingsFile", AiSettingsFileTests.Run);
            RunTest("PaletteUsageStore", PaletteUsageStoreTests.Run);
            RunTest("TrashStore", TrashStoreTests.Run);
            RunTest("HexDump", HexDumpTests.Run);
            RunTest("SessionRecording", SessionRecordingTests.Run);
            RunTest("L10nDictionary", L10nDictionaryTests.Run);
            RunTest("AppearanceSettings", Gdterm.Tests.Ui.AppearanceSettingsTests.Run);

            // 可观测性失败信号（A4/A5/A8/A9）——依赖 CrashLog.Initialize 改写全局路径，必须最后跑
            RunTest("Observability", ObservabilityTests.Run);

            Console.WriteLine();
            Console.WriteLine("Passed: {0}  Failed: {1}", Assert.Passes, Assert.Failures);
            if (Assert.Failures > 0)
            {
                Console.WriteLine("--- failures ---");
                foreach (var m in Assert.Messages)
                    Console.WriteLine(m);
                return 1;
            }
            Console.WriteLine("ALL OK");
            return 0;
        }
    }
}
