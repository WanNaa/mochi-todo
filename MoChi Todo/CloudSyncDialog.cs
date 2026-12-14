using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using QRCoder;

namespace MoChiTodo;

internal sealed class CloudSyncDialog : Window
{
    public bool ResolveConflict { get; private set; }

    public CloudSyncDialog(CloudSync cloud, Func<Task> syncNow)
    {
        Title = "账号云同步";
        Width = 465;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeManager.Brush("#FFF9FC");
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Supabase 云同步", FontSize = UiTypography.FromPoints(17), FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = cloud.IsConfigured ? "手机端用同一个项目和账号登录。" :
                "登录后，当前 Windows 待办会上传到该账号。手机端用同一个项目和账号登录。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 12)
        });
        panel.Children.Add(new CloudAccountCard(cloud) { Margin = new Thickness(0, 0, 0, 10) });
        var fields = new StackPanel();
        panel.Children.Add(fields);
        var project = new TextBox { Text = cloud.Binding?.Project ?? "", MaxLength = 150 };
        var key = new TextBox { Text = cloud.Binding?.Key ?? "", MaxLength = 240 };
        var email = new TextBox { Text = cloud.Binding?.Email ?? "", MaxLength = 254 };
        var password = new PasswordBox { MaxLength = 512, Padding = new Thickness(7, 4, 7, 4) };
        AddField("项目 URL", project);
        AddField("Publishable key", key);
        AddField("邮箱", email);
        AddField("密码", password);

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 9), Foreground = ThemeManager.Brush("#725D80") };
        panel.Children.Add(status);
        var actions = new WrapPanel();
        var login = MakeButton("登录并同步");
        login.IsDefault = true;
        var edit = MakeButton("编辑头像和昵称");
        var sync = MakeButton("立即同步");
        var pause = MakeButton("暂停同步");
        var conflicts = MakeButton("处理冲突");
        var logout = MakeButton("退出登录");
        var recover = MakeButton("忘记密码…");
        var changePassword = MakeButton("修改密码");
        var phoneSetup = MakeButton("手机扫码连接");
        var diagnostics = MakeButton("同步诊断");
        logout.Foreground = ThemeManager.Brush("#B6658B");
        foreach (var button in new[] { login, recover, edit, sync, pause, conflicts, changePassword, phoneSetup, diagnostics, logout })
            actions.Children.Add(button);
        panel.Children.Add(actions);
        DialogLayout.SetScrollableContent(this, panel);

        bool working = false;
        Closing += (_, args) => args.Cancel = working;
        Loaded += (_, _) => { cloud.StateChanged += RefreshButtons; RefreshButtons(); };
        Closed += (_, _) => cloud.StateChanged -= RefreshButtons;
        login.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(email.Text) || password.Password.Length == 0)
            { status.Text = "请输入邮箱和密码"; RefreshButtons(); return; }
            await RunAsync(async () =>
            {
                status.Text = "正在验证账号和云同步接口…";
                await cloud.LoginAsync(project.Text, key.Text, email.Text, password.Password);
                password.Clear();
                status.Text = "";
                await syncNow();
            });
        };
        edit.Click += (_, _) =>
        {
            if (cloud.Busy || cloud.Session is null) return;
            var editProfile = new CloudProfileDialog(cloud) { Owner = this };
            if (editProfile.ShowDialog() != true) return;
            status.Text = "资料已保存";
            RefreshButtons();
        };
        sync.Click += async (_, _) => await RunAsync(syncNow);
        pause.Click += async (_, _) => await RunAsync(() =>
        {
            cloud.Pause(!cloud.IsPaused);
            return Task.CompletedTask;
        });
        conflicts.Click += (_, _) => { ResolveConflict = true; Close(); };
        recover.Click += (_, _) => new CloudPasswordDialog(cloud, project.Text.Trim(), key.Text.Trim(), email.Text.Trim(), true)
            { Owner = this }.ShowDialog();
        changePassword.Click += (_, _) =>
        {
            if (cloud.Session is { } current) new CloudPasswordDialog(cloud, current.Project, current.Key, current.Email, false)
                { Owner = this }.ShowDialog();
        };
        phoneSetup.Click += (_, _) =>
        {
            try
            {
                var current = cloud.Binding;
                new CloudPairingDialog(CloudConnection.PairingCode(current?.Project ?? project.Text, current?.Key ?? key.Text))
                    { Owner = this }.ShowDialog();
            }
            catch (Exception ex) { status.Text = ex.Message; RefreshButtons(); }
        };
        diagnostics.Click += (_, _) =>
        {
            string latest = cloud.LastSync?.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "尚无成功记录";
            string local = cloud.NeedsLogin ? "会话已过期" : cloud.IsConfigured ? "当前设备已登录" : "当前设备未登录";
            MessageBox.Show(this, $"Windows · {Environment.MachineName}\n{local}\n同步状态  {cloud.Status}\n" +
                $"最近成功  {latest}\n云端已确认  {cloud.LastSync?.RemoteCount ?? 0} 条\n待处理冲突  {cloud.Ledger.Conflicts.Count} 条\n" +
                $"Windows 最近活动  {CloudConnection.ActivityText(cloud.Session?.Profile?.WindowsActivity)}\n" +
                $"Android 最近活动  {CloudConnection.ActivityText(cloud.Session?.Profile?.AndroidActivity)}",
                "同步诊断");
        };
        logout.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "退出这台电脑的云同步账号？待办会保存在电脑上。",
                "退出登录", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            await RunAsync(async () =>
            {
                bool revoked = await cloud.SignOutAsync();
                password.Clear();
                status.Text = revoked ? "本机已退出登录，待办保存在电脑上。"
                    : "本机已退出登录，待办保存在电脑上。云端会话未能确认撤销。";
            });
        };

        async Task RunAsync(Func<Task> action)
        {
            if (working || cloud.Busy) { status.Text = "请等待当前操作完成"; return; }
            working = true;
            status.Text = "";
            RefreshButtons();
            try { await action(); }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { working = false; RefreshButtons(); }
        }

        void RefreshButtons()
        {
            bool signedIn = cloud.IsConfigured;
            bool connected = signedIn && !cloud.NeedsLogin;
            var accountActions = signedIn ? Visibility.Visible : Visibility.Collapsed;
            fields.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
            login.Visibility = fields.Visibility;
            recover.Visibility = fields.Visibility;
            login.Content = signedIn ? "重新登录" : "登录并同步";
            edit.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
            changePassword.Visibility = edit.Visibility;
            sync.Visibility = pause.Visibility = conflicts.Visibility = logout.Visibility = accountActions;
            actions.IsEnabled = !working && !cloud.Busy;
            sync.IsEnabled = connected && !cloud.IsPaused;
            pause.IsEnabled = connected;
            pause.Content = cloud.IsPaused ? "继续同步" : "暂停同步";
            conflicts.IsEnabled = cloud.Ledger.Conflicts.Count > 0;
            conflicts.Content = $"处理冲突 ({cloud.Ledger.Conflicts.Count})";
            status.Visibility = string.IsNullOrWhiteSpace(status.Text) && !working ? Visibility.Collapsed : Visibility.Visible;
        }

        void AddField(string label, Control field)
        {
            fields.Children.Add(new TextBlock { Text = label, Foreground = ThemeManager.Brush("#725D80") });
            field.Height = 30;
            field.Margin = new Thickness(0, 3, 0, 7);
            field.VerticalContentAlignment = VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetName(field, label);
            fields.Children.Add(field);
        }
    }

    internal static Button MakeButton(string label) => new()
    {
        Style = (Style)Application.Current.FindResource("MoChiDialogButton"),
        Content = label, Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(0, 0, 7, 5),
        Background = ThemeManager.Brush("#F6F0FB"), Foreground = ThemeManager.Brush("#725D80")
    };
}

