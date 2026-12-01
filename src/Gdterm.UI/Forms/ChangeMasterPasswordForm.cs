using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Gdterm.Security;
using Gdterm.UI.Services;
using GdtermColorTable = Gdterm.UI.Diagnostics.GdtermColorTable;
using Gdterm.UI.Diagnostics;
using Gdterm.Core;

namespace Gdterm.UI.Forms
{
    /// <summary>Await the shared password transaction before reporting success.</summary>
    public class ChangeMasterPasswordForm : AntdUI.Window
    {
        private readonly ISecurityManager _securityManager;

        private AntdUI.Input _oldBox;
        private AntdUI.Input _newBox;
        private AntdUI.Input _confirmBox;
        private AntdUI.Label _strengthLabel;
        private Label _errorLabel;
        private bool _busy;
        private AntdUI.Checkbox _showPwdCheck;
        private AntdUI.Button _okButton;

        public Func<string, string, Task> ChangePasswordAsync { get; set; }

        /// <summary>是否成功完成修改（处理器未抛异常）。</summary>
        public bool IsChanged { get; private set; }

        public ChangeMasterPasswordForm(ISecurityManager securityManager)
        {
            _securityManager = securityManager;
            InitializeComponent();
            FormClosing += (s, e) => { if (_busy && _securityManager?.IsLocked != true) e.Cancel = true; };
            if (_securityManager != null) _securityManager.LockStateChanged += OnLockStateChanged;
            FormClosed += (s, e) => { if (_securityManager != null) _securityManager.LockStateChanged -= OnLockStateChanged; };
            Services.FormFontPolicy.Apply(this); // AntdUI 控件继承 Form.Font，恢复用户配置 UI 字号传导

            try
            {
                var iconStream = typeof(ChangeMasterPasswordForm).Assembly
                    .GetManifestResourceStream("Gdterm.UI.Resources.gdterm.ico");
                if (iconStream != null)
                {
                    Icon = new Icon(iconStream);
                    iconStream.Dispose();
                }
            }
            catch (System.Exception exSwallowed) { try { DiagLog.Swallowed("ChangeMasterPasswordForm", exSwallowed); } catch { } }
            // A11y：自绘/符号控件回填无障碍名（UiA11y 统一入口，幂等——只填空名）
            UiA11y.AutoName(this);
        }

