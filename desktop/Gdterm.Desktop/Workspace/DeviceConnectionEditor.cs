using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Gdterm.Connections;
using Gdterm.Core;
using Gdterm.Core.Enums;
using Gdterm.Core.Models;

namespace Gdterm.Desktop;

internal static class DeviceConnectionEditor
{
    public static Task<ConnectionConfig> Show(Window owner, ConnectionWorkspace workspace, ConnectionConfig existing, WorkspaceSecurity security)
    {
        var window = new Window
        {
            Title = existing == null ? L10n.T("新建设备连接") : L10n.T("编辑设备连接"),
            Width = 540, MinWidth = 420, Height = 720, MinHeight = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        security.Track(window);
        var name = new TextBox { Text = existing?.Name ?? "" };
        var group = new TextBox { Text = existing?.GroupPath ?? "", Watermark = "team/lab" };
        var protocol = new ComboBox { ItemsSource = new[] { "Telnet", L10n.T("串口设备") }, SelectedIndex = existing?.Protocol == ProtocolType.Serial ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = existing == null };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var fields = new StackPanel { Spacing = 8 };
        WorkspaceUi.Field(fields, L10n.T("名称"), name);
        WorkspaceUi.Field(fields, L10n.T("分组"), group);
        WorkspaceUi.Field(fields, L10n.T("协议"), protocol);

        var telnet = new StackPanel { Spacing = 8 };
        var host = new TextBox { Text = existing?.Host ?? "" };
        var port = new TextBox { Text = (existing?.Port > 0 ? existing.Port : 23).ToString() };
        var user = new TextBox { Text = existing?.Username ?? "" };
        WorkspaceUi.Field(telnet, L10n.T("主机"), host);
        WorkspaceUi.Field(telnet, L10n.T("端口"), port);
        WorkspaceUi.Field(telnet, L10n.T("用户名（可选）"), user);
        var credential = CredentialPicker.Create(security, existing?.CredentialRefId);
        WorkspaceUi.Field(telnet, L10n.T("凭据"), credential);
        telnet.Children.Add(new TextBlock { Text = L10n.T("Telnet 为明文连接，认证由远端终端提示完成。"), TextWrapping = TextWrapping.Wrap });
        ConnectionConfig route = existing;
        bool routeChanged = false;
        var routeButton = WorkspaceUi.Button(L10n.T("SSH 路由"), async () =>
        {
            var selected = await RouteEditor.Show(window, route, security);
            if (selected != null && !security.IsLocked) { route = selected; routeChanged = true; }
        }, ex => error.Text = ex.Message);
        telnet.Children.Add(routeButton);
        fields.Children.Add(telnet);

        var serial = new StackPanel { Spacing = 8, IsVisible = false };
        var portName = new TextBox { Text = existing?.Serial?.PortName ?? "" };
        var baud = new TextBox { Text = (existing?.Serial?.BaudRate ?? 9600).ToString() };
        var dataBits = new TextBox { Text = (existing?.Serial?.DataBits ?? 8).ToString() };
        var stopBits = Select(Enum.GetNames(typeof(StopBits)), existing?.Serial?.StopBits.ToString() ?? StopBits.One.ToString());
        var parity = Select(Enum.GetNames(typeof(Parity)), existing?.Serial?.Parity.ToString() ?? Parity.None.ToString());
        var handshake = Select(Enum.GetNames(typeof(Handshake)), existing?.Serial?.Handshake.ToString() ?? Handshake.None.ToString());
        var readTimeout = new TextBox { Text = (existing?.Serial?.ReadTimeout ?? 500).ToString() };
        var writeTimeout = new TextBox { Text = (existing?.Serial?.WriteTimeout ?? 500).ToString() };
        var newLine = new TextBox { Text = existing?.Serial?.NewLine ?? "\r\n" };
        var dtr = new CheckBox { Content = "DTR", IsChecked = existing?.Serial?.DtrEnable == true };
        var rts = new CheckBox { Content = "RTS", IsChecked = existing?.Serial?.RtsEnable == true };
        WorkspaceUi.Field(serial, L10n.T("串口"), portName); WorkspaceUi.Field(serial, L10n.T("波特率"), baud);
        WorkspaceUi.Field(serial, L10n.T("数据位"), dataBits); WorkspaceUi.Field(serial, L10n.T("停止位"), stopBits);
        WorkspaceUi.Field(serial, L10n.T("校验"), parity); WorkspaceUi.Field(serial, L10n.T("流控制"), handshake);
        WorkspaceUi.Field(serial, L10n.T("读取超时（毫秒，-1 为无限）"), readTimeout);
        WorkspaceUi.Field(serial, L10n.T("写入超时（毫秒，-1 为无限）"), writeTimeout);
        WorkspaceUi.Field(serial, L10n.T("换行"), newLine); serial.Children.Add(dtr); serial.Children.Add(rts);
        fields.Children.Add(serial); fields.Children.Add(error);

        void UpdateProtocol()
        {
            bool isSerial = protocol.SelectedIndex == 1;
            telnet.IsVisible = !isSerial; serial.IsVisible = isSerial;
        }
        protocol.SelectionChanged += (_, _) => UpdateProtocol();
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = WorkspaceUi.Button(L10n.T("取消"), () => { window.Close(); return Task.CompletedTask; }, ex => error.Text = ex.Message);
        cancel.IsCancel = true; footer.Children.Add(cancel);
        var save = WorkspaceUi.Button(L10n.T("保存"), () =>
        {
            if (security.IsLocked) return Task.CompletedTask;
            bool isSerial = protocol.SelectedIndex == 1;
            ConnectionConfig result;
            if (isSerial)
            {
                result = new ConnectionConfig { Id = existing?.Id, Name = name.Text, GroupPath = group.Text, Protocol = ProtocolType.Serial,
                    Serial = new SerialConfig { PortName = portName.Text, BaudRate = Parse(baud), DataBits = Parse(dataBits),
                        StopBits = ParseEnum<StopBits>(stopBits), Parity = ParseEnum<Parity>(parity), Handshake = ParseEnum<Handshake>(handshake),
                        ReadTimeout = Parse(readTimeout), WriteTimeout = Parse(writeTimeout), NewLine = newLine.Text,
                        DtrEnable = dtr.IsChecked == true, RtsEnable = rts.IsChecked == true } };
            }
            else
            {
                if (!int.TryParse(port.Text, out int number)) throw new ArgumentException(L10n.T("端口必须为 1–65535。"));
                result = new ConnectionConfig { Id = existing?.Id, Name = name.Text, GroupPath = group.Text, Protocol = ProtocolType.Telnet,
                    Host = host.Text, Port = number, Username = user.Text, CredentialRefId = CredentialPicker.Selected(credential),
                    JumpChain = routeChanged ? route?.JumpChain : existing?.JumpChain, Proxy = routeChanged ? route?.Proxy : existing?.Proxy };
            }
            var saved = workspace.SaveDevice(result); window.Close(saved); return Task.CompletedTask;
        }, ex => error.Text = ex.Message);
        save.IsDefault = true; footer.Children.Add(save); WorkspaceUi.SaveShortcut(window, save);
        var layout = new DockPanel { Margin = new Thickness(20) }; DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer); layout.Children.Add(new ScrollViewer { Content = fields }); window.Content = layout;
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; window.Close(); } }, RoutingStrategies.Tunnel);
        void Locked() { if (security.IsLocked) window.Close(); }
        security.Changed += Locked; window.Opened += (_, _) => { UpdateProtocol(); name.Focus(); };
        window.Closed += (_, _) => { security.Changed -= Locked; };
        return window.ShowDialog<ConnectionConfig>(owner);
    }

    private static ComboBox Select(string[] values, string selected) => new() { ItemsSource = values,
        SelectedIndex = Math.Max(0, Array.IndexOf(values, selected)), HorizontalAlignment = HorizontalAlignment.Stretch };

    private static int Parse(TextBox text)
    {
        if (!int.TryParse(text.Text, out int value)) throw new ArgumentException(L10n.T("串口配置无效。"));
        return value;
    }

    private static T ParseEnum<T>(ComboBox box) where T : struct
    {
        if (!Enum.TryParse(box.SelectedItem as string, out T value)) throw new ArgumentException(L10n.T("串口配置无效。"));
        return value;
    }
}
