using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MoChiTodo;

public sealed partial class SettingsDialog : Window
{
    private readonly AppSettingsStore settings;
    private readonly ImagePlaylistStore? playlists;
    private readonly MediaHistoryStore? history;
    private readonly Func<MediaPreferences> getPreferences;
    private readonly Action applyAppearance;
    private readonly string dataRoot;
    private readonly CloudSync? cloudSync;
    private readonly ScrollViewer pageScroll;
    private readonly StackPanel content = new();
    private readonly Button[] sections = new Button[5];
    private int selectedSection;
    private bool rendering;
    private Action? finishBannerEdit;
    private readonly MainWindow? main;

    // Native file pickers and message boxes also disable the settings HWND while open.
    internal bool CanReceiveSync => selectedSection == 4 && IsVisible &&
        IsWindowEnabled(new WindowInteropHelper(this).Handle);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);

    internal SettingsDialog(AppSettingsStore settings, ImagePlaylistStore? playlists,
        MediaHistoryStore? history, Func<MediaPreferences> getPreferences,
        Action applyAppearance, string dataRoot, CloudSync? cloudSync, MainWindow? main = null)
    {
        this.main = main;
        this.settings = settings;
        this.playlists = playlists;
        this.history = history;
        this.getPreferences = getPreferences;
        this.applyAppearance = applyAppearance;
        this.dataRoot = dataRoot;
        this.cloudSync = cloudSync;
        Title = "设置";
        Width = 690;
        Height = 600;
        MinWidth = 590;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Paint("#FFF9FC");
        Foreground = Paint("#51465F");
        FontSize = UiTypography.FromPoints(11.75);

        var root = new Grid { Margin = new Thickness(22, 18, 22, 18), MaxWidth = 1280 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TextBlock
        {
            Text = "⚙  MoChi Todo 设置", Foreground = Paint("#51465F"), FontSize = UiTypography.FromPoints(18.5),
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16)
        });

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var navigation = new StackPanel { Margin = new Thickness(10, 13, 10, 10) };
        string[] names = ["✦  常规", "◷  任务与提醒", "♡  图片与一言", "◐  外观", "▣  数据与同步"];
        for (int index = 0; index < names.Length; index++)
        {
            int section = index;
            var button = Button(names[index], "#FFFFFF", "#725D80");
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(0, 0, 0, 7);
            button.Click += (_, _) => ShowSection(section);
            sections[index] = button;
            navigation.Children.Add(button);
        }
        body.Children.Add(Card(navigation));

        pageScroll = new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(18, 17, 18, 15), FocusVisualStyle = null
        };
        var mainCard = Card(pageScroll);
        Grid.SetColumn(mainCard, 2);
        body.Children.Add(mainCard);

        var close = Button("完成", "#E7A8C8", "#FFFFFF");
        close.IsCancel = true;
        close.Width = 90;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 13, 0, 0);
        close.Click += (_, _) => Close();
        Grid.SetRow(close, 2);
        root.Children.Add(close);
        Content = root;
        if (cloudSync is { } scheduleCloud)
        {
            Loaded += (_, _) => scheduleCloud.StateChanged += ScheduleStateChanged;
            Closed += (_, _) => scheduleCloud.StateChanged -= ScheduleStateChanged;
        }
        Closing += (_, _) => finishBannerEdit?.Invoke();
        ShowSection(0);
    }

    private void ShowSection(int section)
    {
        if (selectedSection != section)
        {
            finishBannerEdit?.Invoke();
            pageScroll.ScrollToTop();
        }
        finishBannerEdit = null;
        scheduleSummary = null;
        selectedSection = section;
        rendering = true;
        content.Children.Clear();
        for (int i = 0; i < sections.Length; i++)
        {
            sections[i].Background = Paint(i == section ? "#F9E9F2" : "#FFFFFF");
            sections[i].Foreground = Paint(i == section ? "#B6658B" : "#725D80");
        }
        switch (section)
        {
            case 0: RenderGeneral(); break;
            case 1: RenderTaskSettings(); break;
            case 2: RenderMedia(); break;
            case 3: RenderAppearance(); break;
            case 4: RenderData(); break;
        }
        rendering = false;
    }

    private void ScheduleStateChanged() =>
        Dispatcher.BeginInvoke(RefreshScheduleSummary, System.Windows.Threading.DispatcherPriority.Background);

    private void RenderGeneral()
    {
        Heading("常规");
        GroupHeading("启动与窗口");
        var startup = Check("开机时启动 MoChi Todo", StartupRegistration.IsEnabled());
        startup.Checked += (_, _) => ChangeStartup(true);
        startup.Unchecked += (_, _) => ChangeStartup(false);
        content.Children.Add(startup);
        var close = Check("关闭窗口时收进托盘", settings.State.CloseToTray);
        close.Checked += (_, _) => ChangeSettings(s => s.CloseToTray = true);
        close.Unchecked += (_, _) => ChangeSettings(s => s.CloseToTray = false);
        content.Children.Add(close);
        var topmost = Check("窗口置顶", settings.State.AlwaysOnTop);
        topmost.Checked += (_, _) => ChangeSettings(s => s.AlwaysOnTop = true, true);
        topmost.Unchecked += (_, _) => ChangeSettings(s => s.AlwaysOnTop = false, true);
        content.Children.Add(topmost);
        var remember = Check("记住窗口位置与大小", settings.State.RememberWindowBounds);
        remember.Checked += (_, _) => ChangeSettings(s => s.RememberWindowBounds = true);
        remember.Unchecked += (_, _) => ChangeSettings(s => s.RememberWindowBounds = false);
        content.Children.Add(remember);
        GroupHeading("任务视图");
        var compact = Check("紧凑模式", settings.State.CompactMode);
        compact.Checked += (_, _) => ChangeSettings(s => s.CompactMode = true, true);
        compact.Unchecked += (_, _) => ChangeSettings(s => s.CompactMode = false, true);
        content.Children.Add(compact);
        content.Children.Add(Row("默认任务视图", TextChoice(
            [new("全部", "all"), new("今天与逾期", "agenda"), new("待办", "pending"), new("今日聚焦", "focus")],
            settings.State.DefaultTaskView,
            value => ChangeSettings(s => s.DefaultTaskView = value))));
        GroupHeading("快捷键");
        RenderShortcut();
        if(main!=null)
        {
            var extra=Button("桌面、主题与快捷键…", "#F6F0FB", "#725D80");
            extra.HorizontalAlignment=HorizontalAlignment.Left;
            extra.Click+=(_,_)=>main.EditViewerKeys(this);
            content.Children.Add(extra);
        }
    }

    private void RenderAppearance()
    {
        Heading("外观");
        GroupHeading("一键主题");
        content.Children.Add(Row("明暗模式", TextChoice([("浅色", "light"), ("深色", "dark"), ("跟随 Windows", "system")],
            settings.State.Brightness, value => ChangeSettings(s => s.Brightness = value, true))));
        var themes = new System.Windows.Controls.Primitives.UniformGrid
        { Columns = 2, Margin = new Thickness(-3, 0, -3, 8) };
        themes.SizeChanged += (_, e) => themes.Columns = e.NewSize.Width switch
        {
            >= 900 => 4,
            >= 680 => 3,
            _ => 2
        };
        foreach (var preset in ThemeManager.Presets)
        {
            bool selected = settings.State.ThemeKey == preset.Key;
            var button = Button("", "#FFFFFF", "#51465F");
            button.MinHeight = 54;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(10, 8, 10, 8);
            button.Margin = new Thickness(3, 0, 3, 6);
            button.BorderThickness = new Thickness(selected ? 2 : 1);
            button.BorderBrush = selected ? Paint("#D987AE") : Paint("#E9DDEB");
            button.ToolTip = $"{preset.Name} · {preset.Description}";
            AutomationProperties.SetName(button, preset.Name);
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = selected ? $"{preset.Name}  ✓" : preset.Name,
                Foreground = Paint("#51465F"), FontWeight = FontWeights.SemiBold
            });
            var swatches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var (key, _) in preset.Swatches(false))
            {
                var swatch = new Border
                {
                    Width = 20, Height = 8, Margin = new Thickness(0, 0, 4, 0),
                    CornerRadius = new CornerRadius(5)
                };
                swatch.SetResourceReference(Border.BackgroundProperty, key);
                swatches.Children.Add(swatch);
            }
            panel.Children.Add(swatches);
            button.Content = panel;
            button.Click += (_, _) =>
            {
                ChangeSettings(s => s.ThemeKey = preset.Key, true);
                ShowSection(selectedSection);
            };
            themes.Children.Add(button);
        }
        content.Children.Add(themes);
        GroupHeading("窗口显示");
        content.Children.Add(Row("窗口透明度", Choice(
            Enumerable.Range(10, 11).Select(level => ($"{level * 5}%", level * 5)).ToArray(),
            settings.State.WindowOpacityPercent,
            value => ChangeSettings(s => s.WindowOpacityPercent = value, true))));
        content.Children.Add(Row("界面与字体大小", Choice(
            AppSettings.InterfaceScaleOptions.Select(percent => ($"{percent}%", percent)).ToArray(),
            settings.State.InterfaceScalePercent,
            value => ChangeSettings(s => s.InterfaceScalePercent = value, true))));
        content.Children.Add(Row("横幅高度", BannerHeightChoice()));
    }

    private StackPanel BannerHeightChoice()
    {
        string range = $"{AppSettings.MinBannerHeight}–{AppSettings.MaxBannerHeight}";
        var box = new ComboBox
        {
            ItemsSource = AppSettings.BannerHeightPresets, IsEditable = true, IsTextSearchEnabled = false,
            Width = 150, Height = 29, MaxDropDownHeight = 240, HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = $"选择预设，或输入 {range} 的整数后按回车"
        };
        AutomationProperties.SetName(box, "横幅高度");
        AutomationProperties.SetHelpText(box, (string)box.ToolTip);
        if (AppSettings.BannerHeightPresets.Contains(settings.State.BannerHeight))
            box.SelectedItem = settings.State.BannerHeight;
        else
            box.Text = settings.State.BannerHeight.ToString(CultureInfo.InvariantCulture);
        var error = Description($"请输入 {range} 的整数");
        error.Visibility = Visibility.Collapsed;
        void Save(int height)
        {
            error.Visibility = Visibility.Collapsed;
            if (settings.State.BannerHeight != height)
                ChangeSettings(s => s.BannerHeight = height, true);
        }
        void Commit()
        {
            if (int.TryParse(box.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int height) &&
                height is >= AppSettings.MinBannerHeight and <= AppSettings.MaxBannerHeight)
            {
                box.Text = height.ToString(CultureInfo.InvariantCulture);
                Save(height);
            }
            else error.Visibility = Visibility.Visible;
        }
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is int preset) Save(preset); };
        box.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false && !box.IsDropDownOpen) Commit(); };
        box.PreviewKeyDown += (_, e) =>
        {
            if (box.IsDropDownOpen) return;
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape)
            {
                box.Text = settings.State.BannerHeight.ToString(CultureInfo.InvariantCulture);
                error.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        };
        finishBannerEdit = Commit;
        var panel = new StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(error);
        return panel;
    }

    private void RenderData()
    {
        Heading("数据与同步");
        GroupHeading("账号与设备");
        content.Children.Add(new CloudAccountCard(cloudSync) { Margin = new Thickness(0, 0, 0, 8) });
        var syncActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var cloud = Button(cloudSync?.IsConfigured == true ? "管理云同步…" : "账号云同步…", "#F6F0FB", "#725D80");
        cloud.Margin = new Thickness(0, 0, 7, 5);
        cloud.Click += async (_, _) =>
        {
            if (main is null) return;
            await main.ShowCloudSyncAsync(this);
            cloud.Content = cloudSync?.IsConfigured == true ? "管理云同步…" : "账号云同步…";
        };
        syncActions.Children.Add(cloud);
        var sync = Button("手机同步…", "#F6F0FB", "#725D80");
        sync.Margin = new Thickness(0, 0, 0, 5);
        sync.Click += async (_, _) =>
        {
            if (main is null) return;
            sync.IsEnabled = false;
            try { await main.ShowPhoneSyncAsync(this); }
            finally { sync.IsEnabled = true; }
        };
        syncActions.Children.Add(sync);
        content.Children.Add(syncActions);

        RenderCloudSchedule();
        RenderSyncScope();
        RenderBackups();
        GroupHeading("手动导入与导出");
        var files = new WrapPanel();
        var export = Button("导出数据包…", "#F6F0FB", "#725D80");
        export.Margin = new Thickness(0, 0, 7, 5);
        export.Click += (_, _) => main?.ExportData(this);
        files.Children.Add(export);
        var import = Button("导入数据包…", "#F9E9F2", "#B6658B");
        import.Margin = new Thickness(0, 0, 7, 5);
        import.Click += async (_, _) => { if (main is not null) await main.ImportDataAsync(this); };
        files.Children.Add(import);
        files.Children.Add(FolderButton("打开数据文件夹", dataRoot));
        content.Children.Add(files);
        RenderStorage();
    }

    private Button FolderButton(string label, string path)
    {
        var folder = Button(label, "#FFFFFF", "#725D80");
        folder.BorderBrush = Paint("#EAE4F8");
        folder.BorderThickness = new Thickness(1);
        folder.Margin = new Thickness(0, 0, 0, 5);
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch (Exception ex) { Error($"{label}失败：{ex.Message}"); }
        };
        return folder;
    }

    private void ChangeStartup(bool enabled)
    {
        if (rendering) return;
        try { StartupRegistration.SetEnabled(enabled); }
        catch (Exception ex) { Error($"开机启动设置失败：{ex.Message}"); ShowSection(selectedSection); }
    }

    private void ChangeSettings(Action<AppSettings> change, bool appearance = false)
    {
        if (rendering) return;
        try
        {
            settings.Change(change);
            if (appearance) applyAppearance();
        }
        catch (Exception ex) { Error($"设置保存失败：{ex.Message}"); ShowSection(selectedSection); }
    }

    private void ChangePlaylist(Action<ImagePlaylistState> change)
    {
        if (rendering || playlists is null) return;
        try { playlists.Change(change); }
        catch (Exception ex) { Error($"图片设置保存失败：{ex.Message}"); ShowSection(selectedSection); }
    }

    private void Heading(string title)
    {
        content.Children.Add(new TextBlock
        {
            Text = title, FontSize = UiTypography.FromPoints(15.5), FontWeight = FontWeights.SemiBold,
            Foreground = Paint("#51465F"), Margin = new Thickness(0, 0, 0, 12)
        });
    }

    private void GroupHeading(string title, Button? action = null)
    {
        // The page title is the first child. Only separate groups from each other.
        if (content.Children.Count > 1)
            content.Children.Add(new Border
            {
                Height = 1, Background = Brushes.Gray, Opacity = 0.42,
                Margin = new Thickness(0, 4, 0, 12), SnapsToDevicePixels = true, IsHitTestVisible = false
            });
        var label = new TextBlock
        {
            Text = title, Foreground = Paint("#B6658B"), FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        FrameworkElement header = label;
        if (action is not null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(label);
            action.Margin = new Thickness(12, 0, 0, 0);
            row.Children.Add(action);
            header = row;
        }
        header.Margin = new Thickness(0, 2, 0, 8);
        content.Children.Add(header);
    }

    private static TextBlock Description(string text) => new()
    {
        Text = text, Foreground = Paint("#9C8EA4"), FontSize = UiTypography.FromPoints(10.25),
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 10)
    };

    private static CheckBox Check(string title, bool value) => new()
    {
        Content = title, IsChecked = value, FontWeight = FontWeights.SemiBold, Foreground = Paint("#51465F"),
        Margin = new Thickness(0, 0, 0, 12), VerticalContentAlignment = VerticalAlignment.Center
    };

    private static Grid Row(string title, UIElement control)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 120 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = title, Foreground = Paint("#725D80"),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    private static ComboBox IntervalChoice(int current, Action<int> change) => Choice(
        [new("30 分钟", 30), new("1 小时", 60), new("2 小时", 120),
            new("4 小时", 240), new("8 小时", 480)],
        current, change);

    private static ComboBox TextChoice((string Label, string Value)[] options,
        string current, Action<string> change)
    {
        var box = new ComboBox
        {
            Width = 150, Height = 29, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        foreach (var option in options)
            box.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Value });
        box.SelectedItem = box.Items.OfType<ComboBoxItem>()
            .First(item => (string)item.Tag == current);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem item) change((string)item.Tag);
        };
        return box;
    }

    private static ComboBox Choice((string Label, int Value)[] options, int current,
        Action<int> change)
    {
        var box = new ComboBox
        {
            Width = 150, Height = 29, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        foreach (var option in options)
            box.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Value });
        box.SelectedItem = box.Items.OfType<ComboBoxItem>()
            .First(item => (int)item.Tag == current);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem item) change((int)item.Tag);
        };
        return box;
    }

    private static Border Card(UIElement child) => new()
    {
        Background = Paint("#FFFFFF"), BorderBrush = Paint("#F2E6F0"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(19),
        Child = child
    };

    private static Button Button(string text, string background, string foreground)
    {
        return new Button
        {
            Content = text, Background = Paint(background), Foreground = foreground == "#FFFFFF" ? ThemeManager.OnAccent() : Paint(foreground),
            BorderThickness = new Thickness(0), Padding = new Thickness(13, 8, 13, 8),
            Cursor = System.Windows.Input.Cursors.Hand, FontWeight = FontWeights.SemiBold,
            Style = (Style)Application.Current.FindResource("MoChiDialogButton")
        };
    }

    private void Error(string message) => MessageBox.Show(this, message, "MoChi Todo",
        MessageBoxButton.OK, MessageBoxImage.Error);

    private static SolidColorBrush Paint(string hex) =>
        ThemeManager.Brush(hex);
}
