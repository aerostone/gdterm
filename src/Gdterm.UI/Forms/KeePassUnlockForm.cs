using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using Gdterm.KeePass;
using Gdterm.UI.Services;
using GdtermColorTable = Gdterm.UI.Diagnostics.GdtermColorTable;
using Gdterm.Core;

namespace Gdterm.UI.Forms
{
    /// <summary>
    /// KeePass 密码库解锁对话框（AntdUI 试点版）。
    /// 首个迁移到 AntdUI 控件体系的窗体：
    ///   Window 基类（暗色边框/自绘标题交互）+ Input（密码框）+ Button（主/次按钮）。
    /// 设计对照：docs/DESIGN-LANGUAGE.md —— 薄荷绿 Primary、石墨暗色。
    /// 若 AntdUI 试点不稳定，回退 git revert 即可恢复原生实现。
    /// </summary>
    public class KeePassUnlockForm : AntdUI.Window
    {
        private readonly IKeePassService _keepassService;
        private readonly Func<string, Task<bool>> _unlock;
        private AntdUI.Input _passwordBox;
        private AntdUI.Label _statusLabel;
        /// <summary>上一次解锁失败的文案（常驻到用户重新输入为止）。
        /// 此前失败只发一个 toast + 清空密码框：toast 两秒就没了，用户回来只看到一个空框，
        /// 分不清“我当时没输”还是“输了但密码错了”。</summary>
        private string _unlockError;
        /// <summary>内部改密码框文本时置位，避免联动校验把错误提示冲成“密码不能为空”。</summary>
        private bool _suppressValidate;
        private bool _busy;
        private AntdUI.Button _unlockButton;
        private AntdUI.Button _cancelButton;

        /// <summary>解锁是否成功。</summary>
        public bool IsUnlocked { get; private set; }

        public KeePassUnlockForm(IKeePassService keepassService, Func<string, Task<bool>> unlock = null)
        {
            _keepassService = keepassService;
            _unlock = unlock;
            InitializeComponent();
            Services.FormFontPolicy.Apply(this); // AntdUI 控件继承 Form.Font，恢复用户配置 UI 字号传导
            // A11y：自绘/符号控件回填无障碍名（UiA11y 统一入口，幂等——只填空名）
            UiA11y.AutoName(this);
        }

        private void InitializeComponent()
        {
            Text = L10n.T("解锁密码库");
            Size = DpiScale.S(this, 440, 250); // 初始基准，构造末尾按内容自适应重设
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            Resizable = false; // AntdUI 自绘边框忽略 FixedDialog 语义，显式禁边缘拉伸
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = GdtermColorTable.Background;
            ForeColor = GdtermColorTable.Foreground;
            Font = FormFontPolicy.UiFont(); // 布局前先设全局字体，RowStep 才能按真实字号算行距

            // 字体驱动 + DPI 缩放布局（修复：固定坐标在大字号/高 DPI 下控件挤压）
            int clientW = DpiScale.V(this, 440);
            int pad = DpiScale.V(this, 24);
            int fieldH = FormFontPolicy.FieldHeight(this);
            int y = DpiScale.V(this, 24);

            // ── 标题区 ──
            var title = FormFontPolicy.FitSingleLineLabel(new AntdUI.Label {
                Text = L10n.T("🔐 密码库已锁定"),
                Font = new Font("Segoe UI Emoji", 14F, FontStyle.Bold),
                Location = new Point(pad, y)
            });
            Controls.Add(title);
            y += Math.Max(DpiScale.V(this, 44), FormFontPolicy.RowStep(this) + DpiScale.V(this, 10));

            _statusLabel = new AntdUI.Label {
                Name = "UnlockStatusLabel",
                Text = L10n.T("请输入主密码以解锁 KeePass 密码库"),
                Location = new Point(pad, y)
            };
            FormFontPolicy.FitSingleLineLabel(_statusLabel);
            Controls.Add(_statusLabel);
            y += Math.Max(DpiScale.V(this, 40), FormFontPolicy.RowStep(this) + DpiScale.V(this, 6));

            // ── 密码输入（AntdUI.Input：占位符/清除钮/回车提交）──
            _passwordBox = new AntdUI.Input {
                Name = "UnlockPasswordBox",
                Location = new Point(pad, y),
                Size = new Size(clientW - pad * 2, fieldH),
                PlaceholderText = L10n.T("主密码"),
                UseSystemPasswordChar = true
            };
            _passwordBox.TextChanged += (s, e) =>
            {
                // 输入变化即清除旧错误占位（原生版在错误 Label 上显示，这里用 Input 内建错误态）
            };
            Controls.Add(_passwordBox);
            y += fieldH + DpiScale.V(this, 16);

            // ── 按钮行：取消（次）+ 解锁（主，绿，最右）──
            int btnW = DpiScale.V(this, 96);
            int btnGap = DpiScale.V(this, 12);
            _cancelButton = new AntdUI.Button {
                Text = L10n.T("取消"),
                Size = new Size(btnW, fieldH),
                Location = new Point(clientW - pad - btnW * 2 - btnGap, y),
                Type = AntdUI.TTypeMini.Default
            };
            _cancelButton.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(_cancelButton);

            _unlockButton = new AntdUI.Button {
                Text = L10n.T("解锁"),
                Size = new Size(btnW, fieldH),
                Location = new Point(clientW - pad - btnW, y),
                Type = AntdUI.TTypeMini.Primary
            };
            _unlockButton.Click += OnUnlockClick;
            Controls.Add(_unlockButton);

            ClientSize = new Size(clientW, y + fieldH + DpiScale.V(this, 24));

            Gdterm.UI.Services.FormFontPolicy.MountDialogActions(this, _unlockButton, _cancelButton);
            AcceptButton = _unlockButton;
            CancelButton = _cancelButton;
            // 空密码时「解锁」置灰：原来点下去才弹「请输入密码」，属于事后报错
            _passwordBox.TextChanged += (s2, e2) => ValidateInput();
            ValidateInput();
        }