        private void InitializeComponent()
        {
            Text = L10n.T("修改主密码");
            Size = DpiScale.S(this, 500, 470); // 初始基准，构造末尾按内容自适应重设
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            Resizable = false; // AntdUI 自绘边框忽略 FixedDialog 语义，显式禁边缘拉伸
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = GdtermColorTable.Background;
            ForeColor = GdtermColorTable.Foreground;
            Font = Gdterm.UI.Services.FormFontPolicy.UiFont(); // 布局前先设全局字体，RowStep 才能按真实字号算行距

            // 字体驱动 + DPI 缩放布局（修复：固定像素步进在大字号/高 DPI 下控件重叠、底部按钮被裁剪）
            int clientW = DpiScale.V(this, 500);
            int pad = DpiScale.V(this, 20);
            int labelX = pad;
            int boxX = labelX + FormFontPolicy.LabelColumn(this, 100,
                L10n.T("当前密码"), L10n.T("新密码"), L10n.T("确认新密码"));
            int boxWidth = clientW - boxX - pad;
            int fieldH = FormFontPolicy.FieldHeight(this);
            int rowH = fieldH + DpiScale.V(this, 8);
            int y = DpiScale.V(this, 20);

            var titleLabel = FormFontPolicy.FitSingleLineLabel(new AntdUI.Label {
                Text = L10n.T("修改主密码"),
                Font = Gdterm.UI.Services.FormFontPolicy.UiFont(+6f, FontStyle.Bold),
                Location = new Point(labelX, y)
            });
            Controls.Add(titleLabel);
            y += Math.Max(DpiScale.V(this, 46), FormFontPolicy.RowStep(this) + DpiScale.V(this, 10));

            // 说明文字用原生 Label（AutoSize=false 才按宽换行）：AntdUI.Label 不换行，
            // 带 \n 的长句实测被压成一行宽（需 367px 只给 344px），第二行根本不显示。
            var tipLabel = new Label {
                Text = L10n.T("修改后，KeePass 密码库 (gdterm.kdbx) 将用新主密码重新加密。\n请妥善保管新密码，丢失将无法找回。"),
                AutoSize = false,
                Location = new Point(labelX, y),
                Size = new Size(clientW - labelX * 2, FormFontPolicy.LineBox(FormFontPolicy.UiFont(), this, 1.7f) * 2),
                ForeColor = GdtermColorTable.Muted,
                Font = FormFontPolicy.UiFont()
            };
            Controls.Add(tipLabel);
            y += Math.Max(DpiScale.V(this, 58), tipLabel.Height + DpiScale.V(this, 8));

            Controls.Add(MakeFieldLabel(L10n.T("当前密码"), labelX, y, fieldH));
            _oldBox = MakePasswordBox(boxX, y, boxWidth, fieldH);
            Controls.Add(_oldBox);
            y += rowH;

            Controls.Add(MakeFieldLabel(L10n.T("新密码"), labelX, y, fieldH));
            _newBox = MakePasswordBox(boxX, y, boxWidth, fieldH);
            Controls.Add(_newBox);
            _newBox.TextChanged += OnNewPasswordChanged;
            y += rowH;

            Controls.Add(MakeFieldLabel(L10n.T("确认新密码"), labelX, y, fieldH));
            _confirmBox = MakePasswordBox(boxX, y, boxWidth, fieldH);
            Controls.Add(_confirmBox);
            y += rowH;

            _strengthLabel = new AntdUI.Label {
                Text = L10n.T("密码强度：未输入"),
                Location = new Point(boxX, y)
            };
            FormFontPolicy.FitSingleLineLabel(_strengthLabel);
            Controls.Add(_strengthLabel);
            y += rowH;

            _errorLabel = new Label {
                AutoSize = false,
                Size = new Size(clientW - pad * 2, fieldH * 3),
                Text = "",
                ForeColor = GdtermColorTable.Danger,
                Location = new Point(labelX, y)
            };
            Controls.Add(_errorLabel);
            y += _errorLabel.Height + DpiScale.V(this, 8);

            _showPwdCheck = new AntdUI.Checkbox {
                Text = L10n.T("显示密码"),
                AutoSize = true,
                Location = new Point(labelX, y)
            };
            _showPwdCheck.CheckedChanged += (s, e) =>
            {
                _oldBox.UseSystemPasswordChar = !_showPwdCheck.Checked;
                _newBox.UseSystemPasswordChar = !_showPwdCheck.Checked;
                _confirmBox.UseSystemPasswordChar = !_showPwdCheck.Checked;
            };
            Controls.Add(_showPwdCheck);
            y += rowH + DpiScale.V(this, 4);

            int btnW = DpiScale.V(this, 100);
            int btnW2 = DpiScale.V(this, 90);
            int btnGap = DpiScale.V(this, 8);
            // 按钮：Windows 惯例主按钮最右（修复：原先确认修改在左侧）
            var cancelButton = new AntdUI.Button {
                Text = L10n.T("取消"),
                Size = new Size(btnW2, fieldH),
                Location = new Point(clientW - pad - btnW2, y)
            };
            cancelButton.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancelButton);

            _okButton = new AntdUI.Button {
                Text = L10n.T("确认修改"),
                Type = AntdUI.TTypeMini.Primary,
                Size = new Size(btnW, fieldH),
                Location = new Point(clientW - pad - btnW - btnGap - btnW2, y)
            };
            _okButton.Click += OnOkClick;
            Controls.Add(_okButton);

            // 客户区高度随内容自适应（修复：固定 470 在大字号下裁剪底部按钮）
            ClientSize = new Size(clientW, y + fieldH + DpiScale.V(this, 18));

            Gdterm.UI.Services.FormFontPolicy.MountDialogActions(this, _okButton, cancelButton);
            AcceptButton = _okButton;
            CancelButton = cancelButton;
        }

        private AntdUI.Label MakeFieldLabel(string text, int x, int y, int fieldH)
        {
            // P0-2：与 AiSettingsForm/QuickCommandEditorForm 对齐，用真实 FontHeight 代替写死 17
            int offset = Math.Max(4, (fieldH - FontHeight) / 2);
            return FormFontPolicy.FitSingleLineLabel(new AntdUI.Label { Text = text,  Location = new Point(x, y + offset) });
        }

        private AntdUI.Input MakePasswordBox(int x, int y, int width, int fieldH)
        {
            // P1-8：Consolas 字号跟随全局 UI 字号（原先 11f 写死）
            return new AntdUI.Input {
                Location = new Point(x, y),
                Size = new Size(width, fieldH),
                Font = Services.FormFontPolicy.MonoFont(),
                UseSystemPasswordChar = true
            };
        }

