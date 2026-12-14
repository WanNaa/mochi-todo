using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;

namespace MoChiTodo;

internal sealed class PhoneSyncDialog : Window
{
    public PhoneSyncDialog(PhoneSyncServer server)
    {
        Title = "手机同步";
        Width = 435;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeManager.Brush("#FFF9FC");
        var panel = new StackPanel { Margin = new Thickness(19) };
        panel.Children.Add(new TextBlock { Text = "手机同步", FontSize = UiTypography.FromPoints(17), FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "手机和电脑连接同一 Wi-Fi。开启后，把配对码粘贴到安卓端的「连接电脑」。配对码含访问密钥，请仅在自己的设备间传递。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12)
        });
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(adapter => (adapter.Name, Properties: adapter.GetIPProperties()))
            .OrderByDescending(adapter => adapter.Properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                !gateway.Address.Equals(IPAddress.Any)))
            .SelectMany(adapter => adapter.Properties.UnicastAddresses.Select(entry => entry.Address)
                .Where(address => PhoneSyncServer.IsLocalAddress(address) && !IPAddress.IsLoopback(address))
                .Select(address => new NetworkChoice(adapter.Name, address))).ToArray();
        var addressBox = new ComboBox { ItemsSource = addresses, Height = 30, SelectedIndex = 0 };
        panel.Children.Add(addressBox);
        var status = new TextBlock { Margin = new Thickness(0, 10, 0, 9), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var enable = new Button { Padding = new Thickness(12, 5, 12, 5) };
        var copy = new Button { Content = "复制配对码", Padding = enable.Padding, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(enable);
        buttons.Children.Add(copy);
        panel.Children.Add(buttons);
        DialogLayout.SetScrollableContent(this, panel);
        bool busy = false;
        Closing += (_, args) => args.Cancel = busy;

        void RefreshControls()
        {
            enable.Content = server.IsRunning ? "暂停同步" : "开启同步";
            enable.IsEnabled = server.IsRunning || addresses.Length > 0;
            copy.IsEnabled = server.IsRunning && addresses.Length > 0;
            status.Text = addresses.Length == 0 ? "请先连接局域网。" : server.IsRunning
                ? "同步已开启。配对后关闭此对话框即可开始同步。" : "同步尚未开启。";
        }

        enable.Click += async (_, _) =>
        {
            busy = true;
            enable.IsEnabled = false;
            copy.IsEnabled = false;
            try
            {
                if (server.IsRunning) await server.PauseAsync();
                else await server.StartAsync();
                RefreshControls();
            }
            catch (Exception ex) { RefreshControls(); status.Text = "同步启动或关闭失败：" + ex.Message; }
            finally { busy = false; }
        };
        copy.Click += (_, _) =>
        {
            if (addressBox.SelectedItem is not NetworkChoice choice) return;
            try
            {
                Clipboard.SetText(server.PairingCode(choice.Address));
                status.Text = "已复制配对码。粘贴到手机后，关闭此对话框。";
            }
            catch (Exception) { status.Text = "剪贴板正忙，请重试。"; }
        };
        RefreshControls();
    }

    private sealed record NetworkChoice(string Name, IPAddress Address)
    {
        public override string ToString() => $"{Name} · {Address}";
    }
}
