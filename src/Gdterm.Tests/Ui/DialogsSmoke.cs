using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Gdterm.AI;
using Gdterm.Connections;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;
using Gdterm.Security;
using Gdterm.Security.Otp;
using Gdterm.Terminal.Transfer;
using Gdterm.UI.Controls;
using Gdterm.UI.Forms;
using Gdterm.UI.Services;

namespace Gdterm.Tests.Ui
{
    /// <summary>
    /// 独立对话框冒烟：全部独立窗体逐个 Show + dump 盒模型 + 基础断言（控件数/ClientSize 非零）。
    /// 全依赖 tmp 隔离，不连主机不碰真实 data/。每个窗体独立 try/catch，一个炸不影响其余。
    /// </summary>
    public static class DialogsSmoke
    {
        private static int _oneFails;

        public static void Run(string outDir, Action<string> log, Action<bool, string> check)
        {
            _oneFails = 0;
            string tmp = Path.Combine(Path.GetTempPath(), "gdterm-dlg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            var keepass = new FakeKeePassService();
            var security = new SecurityManager();
            var detector = new DangerousCommandDetector(Path.Combine(tmp, "dangerous.json"));

            Show("ai-settings", () => (Form)new AiSettingsForm(new AiModelStore(Path.Combine(tmp, "ai.json"))), outDir, log, check);
            Show("appearance-settings", () => (Form)new AppearanceSettingsForm(tmp), outDir, log, check);
            Show("change-masterpwd", () => (Form)new ChangeMasterPasswordForm(security), outDir, log, check, f => {
                foreach (string name in new[] { "_oldBox", "_newBox", "_confirmBox" })
                {
                    var input = GetField<AntdUI.Input>(f, name);
                    check(input.Parent != null && input.Visible && input.Parent.ClientRectangle.Contains(input.Bounds), "master-password-input-mounted-" + name);
                    check(input.UseSystemPasswordChar, "master-password-input-masked-" + name);
                }
            });
            CheckMasterPasswordWorkflow(check);
            CheckOtpWorkflow(tmp, check);
            ShowConnectionVariants(keepass, outDir, log, check);
            Show("dangerous-cmd", () => (Form)new DangerousCommandConfigForm(detector), outDir, log, check);
            Show("keepass-picker", () => (Form)new KeePassEntryPicker(keepass), outDir, log, check);
            Show("keepass-unlock", () => (Form)new KeePassUnlockForm(keepass), outDir, log, check);
            Show("otp-manager", () => (Form)new OtpManagerForm(new OtpStoreJson(Path.Combine(tmp, "otp-entries.json"))), outDir, log, check);
            Show("add-otp", () => (Form)new AddOtpForm(), outDir, log, check);
            Show("pwd-generator", () => (Form)new PasswordGeneratorForm(), outDir, log, check);
            Show("quickcmd-editor", () => (Form)new QuickCommandEditorForm(), outDir, log, check);
            Show("setup-wizard", () => (Form)new SetupWizardForm(security), outDir, log, check, f => {
                var next = GetField<AntdUI.Button>(f, "_nextButton");
                var cancel = GetField<AntdUI.Button>(f, "_cancelButton");
                check(next.Top == cancel.Top && next.Height == cancel.Height, "wizard-actions-aligned");
                check(next.Padding == cancel.Padding && next.Margin == cancel.Margin, "wizard-actions-spacing");
            });
            Show("setup-password", () => {
                var f = new SetupWizardForm(security);
                f.GetType().GetMethod("ShowStep", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(f, new object[] { 1 });
                return f;
            }, outDir, log, check);
            Show("keepass-entry", () => new KeePassEntryEditForm(), outDir, log, check, f => {
                var pwd = GetField<AntdUI.Input>(f, "_passwordBox");
                var user = GetField<AntdUI.Input>(f, "_usernameBox");
                check(pwd.Visible && pwd.Height >= FormFontPolicy.FieldHeight(f), "credential-password-visible-height");
                check(pwd.Width >= user.Width / 2 && pwd.Parent.ClientRectangle.Contains(pwd.Bounds), "credential-password-usable-width");
                check(pwd.UseSystemPasswordChar, "credential-password-masked");
                var editor = (KeePassEntryEditForm)f;
                var seed = new Gdterm.KeePass.Models.KeePassEntry { Title = "smoke", Hostname = "example.test", Port = 2222,
                    Protocol = "SSH", Username = "tester", Password = "dummy-test-password", AutoTypeSequence = "{USERNAME}" };
                editor.LoadFrom(seed);
                var result = editor.CreateEntry();
                check(result.Password == seed.Password && result.Hostname == seed.Hostname && result.Port == 2222
                    && result.Protocol == "SSH" && result.AutoTypeSequence == seed.AutoTypeSequence, "credential-editor-roundtrip");
                pwd.Text = string.Empty;
            });
            CheckConnectionPersistence(log, check);
            Show("credential-ssh-key", () => {
                var editor = new KeePassEntryEditForm();
                editor.SelectPrivateKeyAuthentication();
                return editor;
            }, outDir, log, check, f => {
                check(GetField<AntdUI.Input>(f, "_keyPathBox").Visible && GetField<AntdUI.Input>(f, "_keyPassphraseBox").Visible
                    && GetField<AntdUI.Input>(f, "_keyPassphraseBox").UseSystemPasswordChar && !GetField<AntdUI.Input>(f, "_passwordBox").Visible,
                    "credential-editor-key-fields-visible");
            });
            CheckPrivateKeyConnection(tmp, check);
            JumpChainSmoke.Run(tmp, check);
            JumpRoutingSmoke.Run(check);
            SftpUiSmoke.Run(tmp, outDir, check);
            PortForwardUiSmoke.Run(tmp, outDir, check);
            MultiSessionUiSmoke.Run(tmp, outDir, check);
            Show("jump-hop", () => new JumpHopEditForm(new FakeKeePassService(empty: true)), outDir, log, check);
            Show("jump-chain", () => JumpChainSmoke.Scene(), outDir, log, check);
            Show("jump-chain-empty", () => JumpChainSmoke.Scene(empty: true), outDir, log, check);
            Show("jump-chain-rdp", () => JumpChainSmoke.Scene(protocol: ProtocolType.RDP), outDir, log, check);
            Show("jump-picker-empty", () => new KeePassEntryPicker(new FakeKeePassService(empty: true), selectionOnly: true), outDir, log, check);
            Show("sshkey-manager", () => (Form)new SshKeyManagerForm(keepass), outDir, log, check);
            Show("transfer-progress", () => (Form)new TransferProgressDialog("smoke"), outDir, log, check);
            CheckSessionTransferDialogs(outDir, log, check);
            // 回收站：先灌 2 条锁三列/按钮启用态，再开空态外的有数据态
            TrashStore.Default.Add("smoke", "烟测", "烟测条目一", new object());
            TrashStore.Default.Add("smoke", "烟测", "烟测条目二", new object());
            Show("trash", () => (Form)new TrashForm(), outDir, log, check);
            // 连接导入预览：裁决入口不渲染过就没人知道「导入前能不能看清、确定键是否置灰」
            Show("import-preview", () => (Form)new ImportPreviewForm(
                new List<ConnectionConfig>
                {
                    new ConnectionConfig { Name = "prod-web-01", Protocol = ProtocolType.SSH, Host = "10.0.0.11", Port = 22 },
                    new ConnectionConfig { Name = "db-replica", Protocol = ProtocolType.SSH, Host = "10.0.0.12", Port = 22 }
                },
                new List<ConnectionConfig>
                {
                    new ConnectionConfig { Name = "已存在的主机", Protocol = ProtocolType.SSH, Host = "10.0.0.9", Port = 22 }
                }), outDir, log, check);

            // 主机密钥确认（2026-11 主机密钥校验的唯一安全决策出口）：
            // 首次信任 + 密钥变更两种危险态各 dump 一次——指纹看不见/按钮点不到的盒子问题
            // 在这里会直接变成"用户闭眼点信任"，比排版难看严重得多。
            Show("hostkey-unknown", () => (Form)new HostKeyDialog(new Gdterm.Core.Security.HostKeyPromptInfo
            {
                Host = "10.0.0.11",
                Port = 22,
                KeyType = "ssh-ed25519",
                KeyBits = 256,
                Sha256Fingerprint = "SHA256:smokeUnknownFingerprintValueForLayoutOnly",
                Md5Fingerprint = "aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99",
                Situation = Gdterm.Core.Security.HostKeySituation.Unknown
            }), outDir, log, check);
            Show("hostkey-changed", () => (Form)new HostKeyDialog(new Gdterm.Core.Security.HostKeyPromptInfo
            {
                Host = "10.0.0.11",
                Port = 2222,
                KeyType = "ssh-ed25519",
                KeyBits = 256,
                Sha256Fingerprint = "SHA256:smokeNewFingerprintValueForLayoutOnly",
                Md5Fingerprint = "11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff:00",
                Situation = Gdterm.Core.Security.HostKeySituation.Changed,
                PreviousSha256Fingerprint = "SHA256:smokeOldFingerprintValueForLayoutOnly"
            }), outDir, log, check);

            // 日志查看器（P1-3）：用 tmp 目录灌一份真实日志 + 一份二进制，
            // 锁住"文件列表有行、十六进制视图不是空白、查找/关闭按钮在"。
            string logDir = Path.Combine(tmp, "logs");
            Directory.CreateDirectory(Path.Combine(logDir, "terminal"));
            File.WriteAllText(Path.Combine(logDir, "terminal", "smoke_host_20260101_000000.log"),
                "# gdterm terminal log\r\n# Host: smoke\r\n[2026-01-01 00:00:00.000] $ ls -la\r\n[2026-01-01 00:00:00.100] total 0\r\n");
            File.WriteAllBytes(Path.Combine(logDir, "crash-smoke.bin"),
                new byte[] { 0x47, 0x44, 0x00, 0x0a, 0xff, 0x7f, 0x41, 0x42, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49, 0x4a, 0x4b });
            Show("log-viewer", () => (Form)new LogViewerForm(logDir), outDir, log, check);

            string terminalLogs = Path.Combine(tmp, "data", "logs", "terminal");
            Directory.CreateDirectory(terminalLogs);
            string currentLog = Path.Combine(terminalLogs, "current-terminal.log");
            File.WriteAllText(currentLog, "shared terminal output\n");
            using (var viewer = new LogViewerForm(logDir, terminalLogs))
            {
                viewer.Show(); Application.DoEvents();
                var rows = GetField<ListView>(viewer, "_list");
                bool currentFound = false, legacyFound = false;
                foreach (ListViewItem row in rows.Items)
                {
                    if ((row.Tag as string) == currentLog) currentFound = true;
                    if ((row.Tag as string) == Path.Combine(logDir, "terminal", "smoke_host_20260101_000000.log")) legacyFound = true;
                }
                check(currentFound && legacyFound, "log-viewer-includes-current-and-legacy-terminal-roots");
                viewer.Close();
            }

            // 会话录制中心（P1-2）：灌一段真录制再开，锁"列表有行 + 回放引擎真的把字节画出来了"。
            // 只断言"窗开了"是骗自己——回放链（读文件→建渲染器→喂帧）断了照样是空白舞台。
            string recDir = Path.Combine(tmp, "recordings");
            Directory.CreateDirectory(recDir);
            string recPath = Path.Combine(recDir, "smoke_prod_20260101_000000.gtr");
            using (var w = new Gdterm.Core.Recording.SessionRecordingWriter(recPath,
                new Gdterm.Core.Recording.SessionRecordingHeader
                {
                    Columns = 80,
                    Rows = 24,
                    Host = "10.0.0.11",
                    ConnectionName = "smoke",
                    StartedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                }))
            {
                w.Append(Gdterm.Core.Recording.SessionFrameKind.Output,
                    System.Text.Encoding.UTF8.GetBytes("$ echo smoke-replay\r\n"));
                w.Append(Gdterm.Core.Recording.SessionFrameKind.Input,
                    System.Text.Encoding.UTF8.GetBytes("echo smoke-replay\r"));
                w.Append(Gdterm.Core.Recording.SessionFrameKind.Output,
                    System.Text.Encoding.UTF8.GetBytes("smoke-replay\r\n$ "));
            }
            Show("session-recordings", () => (Form)new SessionRecordingsForm(recDir), outDir, log, check, f =>
            {
                var t = f.GetType();
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var list = t.GetField("_list", flags).GetValue(f) as ListView;
                check(list != null && list.Items.Count == 1, "session-recordings-list-one=" +
                    (list == null ? "nulllist" : list.Items.Count.ToString()) + " (==1)");
                if (list != null && list.Items.Count > 0) list.SelectedIndices.Add(0);
                Application.DoEvents();
                Thread.Sleep(200);
                Application.DoEvents();
                t.GetMethod("StartPlayback", flags).Invoke(f, new object[] { true });
                Thread.Sleep(900);
                Application.DoEvents();
                var renderer = t.GetField("_renderer", flags).GetValue(f);
                check(renderer != null, "session-recordings-renderer");
                string screen = string.Empty;
                if (renderer != null)
                {
                    var lines = (string[])renderer.GetType().GetMethod("GetRecentLines").Invoke(renderer, new object[] { 24 });
                    screen = string.Join("\n", lines);
                }
                check(screen.Contains("smoke-replay"),
                    "session-recordings-replayed-text (回放的内容必须真出现在网格里)");
            });

            // SFTP 权限编辑：此前是唯一没有 dump 的窗体（registry 里自己都写着"建议补 Show 用例"）。
            // 3×3 复选 + octal 双向联动靠反射量不到，至少把盒模型和"确定/取消绑定"锁住。
            Show("sftp-permission", () => (Form)new SftpPermissionForm("report.csv", "rw-r--r--", 644), outDir, log, check);

            check(_oneFails == 0, "dialogs-one-fail=" + _oneFails + " (==0)");
            try { Directory.Delete(tmp, true); } catch { }
            try { detector.Dispose(); } catch { }
            try { security.Dispose(); } catch { }
        }

        private static T GetField<T>(object instance, string name) where T : class
        {
            return instance.GetType().GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(instance) as T;
        }

        private static void CheckConnectionPersistence(Action<string> log, Action<bool, string> check)
        {
            foreach (bool fail in new[] { false, true })
            {
                var vault = new FakeKeePassService { FailCreate = fail };
                using (var f = new ConnectionDialog((ConnectionConfig)null, vault))
                {
                    f.Show(); Application.DoEvents();
                    GetField<AntdUI.Select>(f, "_protocolCombo").SelectedValue = "SSH";
                    GetField<AntdUI.Input>(f, "_hostBox").Text = "example.test";
                    GetField<AntdUI.Input>(f, "_usernameBox").Text = "tester";
                    var pwd = GetField<AntdUI.Input>(f, "_loginPassword");
                    check(pwd.Visible && pwd.UseSystemPasswordChar && pwd.Width > 100, "ssh-login-password-discoverable");
                    pwd.Text = "dummy-test-password";
                    (f.AcceptButton as AntdUI.Button).PerformClick(); Application.DoEvents();
                    if (fail)
                    {
                        check(f.Result == null && !f.IsDisposed && f.DialogResult != DialogResult.OK, "vault-failure-keeps-dialog-open");
                        check(GetField<AntdUI.Label>(f, "_errorLabel").Visible, "vault-failure-visible");
                    }
                    else
                    {
                        check(f.Result != null && f.Result.Host == "example.test" && f.Result.Username == "tester" && f.Result.Protocol == ProtocolType.SSH, "connection-create-result");
                        check(vault.CreatedEntry != null && vault.CreatedEntry.Password == "dummy-test-password"
                            && f.Result != null && f.Result.CredentialRefId == vault.CreatedEntry.Id, "connection-password-vault-binding");
                    }
                }
            }
            var existing = new ConnectionConfig { Id = "existing", Host = "old.test", Protocol = ProtocolType.SSH,
                Port = 22, CredentialRefId = "shared-credential" };
            var service = new FakeKeePassService();
            using (var f = new ConnectionDialog(existing, service))
            {
                f.Show(); Application.DoEvents();
                check(!GetField<AntdUI.Input>(f, "_loginPassword").Enabled, "bound-password-not-overwritten");
                GetField<AntdUI.Input>(f, "_hostBox").Text = "new.test";
                (f.AcceptButton as AntdUI.Button).PerformClick(); Application.DoEvents();
                check(f.Result != null && f.Result.Id == "existing" && f.Result.Host == "new.test"
                    && f.Result.CredentialRefId == "shared-credential" && service.CreatedEntry == null, "connection-edit-keeps-credential");
            }
            using (var f = new ConnectionDialog((ConnectionConfig)null, service))
            {
                f.Show(); Application.DoEvents();
                GetField<AntdUI.Input>(f, "_loginPassword").Text = "dummy-cancel-password";
                (f.CancelButton as AntdUI.Button).PerformClick(); Application.DoEvents();
                check(f.Result == null && service.CreatedEntry == null, "connection-cancel-no-write");
            }
            log("connection-persistence scenarios completed");
        }

        private static void CheckPrivateKeyConnection(string dir, Action<bool, string> check)
        {
            string path = Path.Combine(dir, "test_id_ed25519");
            var vault = new FakeKeePassService();
            foreach (bool save in new[] { false, true })
            using (var f = new ConnectionDialog((ConnectionConfig)null, vault))
            {
                File.WriteAllText(path, Gdterm.Tests.Security.SshKeyFixtures.EncryptedOpenSsh, new System.Text.UTF8Encoding(false));
                f.Show(); Application.DoEvents();
                GetField<AntdUI.Select>(f, "_protocolCombo").SelectedValue = "SSH";
                GetField<AntdUI.Input>(f, "_hostBox").Text = "key.test";
                GetField<AntdUI.Input>(f, "_usernameBox").Text = "keyuser";
                var button = GetField<AntdUI.Button>(f, "_importKeyButton");
                check(button.Visible && button.Enabled, "key-entry-on-ssh-connection");
                f.BeginInvoke((Action)(() => {
                    var editor = Form.ActiveForm as KeePassEntryEditForm;
                    if (editor == null) foreach (Form form in Application.OpenForms) if (form is KeePassEntryEditForm) editor = (KeePassEntryEditForm)form;
                    if (editor == null) throw new InvalidOperationException("key editor did not open");
                    try
                    {
                        check(editor.UsesPrivateKey && editor.EntryHostname == "key.test" && editor.EntryUsername == "keyuser", "key-editor-seeded");
                        editor.ImportPrivateKey(path);
                        GetField<AntdUI.Input>(editor, "_keyPassphraseBox").Text = Gdterm.Tests.Security.SshKeyFixtures.Passphrase;
                        (editor.AcceptButton as AntdUI.Button).PerformClick();
                    }
                    finally { if (editor.DialogResult != DialogResult.OK) editor.Close(); }
                }));
                button.PerformClick();
                File.Delete(path);
                check(vault.CreatedEntry == null && !GetField<AntdUI.Input>(f, "_loginPassword").Visible, "pending-key-not-yet-saved");
                if (save)
                {
                    vault.FailCreate = true;
                    (f.AcceptButton as AntdUI.Button).PerformClick();
                    check(f.Result == null && !f.IsDisposed && GetField<AntdUI.Label>(f, "_errorLabel").Visible,
                        "key-vault-write-failure-keeps-draft-for-retry");
                    vault.FailCreate = false;
                }
                ((save ? f.AcceptButton : f.CancelButton) as AntdUI.Button).PerformClick();
                Application.DoEvents();
                if (!save) check(vault.CreatedEntry == null && f.Result == null, "cancel-key-connection-no-vault-write");
                else check(vault.CreatedEntry != null && System.Text.Encoding.UTF8.GetString(vault.CreatedEntry.SshPrivateKeyData) == Gdterm.Tests.Security.SshKeyFixtures.EncryptedOpenSsh
                    && vault.CreatedEntry.SshPrivateKeyPassphrase == Gdterm.Tests.Security.SshKeyFixtures.Passphrase
                    && f.Result?.CredentialRefId == vault.CreatedEntry.Id, "save-key-connection-persists-and-binds-key");
            }
            using (var editor = new KeePassEntryEditForm())
            {
                editor.LoadFrom(vault.CreatedEntry);
                editor.Show(); Application.DoEvents();
                check(editor.UsesPrivateKey && GetField<AntdUI.Input>(editor, "_keyPathBox").Visible, "edit-existing-key-without-source-file");
                var saved = editor.CreateEntry();
                check(System.Linq.Enumerable.SequenceEqual(saved.SshPrivateKeyData, vault.CreatedEntry.SshPrivateKeyData)
                    && saved.SshPrivateKeyPassphrase == vault.CreatedEntry.SshPrivateKeyPassphrase, "key-editor-preserves-key-and-passphrase");
                GetField<AntdUI.Select>(editor, "_authTypeBox").SelectedIndex = 0;
                GetField<AntdUI.Input>(editor, "_passwordBox").Text = "test-password";
                saved = editor.CreateEntry();
                check(saved.SshPrivateKeyData.Length == 0 && saved.SshPrivateKeyPassphrase == "" && saved.Password == "test-password",
                    "key-editor-switch-to-password");
            }
            using (var f = new ConnectionDialog(new ConnectionConfig { Host = "key.test", Protocol = ProtocolType.SSH,
                Port = 22, CredentialRefId = vault.CreatedEntry.Id }, vault))
            {
                f.Show(); Application.DoEvents();
                check(!GetField<AntdUI.Input>(f, "_loginPassword").Visible
                    && GetField<AntdUI.Label>(f, "_credentialTitleLabel").Text.Contains("SSH"), "reopened-connection-shows-key-authentication");
            }
        }

        // 新建连接三协议各 dump 一次：反射展开高级区 + 切换协议（折叠态量不到 RDP/串口区真实尺寸）
        private static void ShowConnectionVariants(FakeKeePassService keepass, string outDir, Action<string> log, Action<bool, string> check)
        {
            string[] protos = new string[] { "SSH", "RDP", "Serial" };
            string[] names = new string[] { "connection-ssh", "connection-rdp", "connection-serial" };
            for (int i = 0; i < protos.Length; i++)
            {
                string name = names[i], proto = protos[i];
                try
                {
                    using (var f = new ConnectionDialog((ConnectionConfig)null, keepass))
                    {
                        f.Show();
                        Application.DoEvents();
                        Thread.Sleep(300);
                        Application.DoEvents();
                        var t = f.GetType();
                        var combo = t.GetField("_protocolCombo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(f);
                        combo.GetType().GetProperty("SelectedValue").SetValue(combo, proto, null);
                        Application.DoEvents();
                        Thread.Sleep(300);
                        Application.DoEvents();
                        t.GetMethod("ToggleAdvanced", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(f, null);
                        Application.DoEvents();
                        Thread.Sleep(500);
                        Application.DoEvents();
                        check(GetField<AntdUI.InputNumber>(f, "_portBox").Value == (proto == "RDP" ? 3389 : proto == "SSH" ? 22 : 9600), name + "-default-port");
                        int n = Count(f);
                        check(n > 5, name + "-controls=" + n + " (>5)");
                        check(f.ClientSize.Width > 200 && f.ClientSize.Height > 150,
                            name + "-client=" + f.ClientSize.Width + "x" + f.ClientSize.Height);
                        File.WriteAllText(Path.Combine(outDir, name + ".json"), UiTreeDumper.Dump(f), System.Text.Encoding.UTF8);
                        try { UiSmokeRunner.Shot(f, Path.Combine(outDir, name + ".png")); }
                        catch (Exception exShot) { log("SHOT_FAIL " + name + " " + exShot.Message); }
                        log("dump: " + name + ".json");
                        // 停靠遮挡门(change 2026-09-25-dangerous-cmd-dock-overlap D3):CI 全量 dump 实测除
                        // scanner-center 与 dangerous-cmd 外零命中,故对全部对话框挂载是零噪声的;
                        // 只挂单个窗体则下个窗体复发仍要人眼发现。
                        // 放在 dump 写出之后：门一旦失败(dump 已落盘)仍有产物可诊断。
                        UiSmokeRunner.AssertNoDockOverlap(f, name);
                    }
                    log("[PASS] " + name);
                }
                catch (Exception ex)
                {
                    _oneFails++;
                    log("[FAIL-ONE] dialog-" + name + "-failed: " + UiSmokeRunner.FlatEx(ex));
                }
            }
        }

        private static void Show(string name, Func<Form> make, string outDir, Action<string> log, Action<bool, string> check,
            Action<Form> after = null)
        {
            try
            {
                using (var f = make())
                {
                    f.Show();
                    f.BringToFront();
                    f.Activate();
                    Application.DoEvents();
                    Thread.Sleep(500);
                    Application.DoEvents();
                    if (after != null) after(f);
                    UiSmokeRunner.AssertDialogActionStyle(f);
                    int n = Count(f);
                    check(n > 5, name + "-controls=" + n + " (>5)");
                    // R3 关闭绑定（change 2026-09-24）：免判清单——transfer-progress（进度窗无
                    // 关闭语义）、pwd-generator（工具小窗点×关）、setup-wizard（向导[上一步/下一步]导航）、
                    // dangerous-cmd（Dock 布局配置页无关闭语义，CI 320 实测 CancelButton 未绑，设计即此）、
                    // trash（工具小窗点×关，按钮全是操作语义无确认/取消对）。
                    if (name != "transfer-progress" && name != "pwd-generator" && name != "setup-wizard"
                        && name != "dangerous-cmd" && name != "trash")
                        check(f.CancelButton != null, name + "-cancelbtn(ESC绑定)");
                    check(f.ClientSize.Width > 200 && f.ClientSize.Height > 150,
                        name + "-client=" + f.ClientSize.Width + "x" + f.ClientSize.Height);
                    // 停靠遮挡门(change 2026-09-25-dangerous-cmd-dock-overlap D3):CI 全量 dump 实测除
                    // scanner-center 与 dangerous-cmd 外零命中,故对全部对话框挂载是零噪声的;
                    // 只挂单个窗体则下个窗体复发仍要人眼发现。
                    File.WriteAllText(Path.Combine(outDir, name + ".json"), UiTreeDumper.Dump(f), System.Text.Encoding.UTF8);
                    // 截图与 dump 成对：R8（截图白块）只能判有图的页面。
                    // 之前 50 个 dump 里 23 个对话框没图，等于这批页面在像素层完全没证据。
                    try { UiSmokeRunner.Shot(f, Path.Combine(outDir, name + ".png")); }
                    catch (Exception exShot) { log("SHOT_FAIL " + name + " " + exShot.Message); }
                    log("dump: " + name + ".json");
                    UiSmokeRunner.AssertNoDockOverlap(f, name);
                }
                log("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _oneFails++;
                log("[FAIL-ONE] dialog-" + name + "-failed: " + UiSmokeRunner.FlatEx(ex));
            }
        }

        private static void CheckOtpWorkflow(string directory, Action<bool, string> check)
        {
            using (var security = new SecurityManager())
            {
                security.Unlock("OtpDialog!43859");
                string path = Path.Combine(directory, "otp-actions.json");
                var store = new OtpStoreJson(path, security.GetMasterPassword);
                string secret = Base32.Encode(System.Text.Encoding.ASCII.GetBytes("12345678901234567890"));
                using (var form = new AddOtpForm(entry => store.Add(entry)))
                {
                    form.Show(); Application.DoEvents();
                    GetField<AntdUI.Input>(form, "_uri").Text = "otpauth://hotp/Original:original?secret=" + secret + "&counter=4294967297&algorithm=SHA256";
                    GetField<AntdUI.Input>(form, "_issuer").Text = "Edited";
                    GetField<AntdUI.Input>(form, "_account").Text = "edited";
                    form.GetType().GetMethod("OnOk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(form, null);
                    Application.DoEvents();
                    var saved = store.LoadAll()[0];
                    check(form.DialogResult == DialogResult.OK && saved.Title == "Edited edited", "otp-classic-save-persists-edited-uri-labels");
                    check(!saved.IsTotp && saved.Counter == 4294967297L && saved.Algorithm == OtpAlgorithm.Sha256, "otp-classic-uri-preserves-hotp-counter-algorithm");
                    check(File.ReadAllText(path).Contains("gdo2:") && !File.ReadAllText(path).Contains(secret), "otp-classic-save-authenticates-secret");
                }
                using (var manager = new OtpManagerForm(store, security))
                {
                    manager.Show(); Application.DoEvents();
                    var list = GetField<ListView>(manager, "_list");
                    check(list.Items.Count == 1 && list.Items[0].SubItems[1].Text == store.LoadAll()[0].CodeAt(), "otp-classic-manager-shows-persisted-code");
                    security.LockNow(); Application.DoEvents();
                    check(manager.IsDisposed || !manager.Visible, "otp-classic-lock-closes-manager");
                }
            }
        }

        private static void CheckMasterPasswordWorkflow(Action<bool, string> check)
        {
            using (var security = new SecurityManager())
            using (var form = new ChangeMasterPasswordForm(security))
            {
                security.Unlock("DialogCurrent!43859");
                form.Show(); Application.DoEvents();
                GetField<AntdUI.Input>(form, "_oldBox").Text = "DialogCurrent!43859";
                GetField<AntdUI.Input>(form, "_newBox").Text = "DialogReplacement!73459";
                GetField<AntdUI.Input>(form, "_confirmBox").Text = "DialogReplacement!73459";
                var pending = new TaskCompletionSource<bool>();
                form.ChangePasswordAsync = (oldPassword, newPassword) => pending.Task;
                var save = GetField<AntdUI.Button>(form, "_okButton");
                save.PerformClick(); Application.DoEvents();
                check(!form.IsChanged && form.Visible && !save.Enabled, "password-dialog-awaits-persistence");
                form.Close(); Application.DoEvents();
                check(!form.IsDisposed && form.Visible, "password-dialog-cannot-close-during-save");
                pending.SetException(new IOException("Simulated transaction failure"));
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                while (!save.Enabled && deadline.Elapsed < TimeSpan.FromSeconds(5)) { Application.DoEvents(); Thread.Sleep(10); }
                check(form.Visible && !form.IsChanged && save.Enabled, "password-dialog-save-failure-keeps-form-and-reenables-actions");
                form.ChangePasswordAsync = (oldPassword, newPassword) => Task.CompletedTask;
                save.PerformClick(); Application.DoEvents();
                check(form.IsChanged && form.DialogResult == DialogResult.OK, "password-dialog-reports-success-only-after-save");
            }
        }

        private static int Count(Control root)
        {
            int n = 1;
            foreach (Control c in root.Controls) n += Count(c);
            return n;
        }

        private static void CheckSessionTransferDialogs(string outDir, Action<string> log, Action<bool, string> check)
        {
            CheckSessionTransferDialog(SessionTransferOperation.Upload, "session-upload", outDir, log, check, form =>
            {
                var dialog = (SessionTransferDialog)form;
                dialog.SelectPaths(new[] { Path.Combine(Path.GetTempPath(), "one.txt"), Path.Combine(Path.GetTempPath(), "two.txt") });
                GetField<AntdUI.Input>(form, "_remote").Text = "/tmp/target";
                ((AntdUI.Button)Find(form, "SessionStart")).PerformClick();
                check(dialog.Request != null && dialog.Request.LocalPaths.Length == 2
                    && dialog.Request.RemotePath == "/tmp/target", "session-upload-selection-submit-roundtrip");
            });
            CheckSessionTransferDialog(SessionTransferOperation.Download, "session-download", outDir, log, check, form =>
            {
                var dialog = (SessionTransferDialog)form;
                GetField<AntdUI.Input>(form, "_remote").Text = "/var/log";
                dialog.SelectPaths(new[] { Path.Combine(Path.GetTempPath(), "download") });
                ((AntdUI.Button)Find(form, "SessionStart")).PerformClick();
                check(dialog.Request != null && dialog.Request.RemotePath == "/var/log"
                    && dialog.Request.LocalDirectory.EndsWith("download"), "session-download-selection-submit-roundtrip");
            });
            CheckSessionTransferDialog(SessionTransferOperation.Command, "session-command", outDir, log, check, form =>
            {
                var dialog = (SessionTransferDialog)form;
                var command = GetField<AntdUI.Input>(form, "_remote");
                string script = "printf 'line one\\n'\nprintf 'line two\\n'";
                command.Text = script;
                dialog.SelectPaths(new[] { Path.Combine(Path.GetTempPath(), "capture") });
                check(form.AcceptButton == null && command.Multiline, "session-command-enter-does-not-submit");
                ((AntdUI.Button)Find(form, "SessionStart")).PerformClick();
                check(dialog.Request != null && dialog.Request.Command == script, "session-command-submit-preserves-newlines");
            });
            using (var dialog = new SessionTransferDialog(SessionTransferOperation.Download))
            {
                dialog.Show(); Application.DoEvents();
                ((AntdUI.Button)Find(dialog, "SessionCancel")).PerformClick(); Application.DoEvents();
                check(dialog.Request == null, "session-transfer-cancel-does-not-create-request");
            }
        }

        private static void CheckSessionTransferDialog(SessionTransferOperation operation, string name, string outDir,
            Action<string> log, Action<bool, string> check, Action<Form> submit)
        {
            using (var form = new SessionTransferDialog(operation))
            {
                form.Show(); Application.DoEvents(); Thread.Sleep(250); Application.DoEvents();
                var remote = GetField<AntdUI.Input>(form, "_remote");
                var local = GetField<AntdUI.Input>(form, "_local");
                check(remote.Visible && local.Visible && remote.Height >= FormFontPolicy.FieldHeight(form)
                    && local.Height >= FormFontPolicy.FieldHeight(form), name + "-path-fields-visible-and-full-height");
                check(form.AcceptButton == null || ((Control)form.AcceptButton).Name == "SessionStart", name + "-default-action-safe");
                UiSmokeRunner.AssertDialogActionStyle(form);
                File.WriteAllText(Path.Combine(outDir, name + ".json"), UiTreeDumper.Dump(form), System.Text.Encoding.UTF8);
                UiSmokeRunner.Shot(form, Path.Combine(outDir, name + ".png"));
                log("dump: " + name + ".json");
                submit(form);
            }
        }

        private static Control Find(Control root, string name)
        {
            if (root.Name == name) return root;
            foreach (Control child in root.Controls)
            {
                var found = Find(child, name);
                if (found != null) return found;
            }
            return null;
        }
    }
}
