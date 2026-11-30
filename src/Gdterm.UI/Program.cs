using System;
using System.IO;
using System.Windows.Forms;
using Gdterm.AI;
using Gdterm.AI.Models;
using Gdterm.Connections;
using Gdterm.KeePass;
using Gdterm.Logging;
using Gdterm.Security;
using Gdterm.Security.Models;
using Gdterm.Security.Otp;
using Gdterm.Sftp;
using Gdterm.Terminal;
using Gdterm.Rdp;
using Gdterm.Tools;
using Gdterm.Tools.Modules;
using Gdterm.Tunnel;
using Gdterm.UI.Diagnostics;
using Gdterm.UI.Forms;
using Gdterm.UI.Services;
using Gdterm.Logging.Models;
using System.Threading.Tasks;
using Gdterm.Core;

namespace Gdterm.UI
{
    static class Program
    {
        /// <summary>诊断日志根目录：程序主目录下 logs\（绿色版便携，随包携带）。</summary>
        public static readonly string LogsDir = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "logs");

        /// <summary>
        /// 会话录制根目录（P1-2）：data\recordings\。
        /// 与 logs\terminal\ 的文本日志分开：录制是原始字节流，体量大、需要成套回放，
        /// 混在日志目录里会被日志清理策略连带删掉。
        /// </summary>
        public static readonly string RecordingsDir = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "data", "recordings");

        [STAThread]
        static void Main()
        {
            // app.manifest 已声明 PerMonitorV2 DPI awareness，OS 会自动处理缩放。
            // 不要再调用 SetProcessDPIAware —— 那会和 manifest 冲突，且让 WinForms 再做一次手工缩放。
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Gdterm.UI.Tools.ToolPanelHelper.DpiFactor = Gdterm.UI.Services.DpiScale.Factor;

            // AntdUI 全局初始化：暗色模式。主色在加载用户主题后设置，确保两套控件使用同一 token。
            // 新 UI 逐步接入 AntdUI 控件；存量原生窗体不受影响（两套体系分区共存）。
            try
            {
                AntdUI.Config.IsDark = true;
            }
            catch { }

            // 统一 ToolStrip / MenuStrip / StatusStrip 渲染：暗色专业主题。
            // 默认的 SystemRenderer 在自定义暗色 BackColor 上会留灰边;
            // ProfessionalRenderer 跟随系统主题色彩表格，没有突兑。
            // 这个小修改让菜单/状态栏瞬间「稳重」，不再发虚。
            try
            {
                ToolStripManager.Renderer = new Gdterm.UI.Diagnostics.GdtermToolStripRenderer();
            }
            catch { }

            var appDir = AppDomain.CurrentDomain.BaseDirectory;
            var dataDir = Path.Combine(appDir, "data");
            var configDir = Path.Combine(dataDir, "config");
            var logsDir = LogsDir;
            var toolsConfigDir = Path.Combine(configDir, "tools");

            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(logsDir);
            Directory.CreateDirectory(toolsConfigDir);
            Directory.CreateDirectory(Path.Combine(logsDir, "commands"));
            Directory.CreateDirectory(Path.Combine(logsDir, "terminal"));
            try { Directory.CreateDirectory(RecordingsDir); } catch { }

            try
            {
                GlobalAppearance = Gdterm.UI.Forms.AppearanceSettings.Load(
                    Path.Combine(configDir, "appearance.ini"));
            }
            catch { GlobalAppearance = new Gdterm.UI.Forms.AppearanceSettings(); }
            // 界面语言（i18n）：必须在任何窗体构造前加载，T() 在构造时取值
            try { Gdterm.Core.L10n.Load(GlobalAppearance.Language); } catch { }
            // 初始外壳主题（与终端 ColorScheme 独立）
            try { Gdterm.UI.Diagnostics.GdtermColorTable.ApplyTheme(GlobalAppearance.UiTheme); } catch { }
            try { AntdUI.Style.SetPrimary(Gdterm.UI.Diagnostics.GdtermColorTable.Accent); } catch { }

            // 调试配置（控制连接对话框抓包等调试选项显隐）
            try
            {
                DebugConfig = Gdterm.UI.DebugConfig.Load(
                    Path.Combine(configDir, "debug.ini"));
            }
            catch { DebugConfig = new Gdterm.UI.DebugConfig(); }


            // 全局未处理异常：落盘 diag.log + 审计（audit 就绪后补写）
            CrashLog.Initialize(logsDir);

            // 原生 DLL 搜索目录：winpty.dll 等集中放 lib\（DllImport 默认只搜 exe 目录，
            // 集中分类后需 SetDllDirectory 让 Windows 加载器也搜 lib\；lib\ 不存在则跳过，
            // 开发构建态 winpty.dll 仍在 exe 目录照样可加载）。
            try
            {
                var libDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lib");
                if (Directory.Exists(libDir))
                    SetDllDirectory(libDir);
            }
            catch { }
            // 随附终端工具加入 PATH：本地终端子进程（ConPTY/winpty/cmd/PowerShell）直接敲 fzf/fd 即可用。
            // 业界布局 bin\ 放 CLI 工具；保留 fzf\/fd\ 兑容旧发行包布局。追加在末尾，系统里若已装更新版本优先用系统的。
            try
            {
                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var toolDirs = new[]
                {
                    Path.Combine(baseDir, "bin"),
                    Path.Combine(baseDir, "fzf"),
                    Path.Combine(baseDir, "fd")
                };
                var existing = Environment.GetEnvironmentVariable("PATH") ?? "";
                var add = new System.Text.StringBuilder();
                foreach (var d in toolDirs)
                {
                    if (Directory.Exists(d) &&
                        (existing + ";" + add).IndexOf(d, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        if (add.Length > 0) add.Append(';');
                        add.Append(d);
                    }
                }
                if (add.Length > 0)
                    Environment.SetEnvironmentVariable("PATH", existing.TrimEnd(';') + ";" + add);
            }
            catch { }

            // RDP 诊断日志接线：Gdterm.Rdp 的静态 sink → diag.log（source 带级别前缀，与 DiagLog 同约定）
            try
            {
                Gdterm.Rdp.RdpLog.Initialize((source, message) =>
                    CrashLog.Write(source, new Exception(message ?? ""), isTerminating: false));
            }
            catch { }
            // 终端层诊断日志接线：渲染器/会话/引擎（Gdterm.Terminal 不引用 UI，同 RdpLog 模式）
            try
            {
                Gdterm.Terminal.Diagnostics.TerminalLog.Initialize((source, message) =>
                    CrashLog.Write(source, new Exception(message ?? ""), isTerminating: false));
            }
            catch { }
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                CrashLog.Write("Application.ThreadException", e.Exception, isTerminating: false);
                try
                {
                    MessageBox.Show(
                        L10n.T("发生未处理错误，详情已写入 logs/diag.log\n\n") +
                        (e.Exception != null ? e.Exception.Message : ""),
                        "gdterm",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
                catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                CrashLog.Write("AppDomain.UnhandledException", ex, isTerminating: e.IsTerminating);
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                CrashLog.Write("TaskScheduler.UnobservedTaskException", e.Exception, isTerminating: false);
                try { e.SetObserved(); } catch { }
            };

            var connectionsPath = Path.Combine(dataDir, "connections.json");
            var keepassPath = Path.Combine(dataDir, "gdterm.kdbx");
            // 配置优先 INI；兼容旧 master-password.json
            var passwordConfigPath = Path.Combine(dataDir, "master-password.ini");
            var passwordConfigPathLegacy = Path.Combine(dataDir, "master-password.json");
            // bookmarks + recent 都在 dataDir 下由 BookmarkStoreJson 管理
            var commandHistoryDir = Path.Combine(logsDir, "commands");
            var dangerousCmdPath = Path.Combine(configDir, "dangerous-commands.json");
            var folderCredPath = Path.Combine(dataDir, "folder-credentials.json");
            var sessionStatePath = Path.Combine(dataDir, "session-state.json");
            var quickCmdPath = Path.Combine(dataDir, "quick-commands.json");
            var cmdTemplatePath = Path.Combine(dataDir, "command-templates.json");
            var keybindPath = Path.Combine(configDir, "keybindings.json");
            var highlightPath = Path.Combine(configDir, "highlights.json");

            MasterPasswordConfig savedPasswordConfig;
            try { savedPasswordConfig = MasterPasswordStore.Load(dataDir); }
            catch (Exception ex)
            {
                DiagLog.Swallowed("Program.LoadPasswordConfig", ex);
                MessageBox.Show(L10n.T("主密码配置损坏，请恢复备份后重试。"));
                return;
            }

            bool isFirstRun = savedPasswordConfig == null;
            var securityManager = new SecurityManager(
                idleTimeout: TimeSpan.FromMinutes(10),
                passwordConfig: savedPasswordConfig);

            if (isFirstRun && File.Exists(keepassPath))
            {
                KeePassUnlockForm recovery = null;
                try
                {
                    recovery = new KeePassUnlockForm(null, async password =>
                    {
                        var restored = await System.Threading.Tasks.Task.Run(() =>
                            Gdterm.ApplicationServices.MasterPasswordRecovery.VerifyExistingVaultAsync(keepassPath, password));
                        if (recovery.IsDisposed || recovery.Disposing || restored == null) return false;
                        var replacement = new SecurityManager(TimeSpan.FromMinutes(10), restored);
                        try
                        {
                            if (!replacement.Unlock(password)) return false;
                            MasterPasswordStore.Save(dataDir, restored);
                            securityManager.Dispose(); securityManager = replacement; replacement = null;
                            return true;
                        }
                        finally { replacement?.Dispose(); }
                    });
                    if (recovery.ShowDialog() != DialogResult.OK) { securityManager.Dispose(); return; }
                }
                finally { recovery?.Dispose(); }
            }
            else if (isFirstRun)
            {
                using (var wizard = new SetupWizardForm(securityManager))
                {
                    if (wizard.ShowDialog() != DialogResult.OK)
                        return;
                }
                SavePasswordConfig(securityManager.GetPasswordConfig(), passwordConfigPath);
            }

            // connections.json 主机/用户名：有主密码时用 gdk2 风格可逆保护（无主密码则明文兼容）
            WireConnectionHostProtection(securityManager);
            // nyaterm 对比 B1：OTP 密钥为真机密，设主密码时 AES（gdo1:），无主密码明文兼容
            WireOtpSecretProtection(securityManager);
            var otpStore = new OtpStoreJson(Path.Combine(dataDir, "otp-entries.json"));
            var connectionStore = new ConnectionStoreJson(connectionsPath);
            var tunnelManager = new TunnelManager();
            var terminalFactory = new TerminalSessionFactory();
            var rdpFactory = new RdpClientFactory();
            var sftpFactory = new SftpServiceFactory();
            var keepassService = new KeePassService(keepassPath);
            var rdpCredentials = new Gdterm.UI.Platform.WindowsRdpCredentialStore();
            // 首次运行（或 .kdbx 被删除）时，用主密码初始化 KeePass 密码库；否则尝试解锁，
            // 这样进入主界面后连接才不会因“密码库未解锁”而拿不到凭据。
            try
            {
                var masterPw = securityManager.GetMasterPassword();
                if (!string.IsNullOrEmpty(masterPw))
                {
                    keepassService.EnsureDatabaseAsync(masterPw).GetAwaiter().GetResult();
                }
            }
            catch (Exception ex) { DiagLog.Swallowed("Program.KeePassInit", ex); }
            // 异常退出时尽量清掉本进程注入的 TERMSRV 凭据
            AppDomain.CurrentDomain.ProcessExit += (s, e) =>
            {
                DiagLog.Try("Program.ProcessExit.CleanupRdp", () => rdpCredentials.CleanupAllRdpCredentials());
            };
            AppDomain.CurrentDomain.DomainUnload += (s, e) =>
            {
                DiagLog.Try("Program.DomainUnload.CleanupRdp", () => rdpCredentials.CleanupAllRdpCredentials());
            };
            // 试运行默认：连接/命令/安全/凭据使用全开，便于排查「点连接无反应」
            var auditConfig = new AuditLogConfig
            {
                LogConnections = true,
                LogCommands = true,
                LogSecurityEvents = true,
                LogCredentialUsage = true,
                LogAiInteractions = true,
                SanitizeCommands = true,
                SanitizeAiContent = true,
                EncryptLogs = false,
                MaxFileCount = 20,
                MaxFileSizeMB = 10,
                RetentionDays = 30
            };
            var auditLogger = new AuditLogger(logsDir, auditConfig);
            GlobalExceptionBridge.Attach(auditLogger);
            DiagLog.Info("Program.Main", "gdterm v" + (typeof(Program).Assembly.GetName().Version)
                + "; audit debug defaults enabled; logsDir=" + logsDir);
            var aiConfig = new AiConfiguration
            {
                ApiEndpoint = "https://api.openai.com/v1",
                Model = "gpt-4",
                MaxTokens = 2048,
                Temperature = 0.7
            };
            // AI 对话历史持久化（F4：data/ai-chat-history.json，跨重启保留；清空按钮仍即时生效）
            var aiService = new AiAssistantService(aiConfig,
                new Gdterm.AI.ChatHistoryStore(Path.Combine(dataDir, "ai-chat-history.json")));
            // 主机密钥校验（2026-11 功能缺口审计 P0）：可写一份在本程序目录（绿色版不去改用户 ~/.ssh），
            // 同时只读叠加系统 known_hosts——用户命令行里连过的机器进 gdterm 就不再重复询问。
            var knownHostsPath = Path.Combine(configDir, "known_hosts");
            var systemKnownHosts = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "known_hosts");
            SshHostKeyGuard.Configure(
                new Gdterm.Core.Security.KnownHostsStore(knownHostsPath, systemKnownHosts),
                new HostKeyPromptUi());
            // Tunnel 不引用日志程序集（架构 F2），日志出口由组合根接进来
            SshHostKeyGuard.LogSink = (source, message) =>
            {
                try { DiagLog.Info(source, message); } catch { }
            };

            var dangerousCmdDetector = new DangerousCommandDetector(dangerousCmdPath);
            // 唯一的命令闸门：终端/粘贴/宏/键位/登录脚本/批量/广播/AI 全部共用一个，
            // 会话级豁免才能跨入口一致（否则每个面板各判一套，豁免了这边还弹）。
            var commandGate = new Gdterm.Security.CommandGate(dangerousCmdDetector);
            var folderCredStore = new FolderCredentialStoreJson(folderCredPath);
            var sessionStateStore = new SessionStateStore(sessionStatePath);
            var bookmarkStore = new BookmarkStoreJson(dataDir);
            var commandHistoryStore = new CommandHistoryStore(commandHistoryDir);
            var quickCommandStore = new QuickCommandStore(quickCmdPath);
            var cmdTemplateStore = new CommandTemplateStore(cmdTemplatePath);
            try { cmdTemplateStore.Load(); } catch { }
            var keyBindingStore = new TerminalKeyBindingStore(keybindPath);
            var highlightStore = new HighlightStore(highlightPath);
            var reconnectWatchdog = new AutoReconnectWatchdog { MaxRetries = 5 };
            var multiChannelManager = new MultiChannelManager();

            // 工具注册（内置，非插件）
            var toolRegistry = new ToolRegistry();
            try
            {
                toolRegistry.Register(new CertificateInstallerTool());
                toolRegistry.Register(new TimeSyncTool());
                toolRegistry.Register(new RepoConfigTool());
                toolRegistry.Register(new PortScannerTool());
                toolRegistry.Register(new NetworkScannerTool());
                toolRegistry.Register(new NetworkDiagnosticsTool());
                toolRegistry.LoadAllConfigs();
            }
            catch (Exception ex)
            {
                DiagLog.Swallowed("Program.ToolRegistryInit", ex);
            }

            // Secret scanner：默认不后台扫
            var secretConfig = SecretScanConfig.GetDefault();
            secretConfig.EnableBackgroundScan = false;
            var secretScanner = new SecretScanner(secretConfig);

            // 组合根依赖包（审计 F4）：签名从 23 个位置参数收成一个对象
            var mainForm = new MainForm(new UiDependencies
            {
                ConnectionStore = connectionStore,
                TunnelManager = tunnelManager,
                TerminalFactory = terminalFactory,
                SftpFactory = sftpFactory,
                KeePassService = keepassService,
                RdpCredentialStore = rdpCredentials,
                AuditLogger = auditLogger,
                AiService = aiService,
                SecurityManager = securityManager,
                DangerousCommandDetector = dangerousCmdDetector,
                CommandGate = commandGate,
                FolderCredentialStore = folderCredStore,
                SessionStateStore = sessionStateStore,
                RdpFactory = rdpFactory,
                BookmarkStore = bookmarkStore,
                CommandHistoryStore = commandHistoryStore,
                QuickCommandStore = quickCommandStore,
                KeyBindingStore = keyBindingStore,
                HighlightStore = highlightStore,
                ReconnectWatchdog = reconnectWatchdog,
                MultiChannelManager = multiChannelManager,
                ToolRegistry = toolRegistry,
                SecretScanner = secretScanner,
                CommandTemplateStore = cmdTemplateStore,
                OtpStore = otpStore
            });

            // 主机密钥确认框的归属窗口（后台 SSH 线程上弹窗要回到 UI 线程）
            HostKeyPromptUi.Attach(mainForm);

            // finding-03：旧 SHA256 解锁升级为 PBKDF2 后立刻落盘
            securityManager.LockStateChanged += (s, e) =>
            {
                if (e != null && !e.IsLocked && securityManager.PasswordConfigUpgraded)
                {
                    SavePasswordConfig(securityManager.GetPasswordConfig(), passwordConfigPath);
                    securityManager.PasswordConfigUpgraded = false;
                }
            };

            mainForm.FormClosed += (s, e) =>
            {
                SavePasswordConfig(securityManager.GetPasswordConfig(), passwordConfigPath);
                DiagLog.Try("Program.FormClosed.SaveTools", () => toolRegistry.SaveAllConfigs());
                DiagLog.Try("Program.FormClosed.Watchdog", () => reconnectWatchdog.Dispose());
                DiagLog.Try("Program.FormClosed.SecretScanner", () => secretScanner.Dispose());
                DiagLog.Try("Program.FormClosed.CmdHistory", () => commandHistoryStore.Dispose());
            };

            Application.Run(mainForm);
        }

        private static void SavePasswordConfig(MasterPasswordConfig config, string path)
        {
            if (config != null) MasterPasswordStore.Save(Path.GetDirectoryName(path), config);
        }

        public static void PersistMasterPasswordConfig(ISecurityManager securityManager)
        {
            if (securityManager != null)
                MasterPasswordStore.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data"), securityManager.GetPasswordConfig());
        }

        /// <summary>
        /// 试运行加固：connections.json 中 host/username 写 gdh1: 混淆（固定密钥 XOR，可离线读）。
        /// 旧明文 / gdh2 仍兼容；密码本体只在 kdbx。
        /// </summary>
        private static void WireConnectionHostProtection(SecurityManager securityManager)
        {
            if (securityManager == null) return;
            ConnectionStoreJson.SetHostProtector(
                plain => ConnectionHostProtection.Protect(plain),
                stored => ConnectionHostProtection.Unprotect(stored, securityManager.GetMasterPassword()));
        }

        /// <summary>
        /// nyaterm 对比 B1：OTP 密钥落盘保护接线。设主密码时 gdo1: AES（未解锁时保持密文 → UI 锁定态）；
        /// 无主密码时明文（v1 兼容）。
        /// </summary>
        private static void WireOtpSecretProtection(SecurityManager securityManager)
        {
            if (securityManager == null) return;
            OtpStoreJson.SetSecretProtector(
                plain => ProtectOtpField(securityManager, plain),
                stored => UnprotectOtpField(securityManager, stored));
        }

        private static string ProtectOtpField(SecurityManager security, string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;
            if (plain.StartsWith("gdo1:", StringComparison.Ordinal)) return plain;
            var master = security != null ? security.GetMasterPassword() : null;
            if (string.IsNullOrEmpty(master)) return plain; // 未设主密码：明文（v1 兼容）
            try { return "gdo1:" + AesProtect(plain, master); } catch { return plain; }
        }

        private static string UnprotectOtpField(SecurityManager security, string stored)
        {
            if (string.IsNullOrEmpty(stored)) return stored;
            try
            {
                if (stored.StartsWith("gdo1:", StringComparison.Ordinal))
                {
                    var master = security != null ? security.GetMasterPassword() : null;
                    if (!string.IsNullOrEmpty(master))
                        return AesUnprotect(stored.Substring(5), master);
                    return stored; // 未解锁：保持密文 → 条目显示锁定态
                }
                return stored; // 明文兼容
            }
            catch { return stored; }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true,
            CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool SetDllDirectory(string lpPathName);

        private static string AesProtect(string plain, string master)
        {
            var salt = new byte[16];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                rng.GetBytes(salt);
            byte[] key;
            using (var derive = new System.Security.Cryptography.Rfc2898DeriveBytes(master, salt, 10000))
                key = derive.GetBytes(32);
            using (var aes = System.Security.Cryptography.Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = System.Security.Cryptography.CipherMode.CBC;
                aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
                aes.Key = key;
                aes.GenerateIV();
                using (var enc = aes.CreateEncryptor())
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(plain);
                    var cipher = enc.TransformFinalBlock(bytes, 0, bytes.Length);
                    var all = new byte[salt.Length + aes.IV.Length + cipher.Length];
                    Buffer.BlockCopy(salt, 0, all, 0, salt.Length);
                    Buffer.BlockCopy(aes.IV, 0, all, salt.Length, aes.IV.Length);
                    Buffer.BlockCopy(cipher, 0, all, salt.Length + aes.IV.Length, cipher.Length);
                    return Convert.ToBase64String(all);
                }
            }
        }

        private static string AesUnprotect(string payload, string master)
        {
            return ConnectionHostProtection.DecryptLegacy(payload, master);
        }

        /// <summary>全局外观，供新开终端读取。</summary>
        internal static Gdterm.UI.Forms.AppearanceSettings GlobalAppearance { get; set; }

        /// <summary>调试配置，供连接对话框等读取（即时生效，无需重启）。</summary>
        internal static Gdterm.UI.DebugConfig DebugConfig { get; set; }
    }

    /// <summary>
    /// 把全局异常钩子接到 IAuditLogger（audit 就绪后 Attach）。
    /// CrashLog 始终先落盘，审计是第二通道。
    /// </summary>
    internal static class GlobalExceptionBridge
    {
        private static IAuditLogger _audit;
        private static int _attached;

        public static void Attach(IAuditLogger audit)
        {
            _audit = audit;
            if (System.Threading.Interlocked.Exchange(ref _attached, 1) == 1)
                return;

            Application.ThreadException += (s, e) =>
            {
                try
                {
                    _audit?.LogSecurityEvent(
                        SecurityEvent.UnhandledUiException,
                        e.Exception != null ? e.Exception.ToString() : "unknown");
                }
                catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    var ex = e.ExceptionObject as Exception;
                    _audit?.LogSecurityEvent(
                        SecurityEvent.UnhandledDomainException,
                        ex != null ? ex.ToString() : (e.ExceptionObject != null ? e.ExceptionObject.ToString() : "unknown"));
                }
                catch { }
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                try
                {
                    _audit?.LogSecurityEvent(
                        SecurityEvent.UnobservedTaskException,
                        e.Exception != null ? e.Exception.ToString() : "unknown");
                }
                catch { }
            };
        }
    }

}
