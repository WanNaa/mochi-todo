using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoChiTodo;

internal sealed class ImageSourceDialog : Window
{
    internal ImageSourceDialog(CustomImageSource? old, AppSettingsStore settings)
    {
        Guid id = old?.Id ?? Guid.NewGuid();
        Title = old == null ? "添加图源" : "编辑图源";
        Width = 470; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeManager.Brush("#FFF9FC"); Foreground = ThemeManager.Brush("#51465F");
        FontSize = UiTypography.FromPoints(11.75);
        var panel = new StackPanel { Margin = new Thickness(20,16,20,16) };
        DialogLayout.SetScrollableContent(this, panel);
        TextBox Field(Panel parent, string label, string? value, int limit)
        {
            parent.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,0,5) });
            var input = new TextBox { Text = value ?? "", MaxLength = limit, MinHeight = 32,
                VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,0,12) };
            System.Windows.Automation.AutomationProperties.SetName(input,label); parent.Children.Add(input); return input;
        }
        var name = Field(panel,"图源名称",old?.Name,64);
        var url = Field(panel,"图源网址",old?.Address,4096);
        panel.Children.Add(new TextBlock { Text = "支持图片直链、随机图片接口和静态网页里的图片。", TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeManager.Brush("#725D80"), Margin = new Thickness(0,-4,0,10) });
        var fields = new StackPanel { Margin = new Thickness(2,9,2,0) };
        var path = Field(fields,"图片字段路径（例如 data.images.url）",old?.ImageField,160);
        panel.Children.Add(new Expander { Header = "指定 JSON 图片字段", Content = fields, IsExpanded = !string.IsNullOrEmpty(old?.ImageField) });
        var preview = new Image { Height = 110, Stretch = Stretch.Uniform, Margin = new Thickness(0,10,0,0),
            HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,10,0,0), Visibility = Visibility.Collapsed };
        panel.Children.Add(preview); panel.Children.Add(status);
        void Notice(string message) { status.Text = message; status.Visibility = Visibility.Visible; }
        var buttons = new DockPanel { Margin = new Thickness(0,16,0,0), LastChildFill = false };
        Button ActionButton(string text, bool primary = false) => new()
        {
            Content = text, Padding = new Thickness(14,7,14,7), Foreground = primary ? ThemeManager.OnAccent() : ThemeManager.Brush("#725D80"),
            Background = ThemeManager.Brush(primary ? "#E7A8C8" : "#F6F0FB"), BorderThickness = new Thickness(0),
            Style = (Style)Application.Current.FindResource("MoChiDialogButton")
        };
        var test = ActionButton("测试图源"); var save = ActionButton("保存",true); var cancel = ActionButton("取消");
        cancel.IsCancel = true; save.IsDefault = true; cancel.Margin = new Thickness(0,0,7,0);
        DockPanel.SetDock(test,Dock.Left); DockPanel.SetDock(save,Dock.Right); DockPanel.SetDock(cancel,Dock.Right);
        buttons.Children.Add(test); buttons.Children.Add(save); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        CustomImageSource Read() => CustomImageFeed.Make(id,name.Text,url.Text,path.Text,old?.Enabled ?? true,settings.State.CustomImageSources);
        CancellationTokenSource? active = null;
        void ResetTest()
        {
            active?.Cancel(); active = null;
            preview.Source = null; preview.Visibility = status.Visibility = Visibility.Collapsed;
            test.IsEnabled = true;
        }
        name.TextChanged += (_,_) => ResetTest(); url.TextChanged += (_,_) => ResetTest(); path.TextChanged += (_,_) => ResetTest();
        Closed += (_,_) => ResetTest();
        save.Click += (_,_) =>
        {
            try
            {
                var source = Read();
                settings.Change(s =>
                {
                    int index = s.CustomImageSources.FindIndex(v => v.Id == id);
                    if (index < 0) s.CustomImageSources.Add(source);
                    else s.CustomImageSources[index] = source;
                });
                DialogResult = true;
            }
            catch (Exception ex) { Notice(ex.Message); }
        };
        test.Click += async (_,_) =>
        {
            ResetTest();
            using var request = new CancellationTokenSource();
            active = request; test.IsEnabled = false;
            try
            {
                var source = Read();
                Notice("正在读取图源…");
                await foreach (var item in CustomImageFeed.ReadImages(source,request.Token))
                {
                    if (active != request) return;
                    using var stream = new MemoryStream(item.ImageData);
                    var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 320; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
                    preview.Source = bitmap; preview.Visibility = Visibility.Visible;
                    Notice("成功读取图片 · " + item.CustomCaption); return;
                }
                if (active == request) Notice("没有找到可显示的图片。请检查网址或指定 JSON 图片字段。");
            }
            catch (OperationCanceledException) { if (active == request) Notice("图源响应超时，请稍后重试。"); }
            catch (Exception ex) { if (active == request) Notice("测试失败 · " + ex.Message); }
            finally { if (active == request) { active = null; test.IsEnabled = true; } }
        };
        Loaded += (_,_) => name.Focus();
    }
}