        /// <summary>输入校验：密码非空才允许解锁（并给出即时反馈，而不是点完再弹框）。</summary>
        private void ValidateInput()
        {
            if (_suppressValidate) return;
            bool ok = !string.IsNullOrWhiteSpace(_passwordBox.Text);
            if (ok) _unlockError = null;   // 重新输入即收回旧错误
            if (_unlockButton != null && !_busy) _unlockButton.Enabled = ok;
            if (_statusLabel == null) return;

            if (_unlockError != null)
            {
                _statusLabel.Text = _unlockError;
                _statusLabel.ForeColor = Gdterm.UI.Diagnostics.GdtermColorTable.Danger;
            }
            else
            {
                _statusLabel.Text = ok ? L10n.T("请输入主密码以解锁 KeePass 密码库") : L10n.T("密码不能为空");
                _statusLabel.ForeColor = ok
                    ? System.Drawing.SystemColors.ControlText
                    : Gdterm.UI.Diagnostics.GdtermColorTable.Danger;
            }
        }

        /// <summary>失败写入常驻提示（Danger 色）；密码框清空但不覆盖成“密码不能为空”。</summary>
        private void ShowUnlockError(string message)
        {
            _unlockError = message;
            _suppressValidate = true;
            try { _passwordBox.Text = ""; } finally { _suppressValidate = false; }
            if (_statusLabel != null)
            {
                _statusLabel.Text = message;
                _statusLabel.ForeColor = Gdterm.UI.Diagnostics.GdtermColorTable.Danger;
                _statusLabel.AccessibleName = message;
            }
        }

        private void OnUnlockClick(object sender, EventArgs e)
        {
            if (_busy) return;
            var password = _passwordBox.Text;
            if (string.IsNullOrEmpty(password))
            {
                AntdUI.Message.error(this, L10n.T("请输入密码"));
                return;
            }

            _busy = true;
            _unlockButton.Enabled = false;
            _unlockButton.Text = L10n.T("解锁中...");
            UnlockAsync(password);
        }

        private async void UnlockAsync(string password)
        {
            try
            {
                var result = _unlock != null ? await _unlock(password) : await _keepassService.EnsureDatabaseAsync(password);
                if (IsDisposed || Disposing) return;
                if (result)
                {
                    IsUnlocked = true;
                    DialogResult = DialogResult.OK;
                    Close();
                }
                else
                {
                    // 失败不能只靠 toast：toast 闪完就没了，错误必须留在界面上
                    ShowUnlockError(L10n.T("密码错误或密码库文件损坏"));
                    _passwordBox.Focus();
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing) ShowUnlockError(L10n.T("解锁失败：") + ex.Message);
            }
            finally
            {
                password = null;
                _busy = false;
                if (!IsDisposed && !Disposing)
                {
                _unlockButton.Text = L10n.T("解锁");
                // 按钮可用性/状态文案只有一个来源（ValidateInput）。此前 finally 无条件
                // Enabled = true，于是失败后密码框是空的、按钮却是亮的，点下去只弹个 toast。
                ValidateInput();
                }
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _passwordBox.Focus();
        }
    }
}