internal sealed class CloudPasswordDialog : Window
{
    public CloudPasswordDialog(CloudSync cloud, string project, string key, string email, bool recovery)
    {
        Title = recovery ? "找回云账号密码" : "修改云账号密码";
        Width = 422;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(18) };
        var address = new TextBox { Text = email, MaxLength = 254, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
        var proof = new PasswordBox { Height = 32, MaxLength = 4096 };
        var next = new PasswordBox { Height = 32, MaxLength = 128 };
        var repeat = new PasswordBox { Height = 32, MaxLength = 128 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        bool working = false;
        Closing += (_, args) => args.Cancel = working;
        if (recovery)
        {
            AddField("账号邮箱", address);
            var send = CloudSyncDialog.MakeButton("发送重置邮件");
            send.Click += async (_, _) => await Run(async () =>
            {
                await cloud.SendRecoveryEmailAsync(project, key, address.Text);
                status.Text = "请在邮件中复制原始重置链接，或使用邮件里的验证码。";
            });
            panel.Children.Add(send);
        }
        AddField(recovery ? "原始重置链接或验证码" : "当前密码", proof);
        AddField("新密码（至少 8 个字符）", next);
        AddField("确认新密码", repeat);
        panel.Children.Add(status);
        var buttons = new WrapPanel();
        var save = CloudSyncDialog.MakeButton(recovery ? "重置密码" : "保存密码");
        save.IsDefault = true;
        save.Click += async (_, _) => await Run(async () =>
        {
            if (next.Password != repeat.Password) throw new ArgumentException("两次输入的新密码不一致");
            if (recovery) await cloud.ResetPasswordAsync(project, key, address.Text, proof.Password, next.Password);
            else await cloud.ChangePasswordAsync(proof.Password, next.Password);
            proof.Clear(); next.Clear(); repeat.Clear();
            working = false;
            MessageBox.Show(this, recovery ? "密码已重置。请使用新密码登录。" : "密码已修改。", Title);
            DialogResult = true;
        });
        buttons.Children.Add(save);
        var cancel = CloudSyncDialog.MakeButton("取消");
        cancel.IsCancel = true;
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        DialogLayout.SetScrollableContent(this, panel);

        void AddField(string label, Control input)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 3) });
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            panel.Children.Add(input);
        }

        async Task Run(Func<Task> job)
        {
            if (working) return;
            working = true;
            panel.IsEnabled = false;
            status.Text = "正在请求云端…";
            try { await job(); }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { panel.IsEnabled = true; working = false; }
        }
    }
}

