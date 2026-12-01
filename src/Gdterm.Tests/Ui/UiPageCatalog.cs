using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace Gdterm.Tests.Ui
{
    /// <summary>面板/对话框空态层的期望（与 UiSmokeRunner 的口径一致，这里只是把它搬到公共处）。</summary>
    internal enum PanelEmptyExpect
    {
        /// <summary>不判（面板没有空态层，或数据源不可控）。</summary>
        Ignore,
        /// <summary>空数据源：层必须在树上且可见。</summary>
        Visible,
        /// <summary>有数据源：层必须在树上且隐藏。</summary>
        Hidden
    }

    /// <summary>
    /// 一页 UI 的构造配方。<see cref="Shape"/> 是"这页覆盖了什么控件形态"的人工标注，
    /// 矩阵用它来保证控件形态不是同一种重复 38 遍（表格/多行输入/搜索/树/皮肤 各自至少有页）。
    /// </summary>
    internal sealed class UiPage
    {
        public string Name;
        public string Group;            // "panel" / "dialog"
        public string Shape;            // 形态标签（表格/多行输入/搜索/树/按钮条/纯展示）
        public PanelEmptyExpect Empty;
        /// <summary>构造一页。tmp 是本次专用的临时目录（自动清理），返回的 IDisposable 会被一起释放。</summary>
        public Func<UiTempScope, Control> Create;
    }

    /// <summary>
    /// 一次性临时目录 + 附带 IDisposable 收集器。
    ///
    /// 为什么要这个：面板构造依赖各式 store/manager/scanner，以前每个用例自己
    /// new + finally Dispose + 删 tmp，三份代码（UiSmokeRunner 侧栏、矩阵、状态轴）各写一遍，
    /// 漏一个就是 data/ 被污染或句柄泄漏。收起成一句 using 后，加一页只需要写构造。
    /// </summary>
    internal sealed class UiTempScope : IDisposable
    {
        private readonly List<IDisposable> _owned = new List<IDisposable>();

        public UiTempScope(string tag)
        {
            Dir = Path.Combine(Path.GetTempPath(), "gdterm-" + tag + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
        }

        public string Dir { get; private set; }

        /// <summary>登记一个随作用域释放的对象（原样返回，方便链式 new）。</summary>
        public T Track<T>(T disposable) where T : class
        {
            var d = disposable as IDisposable;
            if (d != null) _owned.Add(d);
            return disposable;
        }

        public string Path_(string name) { return System.IO.Path.Combine(Dir, name); }

        public void Dispose()
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                try { _owned[i].Dispose(); } catch (Exception) { }
            }
            _owned.Clear();
            try { Directory.Delete(Dir, true); } catch (Exception) { }
        }
    }

    /// <summary>
    /// **一页 UI 只能在这里登记一次**——侧栏冒烟、L2 矩阵、失败态冒烟都从这里取。
    ///
    /// 存在理由（2026-11 审计）：同一批面板曾经有三份构造代码（UiSmokeRunner.SidePanels、
    /// UiMatrixSmoke.Targets、DialogsSmoke），加一个面板要改三处；漏改一处就出现
    /// "矩阵里跑的分明是旧几何"这种假绿。目录化之后新增页面 = 加一条 <see cref="UiPage"/>。
    ///
    /// 不在这里登记的页面（附原因，便于将来补）：
    ///   - sftp-dual-pane：由可控 SFTP 替身覆盖双栏、连接状态和按钮。
    ///   - terminal：需要真实 PTY/渲染循环，属于 E2E（docs/UI-UX-VERIFICATION.md §5）；
    /// </summary>
    internal static class UiPageCatalog
    {
        /// <summary>侧栏面板（宿主 360×480 侧栏几何）。</summary>
        public static List<UiPage> Panels()
        {
            Gdterm.UI.Tools.ToolPanelHelper.DpiFactor = Gdterm.UI.Services.DpiScale.Factor;
            var list = new List<UiPage>();
            Add(list, "command-history", "表格/空态", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.CommandHistoryPanel(
                    t.Track(new Gdterm.Logging.CommandHistoryStore(t.Path_("cmdhist")))));
            Add(list, "port-forward", "表格/空态", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.PortForwardPanel(t.Track(new Gdterm.Tunnel.PortForwardManager())));
            Add(list, "port-forward-statuses", "运行/启动/失败状态", PanelEmptyExpect.Hidden, PortForwardUiSmoke.Statuses);
            Add(list, "port-forward-populated", "表格/规则与连接", PanelEmptyExpect.Hidden, PortForwardUiSmoke.Populated);
            Add(list, "secret-scan", "进度/多按钮", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.SecretScanPanel(
                    t.Track(new Gdterm.Security.SecretScanner(Gdterm.Security.SecretScanConfig.GetDefault())), null));
            Add(list, "key-binding", "多列表格", PanelEmptyExpect.Hidden,
                t => new Gdterm.UI.Controls.KeyBindingPanel(
                    t.Track(new Gdterm.Connections.TerminalKeyBindingStore(t.Path_("keybind.json")))));
            Add(list, "toolbox", "按钮网格/空态", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.ToolboxPanel(t.Track(new Gdterm.Tools.ToolRegistry())));
            Add(list, "logon-script", "多行输入", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.LogonScriptPanel(
                    t.Track(new Gdterm.Connections.LogonScriptStore(t.Path_("logon.json")))));
            Add(list, "macro", "表格+按钮排", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.MacroPanel(t.Path_("macros"), null));
            Add(list, "bookmarks", "表格/空态", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.SessionBookmarksPanel(
                    t.Track(new Gdterm.Connections.BookmarkStoreJson(t.Path_("bookmarks"))),
                    t.Track(new Gdterm.Connections.ConnectionStoreJson(t.Path_("conns.json")))));
            Add(list, "command-template", "表格/空态", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.CommandTemplatePanel(
                    t.Track(new Gdterm.Connections.CommandTemplateStore(t.Path_("tpl.json"))), null));
            Add(list, "highlight-rule", "表格", PanelEmptyExpect.Hidden,
                t => new Gdterm.UI.Controls.HighlightRulePanel(
                    t.Track(new Gdterm.Connections.HighlightStore(t.Path_("highlight.json")))));
            Add(list, "transfer-center", "表格/空态", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.TransferCenterPanel());
            // 每页独立设置并恢复进程缓冲，不能依赖前置单测或上一矩阵格留下的数据。
            Add(list, "notification-center", "列表/有数据", PanelEmptyExpect.Hidden,
                t => NotificationPanel(t, false));
            Add(list, "notification-center-empty", "列表/空态", PanelEmptyExpect.Visible,
                t => NotificationPanel(t, true));
            Add(list, "multi-channel", "多行输入/表格", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.MultiChannelPanel(t.Track(new Gdterm.Terminal.MultiChannelManager())));
            Add(list, "batch-command", "多行输入", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.BatchCommandPanel());
            Add(list, "multi-channel-populated", "广播会话与就绪状态", PanelEmptyExpect.Hidden, MultiSessionUiSmoke.Broadcast);
            Add(list, "batch-command-populated", "批量SSH会话", PanelEmptyExpect.Hidden, MultiSessionUiSmoke.Batch);
            Add(list, "batch-command-results", "逐主机结果与失败原因", PanelEmptyExpect.Ignore, MultiSessionUiSmoke.BatchResults);
            Add(list, "multi-channel-results", "逐主机发送结果", PanelEmptyExpect.Ignore, MultiSessionUiSmoke.BroadcastResults);
            Add(list, "health-monitor", "纯展示", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.HealthMonitorPanel());
            Add(list, "snippet-search", "搜索框+结果列表/覆盖式", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.SnippetSearchPanel(
                    new List<Gdterm.Core.Models.QuickCommand>()));

            // ===== 2026-11 补齐：此前"渲染成空白页也没人发现"的 6 页 =====
            Add(list, "remote-monitor", "纯展示/度量条", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.RemoteMonitorPanel(null));
            Add(list, "bottom-bar", "状态条/图标按钮", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.BottomBarPanel());
            Add(list, "lock-overlay", "覆盖层", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.LockOverlayControl(t.Track(new Gdterm.Security.SecurityManager())));
            Add(list, "welcome", "欢迎页/空态", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.WelcomePanel(
                    t.Track(new Gdterm.Connections.ConnectionStoreJson(t.Path_("conns.json"))),
                    t.Track(new Gdterm.Connections.BookmarkStoreJson(t.Path_("bookmarks")))));
            // 空库（tmp 空 conns.json）→ 树上必须挂可见的空态引导层（C1/R09）
            Add(list, "connection-tree", "树", PanelEmptyExpect.Visible,
                t => new Gdterm.UI.Controls.ConnectionTreeControl(
                    t.Track(new Gdterm.Connections.ConnectionStoreJson(t.Path_("conns.json"))),
                    new FakeKeePassService(empty: true)));
            Add(list, "welcome-populated", "有数据的连接行按钮", PanelEmptyExpect.Ignore, t =>
            {
                var store = t.Track(new Gdterm.Connections.ConnectionStoreJson(t.Path_("connections.json")));
                var bookmarks = t.Track(new Gdterm.Connections.BookmarkStoreJson(t.Path_("bookmarks")));
                bookmarks.AddRecentConnection(new Gdterm.Core.Models.RecentConnection {
                    ConnectionId = "layout", Host = "production-database.example.internal", Protocol = "SSH",
                    ConnectedAt = DateTime.Now, Success = true });
                bookmarks.Add(new Gdterm.Core.Models.SessionBookmark { Name = "Production database long title",
                    ConnectionId = "layout", IsFavorite = true });
                return new Gdterm.UI.Controls.WelcomePanel(store, bookmarks);
            });
            Add(list, "bottom-bar-tmux", "终端快捷键/更多菜单", PanelEmptyExpect.Ignore, t =>
            {
                var bar = new Gdterm.UI.Controls.BottomBarPanel();
                bar.SelectGroupExternal("__tmux__");
                return bar;
            });
            Add(list, "sftp-dual-pane", "SFTP 双栏/文件操作", PanelEmptyExpect.Ignore, t => SftpUiSmoke.Scene());
            Add(list, "sftp-disconnected", "SFTP 断线/重连", PanelEmptyExpect.Ignore, t => SftpUiSmoke.Scene(true));
            Add(list, "file-pane", "文件操作按钮", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.FilePaneControl(new Gdterm.UI.Controls.LocalFilePaneProvider()));
            Add(list, "ai-chat", "发送/清空", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.AiChatPanel(t.Track(new Gdterm.AI.AiAssistantService(
                    new Gdterm.AI.Models.AiConfiguration())), null));
            Add(list, "ai-chat-commands", "动态命令按钮", PanelEmptyExpect.Ignore, t =>
            {
                var panel = new Gdterm.UI.Controls.AiChatPanel(t.Track(new Gdterm.AI.AiAssistantService(
                    new Gdterm.AI.Models.AiConfiguration())), null);
                panel.GetType().GetMethod("OnSendDone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(panel, new object[] { new Gdterm.AI.Models.AiResponse { IsSuccess = true,
                        SuggestedCommands = new List<string> { "printf 'long command with arguments and readable labels'", "pwd" } } });
                return panel;
            });
            Add(list, "tool-network", "原生工具按钮", PanelEmptyExpect.Ignore,
                t => Gdterm.UI.Tools.ToolPanelFactory.Create(t.Track(new Gdterm.Tools.Modules.NetworkDiagnosticsTool())));
            Add(list, "tool-action", "原生工具执行按钮", PanelEmptyExpect.Ignore,
                t => Gdterm.UI.Tools.ToolPanelHelper.CreateActionPanel("Button layout", "Offline layout fixture", null, null));
            Add(list, "terminal-search", "搜索条", PanelEmptyExpect.Ignore,
                t => new Gdterm.UI.Controls.TerminalSearchBar());
            return list;
        }

        private static Control NotificationPanel(UiTempScope scope, bool empty)
        {
            scope.Track(new NotificationBufferScope(empty));
            return new Gdterm.UI.Controls.NotificationCenterPanel();
        }

        /// <summary>测试侧隔离静态缓冲；不为截图向产品暴露清空或替换接口。</summary>
        private sealed class NotificationBufferScope : IDisposable
        {
            private readonly object _sync;
            private readonly List<string> _buffer;
            private readonly string[] _previous;

            public NotificationBufferScope(bool empty)
            {
                var type = typeof(Gdterm.UI.Controls.NotificationCenterPanel);
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                _sync = type.GetField("Sync", flags).GetValue(null);
                _buffer = (List<string>)type.GetField("Buffer", flags).GetValue(null);
                lock (_sync)
                {
                    _previous = _buffer.ToArray();
                    _buffer.Clear();
                    if (!empty)
                    {
                        _buffer.Add("02:25:12 [WARNING] probe-toast-0c9f9ea9");
                        _buffer.Add("02:25:12 [PROBE] probe-direct-4ab70fba");
                    }
                }
            }

            public void Dispose()
            {
                lock (_sync)
                {
                    _buffer.Clear();
                    _buffer.AddRange(_previous);
                }
            }
        }

        /// <summary>
        /// 对话框（独立窗体）。矩阵里跑它们是为了把"对话框在高 DPI/大字号下"也纳入证据——
        /// 此前 26 个对话框只在 96dpi/9pt 下验过一次。
        /// 带后置步骤的页面（session-recordings / log-viewer / import-preview / hostkey /
        /// connection-{ssh,rdp,serial}）留在 DialogsSmoke 里跑，它们的断言是真行为断言，不是几何。
        /// </summary>
        public static List<UiPage> Dialogs()
        {
            var list = new List<UiPage>();
            AddDialog(list, "port-forward-local", "本地转发表单", t => PortForwardUiSmoke.Editor(Gdterm.Core.Models.PortForwardType.Local));
            AddDialog(list, "port-forward-remote", "远程转发表单", t => PortForwardUiSmoke.Editor(Gdterm.Core.Models.PortForwardType.Remote));
            AddDialog(list, "port-forward-socks", "SOCKS5 表单", t => PortForwardUiSmoke.Editor(Gdterm.Core.Models.PortForwardType.Dynamic));
            AddDialog(list, "ai-settings", "表单",
                t => new Gdterm.UI.Forms.AiSettingsForm(
                    t.Track(new Gdterm.AI.AiModelStore(t.Path_("ai.json")))));
            AddDialog(list, "appearance-settings", "表单/配色",
                t => new Gdterm.UI.Forms.AppearanceSettingsForm(t.Dir));
            AddDialog(list, "change-masterpwd", "表单",
                t => new Gdterm.UI.Forms.ChangeMasterPasswordForm(t.Track(new Gdterm.Security.SecurityManager())));
            AddDialog(list, "dangerous-cmd", "表格/多行输入",
                t => new Gdterm.UI.Forms.DangerousCommandConfigForm(
                    t.Track(new Gdterm.Security.DangerousCommandDetector(t.Path_("dangerous.json")))));
            AddDialog(list, "keepass-picker", "表格",
                t => new Gdterm.UI.Forms.KeePassEntryPicker(new FakeKeePassService()));
            AddDialog(list, "keepass-unlock", "表单",
                t => new Gdterm.UI.Forms.KeePassUnlockForm(new FakeKeePassService()));
            AddDialog(list, "keepass-entry", "凭据表单/密码输入",
                t => new Gdterm.UI.Forms.KeePassEntryEditForm());
            AddDialog(list, "credential-ssh-key", "凭据表单/私钥输入",
                t => { var f = new Gdterm.UI.Forms.KeePassEntryEditForm(); f.SelectPrivateKeyAuthentication(); return f; });
            AddDialog(list, "keepass-manager", "表格/搜索",
                t => new Gdterm.UI.Forms.KeePassManagerForm(new FakeKeePassService()));
            AddDialog(list, "otp-manager", "表格",
                t => new Gdterm.UI.Forms.OtpManagerForm(
                    t.Track(new Gdterm.Security.Otp.OtpStoreJson(t.Path_("otp.json")))));
            AddDialog(list, "add-otp", "表单",
                t => new Gdterm.UI.Forms.AddOtpForm());
            AddDialog(list, "pwd-generator", "表单/滑块",
                t => new Gdterm.UI.Forms.PasswordGeneratorForm());
            AddDialog(list, "quickcmd-editor", "表单/多行输入",
                t => new Gdterm.UI.Forms.QuickCommandEditorForm());
            AddDialog(list, "sshkey-manager", "表格",
                t => new Gdterm.UI.Forms.SshKeyManagerForm(new FakeKeePassService()));
            AddDialog(list, "transfer-progress", "进度条",
                t => new Gdterm.UI.Controls.TransferProgressDialog("matrix"));
            AddDialog(list, "trash", "表格/空态",
                t => new Gdterm.UI.Forms.TrashForm());
            AddDialog(list, "sftp-permission", "复选组",
                t => new Gdterm.UI.Forms.SftpPermissionForm("report.csv", "rw-r--r--", 644));
            AddDialog(list, "setup-wizard", "向导/步骤条",
                t => new Gdterm.UI.Forms.SetupWizardForm(t.Track(new Gdterm.Security.SecurityManager())));
            AddDialog(list, "setup-password", "向导/密码输入", t =>
            {
                var form = new Gdterm.UI.Forms.SetupWizardForm(t.Track(new Gdterm.Security.SecurityManager()));
                form.GetType().GetMethod("ShowStep", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(form, new object[] { 1 });
                return form;
            });
            AddDialog(list, "jump-hop", "跳板表单/凭据按钮", t => new Gdterm.UI.Forms.JumpHopEditForm(new FakeKeePassService(empty: true)));
            AddDialog(list, "jump-chain", "跳板列表/按钮条", t => JumpChainSmoke.Scene());
            AddDialog(list, "jump-chain-empty", "启用跳板/空列表", t => JumpChainSmoke.Scene(empty: true));
            AddDialog(list, "jump-chain-rdp", "RDP跳板列表", t => JumpChainSmoke.Scene(protocol: Gdterm.Core.Enums.ProtocolType.RDP));
            AddDialog(list, "jump-picker-empty", "凭据选择空态", t => new Gdterm.UI.Forms.KeePassEntryPicker(new FakeKeePassService(empty: true), selectionOnly: true));
            AddDialog(list, "connection-login", "连接表单/密码输入",
                t => new Gdterm.UI.Forms.ConnectionDialog(
                    new Gdterm.Core.Models.ConnectionConfig { Protocol = Gdterm.Core.Enums.ProtocolType.SSH },
                    new FakeKeePassService()));
            AddDialog(list, "dangerous-confirm", "命令确认按钮",
                t => new Gdterm.UI.Controls.DangerousCommandDialog(new Gdterm.Security.GateDecision { Text = "layout fixture" }));
            AddDialog(list, "terminal-paste", "粘贴确认",
                t => new Gdterm.UI.Forms.TerminalPasteDialog("echo button-layout"));
            AddDialog(list, "terminal-paste-progress", "发送取消",
                t => new Gdterm.UI.Forms.TerminalPasteProgressDialog(10, () => { }));
            AddDialog(list, "dangerous-rule-editor", "规则编辑页脚",
                t => new Gdterm.UI.Forms.DangerousCommandRuleEditForm());
            AddDialog(list, "text-input", "输入页脚",
                t => new Gdterm.UI.Forms.TextInputForm("Input", "Value"));
            AddDialog(list, "text-prompt", "输入页脚",
                t => new Gdterm.UI.Controls.TextPromptDialog("Input", "Value", ""));
            AddDialog(list, "portable-download", "免安装下载路径表单",
                t => (Form)typeof(Gdterm.UI.Controls.TerminalControl)
                    .GetMethod("CreatePortableDownloadDialog", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                    .Invoke(null, null));
            AddDialog(list, "log-viewer", "日志工具栏",
                t => new Gdterm.UI.Forms.LogViewerForm(t.Path_("logs")));
            AddDialog(list, "session-recordings", "回放工具栏",
                t => new Gdterm.UI.Forms.SessionRecordingsForm(t.Path_("recordings")));
            AddDialog(list, "session-upload", "当前会话上传文件目录",
                t => new Gdterm.UI.Controls.SessionTransferDialog(Gdterm.Terminal.Transfer.SessionTransferOperation.Upload));
            AddDialog(list, "session-download", "当前会话下载续传",
                t => new Gdterm.UI.Controls.SessionTransferDialog(Gdterm.Terminal.Transfer.SessionTransferOperation.Download));
            AddDialog(list, "session-command", "当前会话命令输出保存",
                t => new Gdterm.UI.Controls.SessionTransferDialog(Gdterm.Terminal.Transfer.SessionTransferOperation.Command));
            return list;
        }

        private static void Add(List<UiPage> list, string name, string shape, PanelEmptyExpect empty,
            Func<UiTempScope, Control> create)
        {
            list.Add(new UiPage { Name = name, Group = "panel", Shape = shape, Empty = empty, Create = create });
        }

        private static void AddDialog(List<UiPage> list, string name, string shape,
            Func<UiTempScope, Form> create)
        {
            // 表单页在矩阵里也要过可见性下限，空态层统一不判（对话框的空态由 DialogsSmoke 负责）
            list.Add(new UiPage
            {
                Name = name,
                Group = "dialog",
                Shape = shape,
                Empty = PanelEmptyExpect.Ignore,
                Create = t => create(t)
            });
        }
    }
}
