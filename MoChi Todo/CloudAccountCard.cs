using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoChiTodo;

internal sealed class CloudAccountCard : Border
{
    private static readonly HttpClient Images = new(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 1_500_000 };
    private readonly CloudSync? cloud;
    private readonly TextBlock mark = Label(14.75, "#A55E87");
    private readonly TextBlock name = Label(12.5, "#51465F");
    private readonly TextBlock email = Label(10.25, "#725D80");
    private readonly TextBlock status = Label(11, "#725D80");
    private readonly TextBlock receipt = Label(10.25, "#725D80");
    private readonly Border avatar = new()
    {
        Width = 56, Height = 56, CornerRadius = new CornerRadius(28), SnapsToDevicePixels = true,
        VerticalAlignment = VerticalAlignment.Center, Background = ThemeManager.Brush("#F4E2EE")
    };
    private Uri? avatarAddress;
    private string? avatarData;
    private int avatarRevision;

    public CloudAccountCard(CloudSync? cloud)
    {
        this.cloud = cloud;
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(avatar, BitmapScalingMode.HighQuality);
        Background = ThemeManager.Brush("#FFF9FC");
        BorderBrush = ThemeManager.Brush("#F2E6F0");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(13);
        Padding = new Thickness(12, 10, 12, 10);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Center;
        mark.FontWeight = FontWeights.SemiBold;
        avatar.Child = mark;
        body.Children.Add(avatar);

        var details = new StackPanel { Margin = new Thickness(11, 0, 0, 0) };
        name.FontWeight = FontWeights.SemiBold;
        status.Margin = new Thickness(0, 3, 0, 0);
        status.TextWrapping = TextWrapping.Wrap;
        details.Children.Add(name);
        details.Children.Add(email);
        details.Children.Add(status);
        details.Children.Add(receipt);
        Grid.SetColumn(details, 1);
        body.Children.Add(details);
        Child = body;

        Render();
        Loaded += (_, _) =>
        {
            if (cloud is not null) cloud.StateChanged += Render;
            Render();
        };
        Unloaded += (_, _) => { if (cloud is not null) cloud.StateChanged -= Render; };
    }

    private void Render()
    {
        var session = cloud?.Session;
        name.Text = DisplayName(session);
        mark.Text = session is null ? "M" : StringInfo.GetNextTextElement(name.Text).ToUpperInvariant();
        email.Text = session?.Email ?? "";
        email.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        status.Text = cloud is null ? "登录资料读取失败" : session is null ? "尚未登录" :
            cloud.NeedsLogin ? "登录已过期 · 请重新登录" : $"已登录 · {cloud.Status}";
        receipt.Text = cloud?.LastSync is { } sync
            ? $"最近成功同步 {Stamp(sync.At)} · 云端 {sync.RemoteCount} 条待办"
            : cloud?.LegacySavedAt is { } saved
            ? $"上次保存记录 {Stamp(saved)} · 已确认 {cloud.Ledger.Baseline.Values.Count(row => row.Task is not null)} 条待办"
            : "";
        receipt.Visibility = session is null || receipt.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Uri? address = AvatarAddress(session);
        string? data = session?.Profile?.AvatarData;
        int revision = cloud?.AvatarRevision ?? 0;
        if (address != avatarAddress || data != avatarData || avatarRevision != revision)
        {
            avatarRevision = revision;
            avatarAddress = address;
            avatarData = data;
            avatar.Background = ThemeManager.Brush("#F4E2EE");
            mark.Visibility = Visibility.Visible;
            if (cloud?.DisplayAvatar() is { } image)
            {
                avatar.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                mark.Visibility = Visibility.Collapsed;
            }
            else if (address is not null) _ = LoadAvatarAsync(address);
        }
    }

    internal static string DisplayName(CloudSession? session)
    {
        if (session is null) return "账号云同步";
        if (!string.IsNullOrWhiteSpace(session.Profile?.Nickname)) return session.Profile.Nickname;
        string localPart = session.Email.Split('@', 2)[0].Trim();
        return localPart.Length > 0 ? localPart : "MoChi Todo 账号";
    }

    private static Uri? AvatarAddress(CloudSession? session)
    {
        if (session?.Profile is not { AvatarUrl.Length: > 0, AvatarData: null } profile ||
            !Uri.TryCreate(profile.AvatarUrl, UriKind.Absolute, out var address) ||
            !Uri.TryCreate(session.Project, UriKind.Absolute, out var project) ||
            address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.Host != project.Host ||
            address.UserInfo.Length != 0 || !address.AbsolutePath.StartsWith("/storage/v1/object/public/", StringComparison.Ordinal))
            return null;
        return address;
    }

    private async Task LoadAvatarAsync(Uri address)
    {
        try
        {
            byte[] bytes = await Images.GetByteArrayAsync(address);
            var bitmap = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 100;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            });
            if (avatarAddress != address) return;
            avatar.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            mark.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or
            NotSupportedException or ArgumentException or FormatException) { }
    }

    private static string Stamp(DateTimeOffset at)
    {
        var local = at.LocalDateTime;
        return local.ToString(local.Date == DateTime.Today ? "HH:mm:ss" : "MM-dd HH:mm");
    }

    private static TextBlock Label(double points, string color) => new()
    {
        FontSize = UiTypography.FromPoints(points), Foreground = ThemeManager.Brush(color), TextTrimming = TextTrimming.CharacterEllipsis
    };
}