internal sealed class CloudPairingDialog : Window
{
    public CloudPairingDialog(string code)
    {
        Title = "手机扫码连接";
        Width = 354;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "在安卓的 Supabase 登录页选择扫码。扫码后用自己的邮箱和密码登录。",
            TextWrapping = TextWrapping.Wrap });
        using var data = QRCodeGenerator.GenerateQrCode(code, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        using var stream = new MemoryStream(qr.GetGraphic(6));
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var image = new Image { Source = bitmap, Width = 272, Height = 272, Margin = new Thickness(0, 12, 0, 12) };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        panel.Children.Add(image);
        var copy = CloudSyncDialog.MakeButton("复制项目配置码");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(code); copy.Content = "项目配置码已复制"; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "复制失败"); }
        };
        panel.Children.Add(copy);
        DialogLayout.SetScrollableContent(this, panel);
    }
}

internal sealed class CloudProfileDialog : Window
{
    public CloudProfileDialog(CloudSync cloud)
    {
        var session = cloud.Session ?? throw new InvalidOperationException("请先登录云同步");
        Title = "编辑账号资料";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeManager.Brush("#FFF9FC");
        var panel = new StackPanel { Margin = new Thickness(18) };
        var avatar = new Border { Width = 58, Height = 58, CornerRadius = new CornerRadius(29),
            HorizontalAlignment = HorizontalAlignment.Left };
        RenderOptions.SetBitmapScalingMode(avatar, BitmapScalingMode.HighQuality);
        var initial = new TextBlock { FontSize = UiTypography.FromPoints(18.5), FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeManager.Brush("#A55E87") };
        avatar.Child = initial;
        panel.Children.Add(avatar);
        var photos = new WrapPanel { Margin = new Thickness(0, 10, 0, 5) };
        var choose = CloudSyncDialog.MakeButton("选择图片…");
        var reset = CloudSyncDialog.MakeButton("恢复默认头像");
        photos.Children.Add(choose);
        photos.Children.Add(reset);
        panel.Children.Add(photos);
        panel.Children.Add(new TextBlock { Text = "昵称" });
        var nickname = new TextBox { Height = 31, MaxLength = 40, Margin = new Thickness(0, 4, 0, 7),
            Text = CloudAccountCard.DisplayName(session) };
        System.Windows.Automation.AutomationProperties.SetName(nickname, "昵称");
        panel.Children.Add(nickname);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.Brush("#B6658B"), Margin = new Thickness(0, 0, 0, 7) };
        panel.Children.Add(status);
        var buttons = new WrapPanel();
        var save = CloudSyncDialog.MakeButton("保存资料");
        var cancel = CloudSyncDialog.MakeButton("取消");
        save.IsDefault = true;
        cancel.IsCancel = true;
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        DialogLayout.SetScrollableContent(this, panel);
        PickedAvatar? selection = null;
        bool resetAvatar = false;
        var currentImage = cloud.DisplayAvatar();
        bool working = false;
        Closing += (_, args) => args.Cancel = working;
        choose.Click += async (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif" };
            if (picker.ShowDialog(this) != true) return;
            choose.IsEnabled = reset.IsEnabled = save.IsEnabled = false;
            try
            {
                selection = await Task.Run(() => CloudAvatar.FromFile(picker.FileName));
                currentImage = CloudAvatar.ReadPng(selection.Png);
                resetAvatar = false;
                status.Text = "";
                Draw();
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { choose.IsEnabled = reset.IsEnabled = save.IsEnabled = true; }
        };
        reset.Click += (_, _) => { selection = null; resetAvatar = true; currentImage = null; status.Text = ""; Draw(); };
        nickname.TextChanged += (_, _) => Draw();
        save.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nickname.Text)) { status.Text = "请输入昵称"; return; }
            working = true;
            panel.IsEnabled = false;
            status.Text = "正在保存资料…";
            try
            {
                await cloud.UpdateProfileAsync(nickname.Text, selection, resetAvatar);
                working = false;
                DialogResult = true;
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { working = false; panel.IsEnabled = true; }
        };
        Draw();

        void Draw()
        {
            string text = nickname.Text.Trim();
            initial.Text = text.Length > 0 ? StringInfo.GetNextTextElement(text).ToUpperInvariant() : "M";
            var image = currentImage;
            avatar.Background = image is null ? ThemeManager.Brush("#F4E2EE") :
                new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            initial.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}

internal sealed class CloudConflictDialog : Window
{
    public bool KeepCloud { get; private set; }

    public CloudConflictDialog(string versions)
    {
        Title = "处理待办同步冲突";
        Width = 450;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new ScrollViewer { MaxHeight = 270, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = versions, TextWrapping = TextWrapping.Wrap } });
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var local = CloudSyncDialog.MakeButton("冲突项用电脑");
        var cloud = CloudSyncDialog.MakeButton("冲突项用云端");
        var later = CloudSyncDialog.MakeButton("稍后");
        local.Click += (_, _) => DialogResult = true;
        cloud.Click += (_, _) => { KeepCloud = true; DialogResult = true; };
        later.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(local);
        buttons.Children.Add(cloud);
        buttons.Children.Add(later);
        panel.Children.Add(buttons);
        DialogLayout.SetScrollableContent(this, panel);
    }
}