        private void OnNewPasswordChanged(object sender, EventArgs e)
        {
            var pwd = _newBox.Text;
            if (string.IsNullOrEmpty(pwd))
            {
                _strengthLabel.Text = L10n.T("密码强度：未输入");
                _strengthLabel.ForeColor = GdtermColorTable.Muted;
                return;
            }

            int score = 0;
            if (pwd.Length >= 12) score++;
            if (pwd.Length >= 16) score++;
            if (pwd.Any(char.IsUpper)) score++;
            if (pwd.Any(char.IsLower)) score++;
            if (pwd.Any(char.IsDigit)) score++;
            if (pwd.Any(ch => !char.IsLetterOrDigit(ch))) score++;

            string strength;
            Color color;
            if (score <= 2) { strength = L10n.T("弱"); color = GdtermColorTable.Danger; }
            else if (score <= 4) { strength = L10n.T("中"); color = GdtermColorTable.Warning; }
            else { strength = L10n.T("强"); color = GdtermColorTable.Success; }

            _strengthLabel.Text = L10n.Tf("密码强度：{0}（{1} 字符）", strength, pwd.Length);
            _strengthLabel.ForeColor = color;
        }

        private async void OnOkClick(object sender, EventArgs e)
        {
            if (_busy || _securityManager?.IsLocked == true) return;
            _errorLabel.Text = "";

            var oldPw = _oldBox.Text;
            var newPw = _newBox.Text;
            var confirmPw = _confirmBox.Text;

            if (string.IsNullOrEmpty(oldPw))
            {
                _errorLabel.Text = L10n.T("请输入当前密码");
                _oldBox.Focus();
                return;
            }

            // 先验证当前密码正确（不改变锁定状态）
            if (_securityManager != null && !_securityManager.VerifyMasterPassword(oldPw))
            {
                _errorLabel.Text = L10n.T("当前密码不正确");
                _oldBox.Focus();
                return;
            }

            if (string.IsNullOrEmpty(newPw))
            {
                _errorLabel.Text = L10n.T("新密码不能为空");
                _newBox.Focus();
                return;
            }

            if (newPw != confirmPw)
            {
                _errorLabel.Text = L10n.T("两次输入的新密码不一致");
                _confirmBox.Focus();
                return;
            }

            if (newPw == oldPw)
            {
                _errorLabel.Text = L10n.T("新密码不能与当前密码相同");
                _newBox.Focus();
                return;
            }

            var violations = SecurityManager.ValidatePasswordStrength(newPw);
            if (violations.Count > 0)
            {
                _errorLabel.Text = L10n.T("新密码不符合要求：") + string.Join("; ", violations);
                _newBox.Focus(); return;
            }
            try
            {
                if (ChangePasswordAsync == null) throw new InvalidOperationException(L10n.T("安全模块未初始化"));
                _busy = true; SetBusy(true);
                await ChangePasswordAsync(oldPw, newPw);
                if (IsDisposed || Disposing || _securityManager?.IsLocked == true) return;
                _busy = false;
                IsChanged = true;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (WeakPasswordException ex)
            {
                if (IsDisposed || Disposing) return;
                _errorLabel.Text = L10n.T("新密码不符合要求：") + (ex.Violations != null && ex.Violations.Count > 0
                    ? string.Join("; ", ex.Violations)
                    : ex.Message);
                _newBox.Focus();
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing) _errorLabel.Text = L10n.T("修改失败：") + ex.Message;
            }
            finally
            {
                _busy = false; oldPw = newPw = confirmPw = null;
                if (!IsDisposed && !Disposing) SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            _okButton.Enabled = _oldBox.Enabled = _newBox.Enabled = _confirmBox.Enabled = _showPwdCheck.Enabled = !busy;
            if (CancelButton is Control cancel) cancel.Enabled = !busy;
        }
        private void OnLockStateChanged(object sender, Gdterm.Security.Models.LockStateChangedEventArgs e)
        {
            if (!e.IsLocked || !IsHandleCreated || IsDisposed) return;
            try { BeginInvoke((Action)(() => {
                if (IsDisposed || Disposing) return;
                _oldBox.Text = _newBox.Text = _confirmBox.Text = ""; Close();
            })); } catch (InvalidOperationException) { }
        }
    }

}
