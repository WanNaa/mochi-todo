using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using MoChiTodo;

internal static class SettingsScenarios
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static double TextContrast(Color foreground, Color background)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        double ink = Luminance(foreground), surface = Luminance(background);
        return (Math.Max(ink, surface) + .05) / (Math.Min(ink, surface) + .05);
    }

    internal static void CheckEditFooter()
    {
        var dialog = new EditDialog("测试待办", new DateOnly(2026, 12, 14), "custom", 3, "备注", "");
        var layout = (Grid)dialog.Content;
        var scroll = layout.Children.OfType<ScrollViewer>().Single();
        var actions = layout.Children.OfType<StackPanel>().Single();
        var buttons = actions.Children.OfType<Button>().ToArray();
        Check(buttons.Select(b => b.Content).SequenceEqual(new[] { "取消", "保存" }), "Edit dialog footer actions");
        foreach (double font in new[] { 16d, 21d })
        foreach (double height in new[] { 510d, 320d })
        {
            layout.SetValue(TextBlock.FontSizeProperty, font);
            var size = new Size(414, height);
            layout.Measure(size); layout.Arrange(new Rect(size)); layout.UpdateLayout();
            Rect Bounds(FrameworkElement child) => child.TransformToAncestor(layout).TransformBounds(new Rect(child.RenderSize));
            var initial = buttons.Select(Bounds).ToArray();
            foreach (var button in buttons)
            {
                var bounds = Bounds(button);
                Check(bounds.Top >= Bounds(scroll).Bottom + 12 && bounds.Bottom <= layout.ActualHeight &&
                    bounds.Left >= 0 && bounds.Right <= layout.ActualWidth && bounds.Height >= 32,
                    $"Full edit action fits at height {height}, font {font}");
                var hit = VisualTreeHelper.HitTest(layout,
                    new Point(bounds.Left + bounds.Width / 2, bounds.Bottom - 3))?.VisualHit;
                Check(hit != null && (hit == button || button.IsAncestorOf(hit)),
                    "Edit action is unobstructed near its bottom edge");
            }
            if (height == 320) Check(scroll.ScrollableHeight > 0, "Short edit dialog can scroll through fields");
            scroll.ScrollToEnd(); layout.UpdateLayout();
            Check(initial.SequenceEqual(buttons.Select(Bounds)), "Scrolling the form keeps both edit actions in place");
            scroll.ScrollToTop(); layout.UpdateLayout();
        }
        dialog.Close();
    }

    internal static void CheckDatePickerAgenda()
    {
        var first = new DateTime(2026, 11, 27);
        var nextMonth = new DateTime(2026, 12, 17);
        var agenda = (CalendarDayAgenda)Application.Current.FindResource("PickerDayAgenda");
        void SetTasks(params TodoTask[] tasks) => agenda.Update(tasks.ToLookup(t => t.PlannedDate!.Value));
        var sample = new TodoTask { Text = "示例待办", PlannedDate = DateOnly.FromDateTime(first) };
        SetTasks(sample, new TodoTask { Text = "第二项", PlannedDate = sample.PlannedDate },
            new TodoTask { Text = "跨月", PlannedDate = DateOnly.FromDateTime(nextMonth) });
        var picker = new DatePicker { DisplayDate = first };
        using var source = new HwndSource(new HwndSourceParameters("DatePickerAgenda")
            { Width = 180, Height = 36, WindowStyle = 0, ParentWindow = new IntPtr(-3) });
        source.RootVisual = picker;
        picker.Measure(new Size(180,36)); picker.Arrange(new Rect(0,0,180,36)); picker.UpdateLayout();
        picker.ApplyTemplate();
        var popup = (System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup",picker);
        var calendar = (Calendar)popup.Child;
        void Layout()
        {
            calendar.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            calendar.Arrange(new Rect(new Point(),calendar.DesiredSize)); calendar.UpdateLayout();
        }
        IEnumerable<DependencyObject> Visuals(DependencyObject parent)
        {
            yield return parent;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                foreach (var child in Visuals(VisualTreeHelper.GetChild(parent,i))) yield return child;
        }
        System.Windows.Controls.Primitives.CalendarDayButton Cell(DateTime date) =>
            Visuals(calendar).OfType<System.Windows.Controls.Primitives.CalendarDayButton>().Single(b => Equals(b.DataContext,date));
        Border Badge(DependencyObject cell) => Visuals(cell).OfType<Border>().Single(b => b.Name == "Badge");
        Rect Bounds(FrameworkElement part, FrameworkElement parent) =>
            part.TransformToAncestor(parent).TransformBounds(new Rect(part.RenderSize));
        Layout();
        var marked = Cell(first);
        var dayLabel = Visuals(marked).OfType<TextBlock>().Single(t => t.Text == "27");
        Check(marked.Tag is CalendarDaySummary { Badge:"2" } && marked.ToolTip is string hint &&
            hint.Contains("示例待办") && hint.Contains("第二项") && Badge(marked).Visibility == Visibility.Visible,
            "Date picker marks scheduled tasks and lists their titles");
        Check(Cell(first.AddDays(-1)).Tag is null && Badge(Cell(first.AddDays(-1))).Visibility == Visibility.Collapsed,
            "Empty days reserve no badge space");
        picker.SelectedDate = first;
        Layout();
        Check(marked.IsSelected && Badge(marked).Visibility == Visibility.Visible, "Selected day retains its badge");
        SetTasks();
        Layout();
        var centered = Bounds(dayLabel, marked);
        Check(Math.Abs(centered.Left + centered.Width / 2 - marked.ActualWidth / 2) <= 1 &&
            Math.Abs(centered.Top + centered.Height / 2 - marked.ActualHeight / 2) <= 1, "Day numeral stays centered");
        foreach (int count in new[] { 1, 12, 100 })
        {
            SetTasks(Enumerable.Repeat(sample,count).ToArray());
            Layout();
            var badge = Bounds(Badge(marked), marked);
            Check(marked.Tag is CalendarDaySummary summary && summary.Badge == (count > 99 ? "99+" : count.ToString()) &&
                Bounds(dayLabel, marked) == centered && !badge.IntersectsWith(centered) &&
                badge.Top >= -0.5 && badge.Top <= 2 && Math.Abs(marked.ActualWidth - badge.Right) <= 2,
                $"Count {count} fits in the top-right corner without moving or covering the day");
        }
        var frame = calendar.RenderSize;
        var header = Visuals(calendar).OfType<Button>().Single(b => b.Name == "PART_HeaderButton");
        var headerBounds = Bounds(header, calendar);
        Check(frame.Width >= 330 && frame.Height >= 320 && marked.ActualWidth >= 40 && marked.ActualHeight >= 40,
            "Date picker has room for both date and corner badge");
        foreach (var mode in new[] { CalendarMode.Year, CalendarMode.Decade })
        {
            header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            var cells = Visuals(calendar).OfType<System.Windows.Controls.Primitives.CalendarButton>()
                .Where(b => b.Visibility == Visibility.Visible).ToArray();
            Check(calendar.DisplayMode == mode && calendar.RenderSize == frame && Bounds(header,calendar) == headerBounds &&
                cells.Length == 12 && cells.All(b => b.ActualWidth >= 64 && b.ActualHeight >= 64),
                $"Stable frame, header and spacious cells in {mode} view");
        }
        calendar.DisplayMode = CalendarMode.Month;
        Layout();
        Check(calendar.RenderSize == frame && Cell(first).IsSelected, "Day view retains size and selected date on return");
        SetTasks(sample, new TodoTask { Text = "跨月", PlannedDate = DateOnly.FromDateTime(nextMonth) });
        calendar.DisplayDate = nextMonth;
        Layout();
        Check(Cell(nextMonth).Tag is CalendarDaySummary { Badge:"1" }, "Navigation refreshes recycled day cells");
        SetTasks(sample);
        Layout();
        Check(Cell(nextMonth).Tag is null && Badge(Cell(nextMonth)).Visibility == Visibility.Collapsed,
            "A removed or rescheduled task clears the old badge");
        SetTasks();
    }

    internal static void CheckViews()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "Mochi-settings-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var store = new AppSettingsStore(scratch);
            var dialog = new SettingsDialog(store, new ImagePlaylistStore(scratch), new MediaHistoryStore(scratch),
                () => new(), () => ThemeManager.Apply(store.State.ThemeKey, store.State.Brightness), scratch, null);
            var root = (Grid)dialog.Content;
            IEnumerable<DependencyObject> Children(DependencyObject current)
            {
                yield return current;
                foreach (var child in LogicalTreeHelper.GetChildren(current).OfType<DependencyObject>())
                    foreach (var nested in Children(child)) yield return nested;
            }
            var names = new[] { "常规", "任务与提醒", "图片与一言", "外观", "数据与同步" };
            foreach (string name in names)
            {
                var tab = Children(root).OfType<Button>().Single(b => b.Content is string t && t.EndsWith("  " + name));
                tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                root.Measure(new Size(560,445)); root.Arrange(new Rect(0,0,560,445)); root.UpdateLayout();
                var pageTitle = Children(root).OfType<TextBlock>().Single(t => t.Text == name);
                var page = (StackPanel)pageTitle.Parent;
                var rules = page.Children.OfType<Border>().Where(b => b.Height == 1).ToArray();
                int expectedRules = name switch { "外观" => 1, "数据与同步" => 4, _ => 2 };
                Check(rules.Length == expectedRules && rules.All(b => b.ActualWidth >= page.ActualWidth - 1 &&
                    b.Background == Brushes.Gray && b.Opacity is > 0 and < 1), "Section dividers on " + name);
                Check(tab.ActualWidth > 90 && tab.ActualHeight >= 26, "Settings sidebar geometry " + name);
                if (name == "数据与同步")
                {
                    ComboBox CloudClock() => Children(root).OfType<ComboBox>().Single(c =>
                        System.Windows.Automation.AutomationProperties.GetName(c) == "账号云同步时间");
                    var clock = CloudClock();
                    var clockOptions = clock.Items.Cast<ComboBoxItem>().ToArray();
                    Check(Equals(((ComboBoxItem)clock.SelectedItem).Tag, 720) &&
                        clockOptions.Select(i => i.Tag).OfType<int>().SequenceEqual(new[] { 360, 480, 540, 720, 900, 1080, 1260, 1380, -1 }) &&
                        Equals(clockOptions[^1].Content, "自定义时间…"), "Cloud clock defaults to noon and exposes presets and manual mode");
                    clock.SelectedItem = clockOptions.Single(i => Equals(i.Tag, 1080));
                    Check(new AppSettingsStore(scratch).State.CloudSyncMinute == 1080, "Cloud time preset persists");
                    store.Change(s => s.SetCloudSyncTime(12 * 60 + 37, DateTime.Now));
                    ComboBox CleanupPicker() => Children(root).OfType<ComboBox>().Single(c =>
                        System.Windows.Automation.AutomationProperties.GetName(c) == "自动清理历史图片频率");
                    var picker = CleanupPicker();
                    var options = picker.Items.Cast<ComboBoxItem>().ToArray();
                    Check(Equals(((ComboBoxItem)picker.SelectedItem).Tag, 7) &&
                        options.Select(i => i.Tag).OfType<int>().SequenceEqual(new[] { 0, 1, 3, 7, 14, 30, 60, 90 }) &&
                        Equals(options[^1].Content, "自定义…"), "Cleanup frequency layout offers weekly and additional selections");
                    picker.SelectedItem = options.Single(i => Equals(i.Tag, 30));
                    Check(new AppSettingsStore(scratch).State.ImageCleanupDays == 30 &&
                        new[] { "上次同步", "下次同步", "下次清理" }.All(label =>
                            Children(root).OfType<TextBlock>().Any(t => t.Text == label)),
                        "Choosing a preset saves a new next cleanup date");
                    store.Change(s => s.ScheduleImageCleanup(12, DateTimeOffset.UtcNow));
                    Children(root).OfType<Button>().Single(b => Equals(b.Content, "✦  常规")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(CloudClock().SelectedItem is ComboBoxItem { Tag: 757, Content: "每天 12:37" },
                        "Saved custom cloud sync time stays visible after reopening settings");
                    Check(CleanupPicker().SelectedItem is ComboBoxItem { Tag: 12, Content: "每 12 天" },
                        "Saved custom interval stays visible after returning to settings");
                }
                if (name == "图片与一言")
                {
                    foreach (int width in new[] { 590, 1050, 1920, 690 })
                    {
                        root.Measure(new Size(width,720)); root.Arrange(new Rect(0,0,width,720)); root.UpdateLayout();
                        var labels = Children(root).OfType<TextBlock>();
                        var player = labels.Single(t => t.Text == "图片播放").TranslatePoint(new Point(),root);
                        var catalog = labels.Single(t => t.Text == "在线图源").TranslatePoint(new Point(),root);
                        var quote = labels.Single(t => t.Text == "每日一言").TranslatePoint(new Point(),root);
                        var title = pageTitle.TranslatePoint(new Point(),root);
                        var lines = rules.Select(b => b.TranslatePoint(new Point(),root).Y).ToArray();
                        Check(Math.Abs(title.X-player.X)<1 && Math.Abs(player.X-catalog.X)<1 && Math.Abs(player.X-quote.X)<1 &&
                            title.Y < player.Y && player.Y < lines[0] && lines[0] < catalog.Y &&
                            catalog.Y < lines[1] && lines[1] < quote.Y, $"Media section alignment at {width}");
                        var add = Children(page).OfType<Button>().Single(b => Equals(b.Content,"＋ 添加图源"));
                        var addOrigin = add.TranslatePoint(new Point(),root);
                        Check(addOrigin.X > catalog.X && addOrigin.X + add.ActualWidth <= title.X + page.ActualWidth + 1,
                            "Add source stays beside its group heading");
                        var list = Children(root).OfType<ComboBox>().Single(c => c.Items.OfType<ComboBoxItem>().Any(i=>Equals(i.Content,"在线更新")));
                        var caption = labels.Single(t=>t.Text=="当前播放列表");
                        double labelRight = caption.TranslatePoint(new Point(caption.ActualWidth, 0), root).X;
                        double gap = list.TranslatePoint(new Point(), root).X - labelRight;
                        Check(gap >= 4 && gap <= 16, "Playlist picker remains beside its label");
                    }
                }
                if (name == "任务与提醒")
                {
                    var date = Children(root).OfType<ComboBox>().Single(b => b.Items.OfType<ComboBoxItem>().Any(i => Equals(i.Tag,"tomorrow")));
                    date.SelectedIndex = 2;
                    Check(new AppSettingsStore(scratch).State.DefaultDate == "tomorrow", "Visible choice persisted");
                }
                if (name == "外观")
                {
                    var label = Children(root).OfType<TextBlock>().Single(t => t.Text == "界面与字体大小");
                    var scale = Children(label.Parent).OfType<ComboBox>().Single();
                    var options = scale.Items.Cast<ComboBoxItem>().ToArray();
                    int[] expected = [70, 80, 90, 100, 110, 120, 130];
                    Check(options.Select(i => i.Content).SequenceEqual(expected.Select(p => $"{p}%")), "Scale percentage labels");
                    Check(Equals(((ComboBoxItem)scale.SelectedItem).Tag, 100), "Default interface scale");
                    foreach (int percent in expected)
                    {
                        scale.SelectedItem = options.Single(i => Equals(i.Tag, percent));
                        Check(new AppSettingsStore(scratch).State.InterfaceScalePercent == percent, $"Reload scale {percent}%");
                    }
                    ComboBox BannerPicker() => Children(root).OfType<ComboBox>().Single(c => c.IsEditable);
                    var banner = BannerPicker();
                    int[] presets = banner.Items.Cast<int>().ToArray();
                    Check(presets.Length > 3 && presets.SequenceEqual(presets.Distinct().Order()) &&
                        new[] { 195, 235, 275 }.All(presets.Contains), "Numeric presets keep the previous heights");
                    foreach (int height in presets)
                    {
                        banner.SelectedItem = height;
                        Check(banner.Text == height.ToString() && new AppSettingsStore(scratch).State.BannerHeight == height,
                            $"Apply and reload banner preset {height}");
                    }
                    banner.ApplyTemplate();
                    var editor = (TextBox)banner.Template.FindName("PART_EditableTextBox", banner);
                    Check(editor.Visibility == Visibility.Visible, "Banner allows typing in the numeric field");
                    using var keySource = new HwndSource(new HwndSourceParameters("Mochi-banner-keys") {
                        WindowStyle = 0, ParentWindow = new IntPtr(-3) });
                    void Press(Key key) => editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, key)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    editor.Text = "333";
                    Press(Key.Enter);
                    Check(new AppSettingsStore(scratch).State.BannerHeight == 333, "Commit custom banner height with Enter");
                    foreach (string invalid in new[] { "", "79", "601", "3.5", "abc" })
                    {
                        editor.Text = invalid;
                        Press(Key.Enter);
                        Check(new AppSettingsStore(scratch).State.BannerHeight == 333, "Reject invalid banner height " + invalid);
                    }
                    Press(Key.Escape);
                    Check(editor.Text == "333", "Escape restores last saved height");
                    editor.Text = "351";
                    Children(root).OfType<Button>().Single(b => Equals(b.Content, "✦  常规")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(BannerPicker().Text == "351" && new AppSettingsStore(scratch).State.BannerHeight == 351,
                        "Custom banner height survives a page change and settings reload");
                    Button ThemeButton(ThemePreset preset) => Children(root).OfType<Button>().Single(b =>
                        System.Windows.Automation.AutomationProperties.GetName(b) == preset.Name);
                    foreach (string mode in new[] { "dark", "light" })
                    {
                        var brightness = Children(root).OfType<ComboBox>().Single(box =>
                            box.Items.OfType<ComboBoxItem>().Any(item => Equals(item.Tag, "system")));
                        brightness.SelectedItem = brightness.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, mode));
                        foreach (var preset in ThemeManager.Presets)
                        {
                            var button = ThemeButton(preset);
                            var swatches = Children(button).OfType<Border>().Where(b => b.Width == 20).ToArray();
                            var expectedColors = preset.Swatches(mode == "dark").Select(s =>
                                (Color)ColorConverter.ConvertFromString(s.Color));
                            Check(swatches.Select(s => ((SolidColorBrush)s.Background).Color).SequenceEqual(expectedColors),
                                $"Visible theme swatches {preset.Key}/{mode}");
                            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            var saved = new AppSettingsStore(scratch).State;
                            Check(ThemeManager.Active.Key == preset.Key && saved.ThemeKey == preset.Key &&
                                saved.Brightness == mode && ThemeButton(preset).BorderThickness.Left == 2,
                                $"Apply and reload the selected theme {preset.Key}/{mode}");
                        }
                    }
                }
            }
            foreach (var preset in ThemeManager.Presets)
            {
                foreach (string mode in new[] { "dark", "light" })
                {
                    ThemeManager.Apply(preset.Key, mode);
                    var surface = ThemeManager.Brush("#FFFFFF").Color;
                    Check(mode == "dark" ? surface.R < 80 : surface.R > 220, "Surface brightness " + preset.Key);
                    var list = new ListBox { Style = (Style)Application.Current.FindResource(typeof(ListBox)) };
                    Check(list.Background is SolidColorBrush listBackground && listBackground.Color == surface,
                        $"List surface follows {preset.Key}/{mode}");
                    foreach (string foreground in new[] { "#51465F", "#9C8EA4", "#B6658B" })
                    foreach (string background in new[] { "#FFFFFF", "#F6F0FB", "#FFF9FC", "#F3F0FF" })
                        Check(TextContrast(ThemeManager.Brush(foreground).Color, ThemeManager.Brush(background).Color) >= 4.5,
                            $"Text contrast {preset.Key}/{mode} {foreground} on {background}");
                    Check(TextContrast(ThemeManager.OnAccent().Color, ThemeManager.Brush("#E7A8C8").Color) >= 4.5,
                        $"Button text contrast {preset.Key}/{mode}");
                }
            }
            ThemeManager.Apply("sakura", "system");
            ThemeManager.Apply("sakura");
            dialog.Close();
            using var first = new HwndSource(new HwndSourceParameters("Mochi-hotkey-test-a") { WindowStyle = 0, ParentWindow = new IntPtr(-3) });
            using var second = new HwndSource(new HwndSourceParameters("Mochi-hotkey-test-b") { WindowStyle = 0, ParentWindow = new IntPtr(-3) });
            var a = new QuickAddRegistration(); var b = new QuickAddRegistration();
            try
            {
                Check(a.Set(first.Handle,true,7,0x86) && b.Set(second.Handle,true,7,0x87), "Reserve two test shortcuts");
                Check(!a.Set(first.Handle,true,7,0x87) && !b.Set(second.Handle,true,7,0x86), "Collision preserves both current shortcuts");
                b.Set(second.Handle,false,0,0);
                Check(a.Set(first.Handle,true,7,0x87) && b.Set(second.Handle,true,7,0x86), "Freed binding can be reassigned");
            }
            finally { a.Set(first.Handle,false,0,0); b.Set(second.Handle,false,0,0); }
        }
        finally { Directory.Delete(scratch, true); }
    }

    internal static void CheckLibraryTabLayout()
    {
        foreach (var (page, title) in new[] { (MediaLibraryPage.ImageHistory, "图片历史"), (MediaLibraryPage.QuoteHistory, "一言历史"),
            (MediaLibraryPage.FavoriteImages, "图片收藏"), (MediaLibraryPage.FavoriteQuotes, "一言收藏") })
        {
            var target = new MediaLibraryDialog(() => new(), _ => true, null, page);
            var selected = (TabItem)((Grid)target.Content).Children.OfType<TabControl>().Single().SelectedItem;
            Check(selected.Header.ToString()!.StartsWith(title), "Open the requested library section " + title);
            target.Close();
        }
        var dialog = new MediaLibraryDialog(() => new(), _ => true, null);
        var root = (Grid)dialog.Content;
        var tabs = root.Children.OfType<TabControl>().Single();
        tabs.FontFamily = (FontFamily)Application.Current.FindResource("MoChiUiFont");
        tabs.FontSize = SystemFonts.MessageFontSize + UiTypography.FromPoints(2);
        var items = tabs.Items.Cast<TabItem>().ToArray();
        string[] names = ["图片历史", "一言历史", "图片收藏", "一言收藏", "屏蔽图片", "屏蔽一言"];
        int[] counts = [657, 506, 32, 6, 0, 0];
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(tabs).TransformBounds(new Rect(element.RenderSize));
        foreach (bool longCounts in new[] { false, true })
        foreach (int width in new[] { 650, 790, 1050 })
        {
            for (int i = 0; i < items.Length; i++)
                items[i].Header = $"{names[i]} {(longCounts ? 1234567 : counts[i])}";
            Rect[]? initial = null;
            for (int selected = 0; selected < items.Length; selected++)
            {
                tabs.SelectedIndex = selected;
                var size = new Size(width, 500);
                root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
                var headers = items.Select(item => Bounds((Border)item.Template.FindName("TabBody", item))).ToArray();
                var host = (ContentPresenter)tabs.Template.FindName("PART_SelectedContentHost", tabs);
                Check(ReferenceEquals(host.Content, items[selected].Content), "Expected library page is displayed");
                Check(headers.Max(h => h.Bottom) + 5 <= Bounds(host).Top, "Labels have space above library content");
                if (initial != null) Check(initial.SequenceEqual(headers), "Selecting a tab must not move the labels");
                initial = headers;
                for (int i = 0; i < headers.Length; i++)
                {
                    var h = headers[i];
                    Check(h.Width > 0 && h.Left >= 0 && h.Right <= tabs.ActualWidth + 0.5, "Full tab outline fits");
                    var text = (ContentPresenter)VisualTreeHelper.GetChild((Border)items[i].Template.FindName("TabBody", items[i]), 0);
                    Check(Bounds(text).Left >= h.Left + 4 && Bounds(text).Right <= h.Right - 4, "Label fits inside tab outline");
                    foreach (var next in headers.Skip(i + 1))
                        Check(next.Left >= h.Right + 3 || next.Top >= h.Bottom + 3, "Adjacent library labels have a gap");
                }
                if (width == 650 && longCounts) Check(headers.Last().Top > headers.First().Top, "Long counts wrap onto another row");
                if (!longCounts) Check(headers.Last().Top == headers.First().Top, "Typical counts fit in one row");
            }
        }
        dialog.Close();
    }

    internal static void CheckLibraryPaging()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "MoChi-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var history = new MediaHistoryStore(scratch);
            for (int i = 0; i < 25; i++) history.ImportLocalImage($"test {i}", [1, 2, 3, 4]);
            history.RecordSaying(new SayingCache { Text = "测试一言", Source = "测试" });
            var library = new MediaLibraryDialog(() => new(), _ => true, history, MediaLibraryPage.QuoteHistory);
            var tabs = ((Grid)library.Content).Children.OfType<TabControl>().Single();
            var page = (Grid)((TabItem)tabs.Items[0]).Content;
            var tiles = (WrapPanel)page.Children.OfType<ScrollViewer>().Single().Content;
            Check(tiles.Children.Count == 0, "Opening quotes must not read or construct image thumbnails");
            var quotes = (ListBox)((TabItem)tabs.Items[1]).Content;
            Check(quotes.Items.Count == 1 && quotes.Items[0] is HistoryQuote, "Quote rows are backed by records");

            tabs.SelectedIndex = 0;
            Check(tiles.Children.Count == 24, "Load only the current image page");
            var first = tiles.Children[0];
            var toolbar = page.Children.OfType<WrapPanel>().Single();
            var select = toolbar.Children.OfType<Button>().Single(b => Equals(b.Content, "全选本页"));
            select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var count = toolbar.Children.OfType<TextBlock>().Single();
            Check(count.Text == "已选 24 张" && ReferenceEquals(first, tiles.Children[0]), "Selection reuses visible thumbnails");
            var paging = page.Children.OfType<StackPanel>().Single();
            paging.Children.OfType<Button>().Single(b => Equals(b.Content, "下一页")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(tiles.Children.Count == 1 && count.Text == "已选 25 张", "Selection persists across history pages");
            library.Close();
        }
        finally { Directory.Delete(scratch, true); }
    }

    internal static void CheckLibraryThumbnails()
    {
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, new byte[192], 24);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        var preferences = new MediaPreferences { FavoriteAnime = Enumerable.Range(1, 32)
            .Select(i => new AnimeFavorite { MediaId = i, Title = $"Fixture {i}", ImageData = stream.ToArray() }).ToList() };
        var gallery = new MediaLibraryDialog(() => preferences, edit => { edit(preferences); return true; }, null, MediaLibraryPage.FavoriteImages)
        {
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -5000, Top = -5000
        };
        try
        {
            var tabs = ((Grid)gallery.Content).Children.OfType<TabControl>().Single();
            var scroll = (ScrollViewer)((TabItem)tabs.Items[2]).Content;
            var rows = (StackPanel)scroll.Content;
            Image Thumbnail(Border row)
            {
                var body = (DockPanel)((Grid)row.Child).Children[0];
                var preview = (Border)((Border)body.Children[0]).Child;
                return (Image)preview.Child;
            }
            var images = rows.Children.OfType<Border>().Select(Thumbnail).ToArray();
            Check(images.Length == preferences.FavoriteAnime.Count && images.All(image => image.Source is null),
                "Favorite rows render placeholders before decoding");
            gallery.Show();
            var frame = new System.Windows.Threading.DispatcherFrame();
            var deadline = DateTime.UtcNow.AddSeconds(4);
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) =>
            {
                if (images[0].Source is not null || DateTime.UtcNow >= deadline) frame.Continue = false;
            };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            timer.Stop();
            Check(images[0].Source is not null && images[^1].Source is null, "Thumbnails load only near the viewport");
            var survivingRow = rows.Children[1];
            var remove = ((Grid)((Border)rows.Children[0]).Child).Children.OfType<Button>().Single();
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(rows.Children.Count == 31 && ReferenceEquals(survivingRow, rows.Children[0]), "Unfavorite reuses the other rows");
            Console.WriteLine("Favorite thumbnails: asynchronous viewport loading and row reuse passed");
        }
        finally { gallery.Close(); }
    }

    internal static void CheckViewerImageSets()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "MoChi-viewer-sets-" + Guid.NewGuid().ToString("N"));
        const BindingFlags instanceMembers = BindingFlags.Instance | BindingFlags.NonPublic;
        var owner = new Window { ShowInTaskbar = false };
        var main = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        PlaylistImageViewer? viewer = null;
        try
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(
                System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
                    new byte[] { 255, 255, 255, 255 }, 4)));
            using var png = new MemoryStream();
            encoder.Save(png);
            byte[] bytes = png.ToArray();
            var history = new MediaHistoryStore(scratch);
            history.RecordAnime(new AnimeCache { MediaId = 102, Title = "屏蔽样例", ImageData = bytes });
            history.RecordAnime(new AnimeCache { MediaId = 106, Title = "较早收藏", ImageData = bytes });
            history.RecordAnime(new AnimeCache { MediaId = 107, Title = "最新屏蔽", ImageData = bytes });
            var local = history.ImportLocalImage("本地样例", bytes);
            var playlists = new ImagePlaylistStore(scratch);
            var prefs = new MediaPreferences
            {
                FavoriteAnime =
                [
                    new AnimeFavorite { MediaId = 106, Title = "较早收藏", SavedAt = DateTimeOffset.UnixEpoch.AddDays(1) },
                    new AnimeFavorite { MediaId = 104, Title = "独立收藏", ImageData = bytes, SavedAt = DateTimeOffset.UnixEpoch.AddDays(2) }
                ],
                BlockedAnime =
                [
                    new BlockedAnime { MediaId = 107, Title = "最新屏蔽" },
                    new BlockedAnime { MediaId = 102, Title = "屏蔽样例" }
                ]
            };
            typeof(MainWindow).GetField("mediaHistory", instanceMembers)!.SetValue(main, history);
            typeof(MainWindow).GetField("imagePlaylists", instanceMembers)!.SetValue(main, playlists);
            typeof(MainWindow).GetField("mediaPreferences", instanceMembers)!.SetValue(main, prefs);
            typeof(MainWindow).GetField("mediaPreferencesAvailable", instanceMembers)!.SetValue(main, true);

            HistoryImage[] entry = [new() { MediaId = 101, Title = "打开的图片" }, local,
                new() { MediaId = 109, Title = "下一张未审阅图片" }];
            Func<int, byte[]> read = _ => bytes;
            new WindowInteropHelper(owner).EnsureHandle();
            PlaylistImageViewer OpenViewer()
            {
                var window = (PlaylistImageViewer)Activator.CreateInstance(typeof(PlaylistImageViewer), instanceMembers, null,
                    new object?[] { owner, entry, 0, read, main, null }, null)!;
                window.ShowInTaskbar = false;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -5000;
                window.Top = -5000;
                window.Width = 960;
                window.Show();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                return window;
            }
            var selectedViewer = viewer = OpenViewer();
            T Part<T>(string name) => (T)selectedViewer.FindName(name);
            void Dispatch(Action action) => selectedViewer.Dispatcher.Invoke(action, System.Windows.Threading.DispatcherPriority.Background);
            void Select(string name) => Dispatch(() => Part<RadioButton>(name).IsChecked = true);
            void Press(string name) => Dispatch(() => Part<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            string Count() => Part<TextBlock>("total").Text;
            string Caption() => Part<TextBlock>("caption").Text;
            void WaitUntilDisplayed(HistoryImage item)
            {
                bool IsDisplayed() => Part<Image>("image").Source is not null && Caption().Contains(item.Title);
                if (IsDisplayed()) return;
                var frame = new System.Windows.Threading.DispatcherFrame();
                var deadline = DateTime.UtcNow.AddSeconds(5);
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (_, _) =>
                {
                    if (IsDisplayed() || DateTime.UtcNow >= deadline) frame.Continue = false;
                };
                timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                timer.Stop();
                Check(IsDisplayed(), $"The viewer displays the decoded bitmap for {item.Title}");
            }
            WaitUntilDisplayed(entry[0]);
            Check(Count() == "共 3 页" && Caption().Contains("打开的图片"),
                $"Viewer opens on its source playlist and index ({Count()}, {Caption()})");

            void Travel(int direction) => Dispatch(()=>typeof(PlaylistImageViewer).GetMethod("MoveTrail", instanceMembers)!.Invoke(selectedViewer,[direction]));
            Press("next"); WaitUntilDisplayed(local);
            Press("next"); WaitUntilDisplayed(entry[2]);
            Travel(-1); WaitUntilDisplayed(local);
            Travel(-1); WaitUntilDisplayed(entry[0]);
            Travel(1); WaitUntilDisplayed(local);
            Travel(-1); WaitUntilDisplayed(entry[0]);
            Console.WriteLine("Viewer multi-step back and forward passed");
            Select("allSet");
            Check(Count() == "共 7 页" && Part<RadioButton>("playlistSet").IsChecked == false &&
                Caption().Contains("打开的图片"), "All images adds available library entries and deduplicates the current playlist");
            var pageInput = Part<TextBox>("pageInput");
            var returnButton = Part<Button>("returnFromJump");
            Press("next");
            Press("lastPage");
            Check(Caption().Contains("独立收藏") && returnButton.IsEnabled && Equals(returnButton.ToolTip, "返回跳转前的第 2 页"),
                "Last page remembers the exact page it jumped from");
            Press("previous");
            Press("returnFromJump");
            Check(pageInput.Text == "2" && Caption().Contains(local.Title) && !returnButton.IsEnabled,
                "Returning after browsing the tail restores the original picture");
            Press("firstPage");
            Press("returnFromJump");
            Check(pageInput.Text == "2", "First page also remembers the original picture");
            Dispatch(() => pageInput.Text = "5");
            Press("confirm");
            Check(pageInput.Text == "5" && returnButton.IsEnabled, "Entering a page number enables return");
            Dispatch(() => pageInput.Text = "99");
            Press("confirm");
            Press("returnFromJump");
            Check(pageInput.Text == "2", "An invalid page does not overwrite the return location");
            Press("lastPage");
            Select("likedSet");
            Check(Count() == "共 2 页" && pageInput.Text == "2" && Caption().Contains("独立收藏") && !returnButton.IsEnabled,
                "Favorites open the newest saved picture at the last page, even without a history entry");
            Press("previous");
            Check(Caption().Contains("较早收藏"), "The previous favorite is the older save");
            Select("allSet");
            Check(Caption().Contains("较早收藏"), "All images retains a matching current picture");
            Select("likedSet");
            Check(Caption().Contains("独立收藏"), "Reentering favorites jumps to the newest save from an older favorite");
            Select("dislikedSet");
            Check(Count() == "共 2 页" && Part<TextBox>("pageInput").Text == "2" && Caption().Contains("最新屏蔽"),
                "Dislikes open the latest saved block at the last page");
            Press("previous");
            Check(Caption().Contains("屏蔽样例"), "The previous dislike is the older block");
            Select("reviewedSet");
            Check(Count() == "共 4 页" && Caption().Contains("屏蔽样例"), "Reviewed includes legacy reactions and retains the current image");
            Select("dislikedSet");
            Check(Caption().Contains("最新屏蔽"), "Reentering dislikes jumps to the newest block from an older dislike");
            Select("unreviewedSet");
            Check(Count() == "共 3 页" && Caption().Contains(entry[0].Title), "Unreviewed retains images seen in this viewer session");

            var frame = (Grid)viewer.Content;
            Rect Bounds(FrameworkElement part) =>
                part.TransformToAncestor(frame).TransformBounds(new Rect(part.RenderSize));
            var actions = Part<StackPanel>("viewerActions");
            var sets = Part<Border>("imageSetPanel");
            var folders = Part<Border>("artistFolderPanel");
            var viewport = Part<Grid>("imageViewport");
            viewer.UpdateLayout();
            Check(Bounds(sets).Left > Bounds(actions).Right && Bounds(sets).Top >= Bounds(viewport).Bottom - 1 &&
                Bounds(folders).Left > Bounds(sets).Right && Bounds(folders).Right <= frame.ActualWidth + 1 &&
                Math.Abs(viewport.ActualWidth - frame.ActualWidth) <= 1,
                "The folder panel sits to the right of categories and leaves the image viewport full width");
            Check(Math.Abs(Bounds(sets).Top - Bounds(Part<WrapPanel>("imageToolbar")).Top) <= 1 &&
                Math.Abs(Bounds(sets).Bottom - Bounds(Part<StackPanel>("pagination")).Bottom) <= 1 &&
                Bounds(sets).Top > Bounds(Part<TextBlock>("caption")).Bottom,
                "The category panel starts at the zoom controls below the caption and ends at the jump row");
            viewer.Width = 440;
            viewer.UpdateLayout();
            Check(Bounds(sets).Top > Bounds(actions).Bottom && Bounds(folders).Left > Bounds(sets).Right &&
                Bounds(folders).Right <= frame.ActualWidth + 1 &&
                Part<RadioButton>("unreviewedSet").IsChecked == true,
                "The category controls wrap below the footer and retain selection in a narrow window");
            viewer.Width = 960;
            viewer.UpdateLayout();
            Check(Bounds(sets).Left > Bounds(actions).Right && Part<RadioButton>("unreviewedSet").IsChecked == true,
                "Widening the viewer restores the side layout and retains selection");

            var caption = Part<TextBlock>("caption");
            double singleLineHeight = caption.ActualHeight;
            var updateCaption = typeof(PlaylistImageViewer).GetMethod("UpdateCaption", instanceMembers)!;
            updateCaption.Invoke(viewer, [new HistoryImage
            {
                MediaId = 205,
                Title = "魔王学院的不适任者～史上最强的魔王始祖，转生就读子孙们的学校～"
            }]);
            viewer.UpdateLayout();
            Check(caption.ActualWidth >= viewport.ActualWidth - 17 && Math.Abs(caption.ActualHeight - singleLineHeight) <= 1,
                "A long picture credit stays on one line when the viewer has space beyond the controls");
            viewer.Width = 440;
            viewer.UpdateLayout();
            Check(caption.ActualHeight > singleLineHeight && Bounds(caption).Right <= frame.ActualWidth + 1,
                "The picture credit wraps inside a narrow window");
            viewer.Width = 960;
            updateCaption.Invoke(viewer, [entry[0]]);

            Press("next");
            WaitUntilDisplayed(local);
            Press("next");
            WaitUntilDisplayed(entry[2]);
            Check(Count() == "共 3 页" && Part<TextBox>("pageInput").Text == "3" && Part<Button>("previous").IsEnabled,
                "Turning pages in Unreviewed keeps the page count and enables backtracking");
            Press("previous");
            WaitUntilDisplayed(local);
            Check(Part<TextBox>("pageInput").Text == "2", "Previous navigates back to a picture viewed in this session");

            var changed = (Action?)typeof(MainWindow).GetField("MediaPreferencesChanged", instanceMembers)!.GetValue(main);
            var newFavorite = new AnimeFavorite { MediaId = entry[2].MediaId, Title = entry[2].Title, SavedAt = DateTimeOffset.UtcNow };
            Dispatch(() =>
            {
                prefs.FavoriteAnime.Add(newFavorite);
                changed?.Invoke();
            });
            Select("likedSet");
            Check(Count() == "共 3 页" && Caption().Contains(entry[2].Title), "A new favorite appears immediately in Likes");
            Select("reviewedSet");
            Check(Count() == "共 4 页", "Images viewed and liked during this session stay out of Reviewed until close");
            Select("unreviewedSet");
            Check(Count() == "共 3 页" && entry.All(item => !history.HasViewedImage(item)) &&
                !File.Exists(Path.Combine(scratch, MediaHistoryStore.ViewedImagesFileName)),
                "Changing categories retains this session's pictures and leaves the review records unwritten");
            prefs.FavoriteAnime.Remove(newFavorite);
            Select("playlistSet");
            Check(Count() == "共 3 页", "Switching back restores the source playlist");

            var folderChoices = Part<StackPanel>("artistFolderChoices");
            RadioButton Folder(string name) => folderChoices.Children.OfType<RadioButton>().Single(row => Equals(row.ToolTip, name));
            Check(folderChoices.Children.Count == 2 && Folder("万老板").IsChecked != true, "Both built-in artist folders are available");
            var firstWlop = history.ImportArtistImage(ArtistImagePlaylist.Wlop, "WLOP 作品一", bytes);
            var secondWlop = history.ImportArtistImage(ArtistImagePlaylist.Wlop, "WLOP 作品二", bytes);
            Dispatch(() => Folder("WLOP").IsChecked = true);
            Check(Part<RadioButton>("playlistSet").IsChecked == false && Count() == "共 2 页" && Caption().Contains("WLOP 作品二"),
                "The WLOP folder selects its own image set and clears the category selection");
            WaitUntilDisplayed(secondWlop);
            Press("next");
            WaitUntilDisplayed(firstWlop);

            viewer.Dispatcher.BeginInvoke(new Action(() =>
            {
                var dialog = Application.Current.Windows.OfType<NameDialog>().Single();
                var fields = (StackPanel)dialog.Content;
                fields.Children.OfType<TextBox>().Single().Text = "新图集";
                fields.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Part<Button>("addArtistFolder").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var created = new ImagePlaylistStore(scratch).Artists.Single(folder => folder.Name == "新图集");
            Check(Folder(created.Name).IsChecked == true && Count() == "共 0 页" &&
                Directory.Exists(Path.Combine(scratch, "history-images", ArtistImagePlaylist.GroupName, created.Key)),
                "Creating a folder selects it, creates its directory, and persists it to the shared playlist store");
            Check(Folder(created.Name).ContextMenu?.Items.OfType<MenuItem>().Single().Header?.ToString() == "删除文件夹…" &&
                Folder("万老板").ContextMenu is null && Folder("WLOP").ContextMenu is null,
                "The delete context menu is available on user-created folders");
            Select("playlistSet");
            Check(Folder(created.Name).IsChecked == false && Count() == "共 3 页", "Returning to categories clears the folder selection");
            var menu = Part<Image>("image").ContextMenu;
            Check(menu.Items.OfType<MenuItem>().Select(entry => entry.Header.ToString()).SequenceEqual(
                new[] { "图片另存为…", "复制图片", "打开图片出处", "复制出处链接", "适合窗口", "实际大小" }),
                "The actual picture exposes the expected standard context menu actions");
            var credit = new HistoryImage { Title = "图:片", SourcePage = "https://wboss.huotan.net/p/ZvdVP6" };
            Check(PlaylistImageViewer.ImageSourceUri(credit)?.AbsoluteUri == credit.SourcePage &&
                PlaylistImageViewer.ImageSourceUri(new HistoryImage { SourcePage = "file:///C:/private.jpg" }) is null &&
                PlaylistImageViewer.ImageSourceUri(new HistoryImage { MediaId = 123 })?.AbsoluteUri == "https://anilist.co/anime/123",
                "The source menu and caption share valid web links and omit local paths");
            var save = PlaylistImageViewer.CreateImageSaveDialog(credit, bytes);
            Check(save.DefaultExt.TrimStart('.') == "png" && save.FileName == "图_片.png" && save.OverwritePrompt,
                $"Save As derives the safe default filename and detects the original format ({save.DefaultExt}, {save.FileName})");
            string saved = Path.Combine(scratch, save.FileName);
            File.WriteAllBytes(saved, [1, 2, 3]);
            PlaylistImageViewer.WriteImageFileAsync(saved, bytes).GetAwaiter().GetResult();
            Check(File.ReadAllBytes(saved).SequenceEqual(bytes) && !Directory.EnumerateFiles(scratch, ".mochi-image-*.tmp").Any(),
                "Save As preserves every original byte and cleans its write staging file");
            var pagesField = typeof(PlaylistImageViewer).GetField("pages", instanceMembers)!;
            var updatePager = typeof(PlaylistImageViewer).GetMethod("UpdatePager", instanceMembers)!;
            void DisplayPager(int count, int index, string percent)
            {
                var items = Enumerable.Range(1, count).Select(i => new ViewerImage(new HistoryImage { MediaId = i }, () => bytes));
                pagesField.SetValue(viewer, items.ToList());
                updatePager.Invoke(viewer, new object[] { index });
                Part<TextBox>("pageInput").Text = (index + 1).ToString();
                Part<TextBlock>("zoomPercent").Text = percent;
                viewer.UpdateLayout();
            }
            var fixedControls = new FrameworkElement[] { Part<Button>("zoomOut"), Part<TextBlock>("zoomPercent"),
                Part<Button>("zoomIn"), Part<Button>("refreshButton"), Part<Button>("firstPage"), Part<Button>("previous"),
                Part<StackPanel>("numbers"), Part<Button>("next"), Part<Button>("lastPage"), Part<TextBox>("pageInput"),
                Part<Button>("confirm"), Part<TextBlock>("total"), returnButton, folders };
            (double X, double Width)[] ColumnBounds() => fixedControls.Select(control => (Bounds(control).X, control.ActualWidth)).ToArray();
            DisplayPager(1399, 0, "100%");
            var firstColumns = ColumnBounds();
            DisplayPager(1399, 1398, "40%");
            Check(firstColumns.SequenceEqual(ColumnBounds()) &&
                Part<StackPanel>("numbers").Children.OfType<Button>().All(button => button.ActualWidth == 48),
                "Zoom and page controls keep their widths and horizontal positions when page labels grow to four digits");
            DisplayPager(2, 1, "400%");
            Check(firstColumns.SequenceEqual(ColumnBounds()), "Unused page slots and shorter total counts retain the same column positions");
            viewer.Width = 440;
            double originalPageFont = pageInput.FontSize;
            pageInput.FontSize = 20;
            DisplayPager(1287, 1286, "100%");
            var lastDigit = pageInput.GetRectFromCharacterIndex(3, trailingEdge: true);
            Check(pageInput.Text == "1287" && !lastDigit.IsEmpty && lastDigit.Right < pageInput.ActualWidth - pageInput.Padding.Right &&
                Bounds(returnButton).Right <= frame.ActualWidth + 1,
                "All four page digits and the return button fit in the narrow layout");
            pageInput.FontSize = originalPageFont;

            var unseen = history.ImportLocalImage("尚未打开的图片", bytes);
            Dispatch(selectedViewer.Close);
            viewer = null;
            Check(entry.All(new MediaHistoryStore(scratch).HasViewedImage) && prefs.FavoriteAnime.Count == 2 && prefs.BlockedAnime.Count == 2 &&
                DataTransfer.IncludedPaths(scratch).Contains(MediaHistoryStore.ViewedImagesFileName),
                "Closing batches the view records, which survive reload and are included in backups independently of feedback");

            selectedViewer = viewer = OpenViewer();
            Select("reviewedSet");
            Check(Count() == "共 9 页" && Caption().Contains(entry[0].Title), "Reopening lists the session's pictures in Reviewed");
            Select("unreviewedSet");
            Check(Count() == "共 1 页" && Caption().Contains(unseen.Title), "Reopening shows only the unseen picture in Unreviewed");
            WaitUntilDisplayed(unseen);

            // Supply the banner controls used by feedback without starting another application instance.
            foreach (string name in new[] { "AnimeBanner", "BannerSourceButton", "BannerSourceName", "PlaylistButton",
                "PreviousAnimeButton", "NextAnimeButton", "LastAnimeButton", "RefreshAnimeButton", "RefreshQuoteButton",
                "LikeAnimeButton", "DislikeAnimeButton", "LikeQuoteButton", "DislikeQuoteButton", "UndoAnimeButton",
                "UndoQuoteButton", "DislikeAnimeHeartPath", "DislikeAnimeCrackPath", "LikeAnimeHeartPath", "LikeQuoteHeartPath" })
            {
                var field = typeof(MainWindow).GetField(name, instanceMembers)!;
                field.SetValue(main, Activator.CreateInstance(field.FieldType));
            }
            typeof(System.Windows.Threading.DispatcherObject).GetField("_dispatcher", instanceMembers)!
                .SetValue(main, selectedViewer.Dispatcher);
            string preferencesPath = Path.Combine(scratch, "media-preferences.json");
            typeof(MainWindow).GetField("mediaPreferencesPath", instanceMembers)!.SetValue(main, preferencesPath);
            int published = 0;
            main.MediaPreferencesChanged += () => published++;
            var heart = Part<Button>("like");
            void PressHeart() => heart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatch(() =>
            {
                PressHeart();
                Check(main.ImageFeedbackSaving && heart.Content is true && heart.IsEnabled,
                    "Favorite state appears immediately and the heart remains enabled during saving");
                PressHeart();
                Check(heart.Content is false && heart.IsEnabled, "A second click immediately cancels a pending favorite");
                PressHeart();
                Check(heart.Content is true && !File.Exists(preferencesPath), "Rapid toggles repaint before touching disk");
            });
            var saveFrame = new System.Windows.Threading.DispatcherFrame();
            var saveDeadline = DateTime.UtcNow.AddSeconds(5);
            var saveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            saveTimer.Tick += (_, _) =>
            {
                if (!main.ImageFeedbackSaving || DateTime.UtcNow >= saveDeadline) saveFrame.Continue = false;
            };
            saveTimer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(saveFrame);
            saveTimer.Stop();
            Check(!main.ImageFeedbackSaving && published == 1 && heart.Content is true &&
                PictureCatalog.Read(preferencesPath).FavoriteAnime
                    .Single(favorite => favorite.MediaId == unseen.MediaId).ImageData.SequenceEqual(bytes),
                "Continuous favorite changes publish their final state once and keep the original bytes");
            Console.WriteLine("Viewer image categories, artist folders, and filtered navigation passed");
        }
        finally
        {
            viewer?.Close();
            owner.Close();
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
    }

    internal static async Task CheckData(string scratch, string project, string key, string email)
    {
        string root = Path.Combine(scratch, "versions", "data");
        Directory.CreateDirectory(root);
        var legacy = JsonSerializer.Deserialize<AppSettings>("{}")!;
        var day = new DateOnly(2026,1,5);
        var task = new TodoTask { Id = Guid.NewGuid(), Text = "sample" };
        legacy.ApplyTaskDefaults(task,day);
        Check(task.PlannedDate == null && task.ReminderAt == null && !legacy.DailyBackup, "Legacy defaults");
        var rules = new AppSettings { QuietHours = true, DefaultDate = "tomorrow", DefaultReminder = true, DefaultReminderMinute = 9*60+15 };
        Check(rules.IsQuiet(new(2026,1,5,22,0,0)) && rules.IsQuiet(new(2026,1,6,7,59,0)) &&
            !rules.IsQuiet(new(2026,1,6,8,0,0)) && !rules.IsQuiet(new(2026,1,5,21,59,0)), "Cross-midnight quiet boundaries");
        rules.ApplyTaskDefaults(task,day);
        Check(task.PlannedDate == day.AddDays(1) && task.ReminderAt?.Minute == 15, "Default date and alarm");
        var explicitTime = task.ReminderAt;
        rules.DefaultReminderMinute = 10;
        rules.ApplyTaskDefaults(task,day.AddDays(2));
        Check(task.ReminderAt == explicitTime && task.PlannedDate == day.AddDays(1), "Explicit values win");
        var undated = new TodoTask(); rules.ApplyTaskDefaults(undated,day,false);
        Check(undated.ReminderAt == null && undated.PlannedDate == null, "Explicit undated task");

        var history = new MediaHistoryStore(root);
        for (int i=1;i<=4;i++) history.RecordAnime(new AnimeCache { MediaId=i, Title="Image"+i, ImageData=[(byte)i,7,8] });
        var local = history.ImportLocalImage("import",[7,8,9,10]);
        var prefs = new MediaPreferences { FavoriteAnime = [new AnimeFavorite { MediaId=1, Title="Image1", ImageData=[1,7,8] }] };
        var list = new ImagePlaylistState { CustomLists=[new CustomImagePlaylist { Id=Guid.NewGuid(), Name="kept", ImageIds=[history.FindAnime(2,"Image2")!.Id] }] };
        var plan = PictureUsageSnapshot.Capture(root,history,list,prefs,history.FindAnime(3,"Image3")!.Id).Measure();
        Check(plan.Ids.SetEquals([history.FindAnime(4,"Image4")!.Id]) && plan.Reclaimable == 3 &&
            plan.Local == 4 && plan.Favorites == 3, "Cleanup protects favorites, playlist, current and imported files");
        history.DeleteImages(plan.Ids);
        Check(history.ReadImage(local).Length == 4 && history.HasShownOnlineAnime(4,"Image4") && history.HasShownOnlineImage([4,7,8]), "Cleanup preserves deduplication");

        DailyBackups.Update(root,3,day.AddDays(-1));
        Check(DataTransfer.Inspect(DailyBackups.List(root).Single()).Tasks.Count == 0, "Media-only backup before the first task");
        string tasksPath=Path.Combine(root,"tasks.json");
        File.WriteAllText(tasksPath,JsonSerializer.Serialize(new[] { task }));
        File.WriteAllText(Path.Combine(root,"media-preferences.json"), JsonSerializer.Serialize(prefs));
        DailyBackups.Update(root,3,day);
        var first = DailyBackups.List(root).First();
        Check(DataTransfer.Inspect(first) is { Favorites: 1, Tasks.Count: 1 }, "Backup counts and preview");
        File.SetLastWriteTimeUtc(tasksPath, DateTime.UtcNow.AddMinutes(-2));
        DailyBackups.Update(root,3,day.AddDays(1));
        Check(DailyBackups.List(root).Count == 2,"Unchanged content does not create another version");
        for (int i=1;i<=4;i++)
        {
            task.Text="day-"+i;File.WriteAllText(tasksPath, JsonSerializer.Serialize(new[] {task}));
            DailyBackups.Update(root,3,day.AddDays(i));
        }
        var versions=DailyBackups.List(root);
        Check(versions.Count == 3 && DataTransfer.Inspect(versions[1]).Tasks.Single().Text=="day-3","Rolling retention");
        string device=Path.Combine(root,"cloud-sync");
        Directory.CreateDirectory(device);File.WriteAllText(Path.Combine(device,"account.json"),"device-only");
        DataTransfer.Import(root,versions[1]);
        Check(JsonSerializer.Deserialize<List<TodoTask>>(File.ReadAllText(tasksPath))!.Single().Text=="day-3" &&
            File.Exists(Path.Combine(device,"paused")) && File.ReadAllText(Path.Combine(device,"account.json"))=="device-only","Restore preserves local account and pauses cloud");

        var items=new List<TodoTask> { task };
        var request=new PhoneTaskRequest([new(task.Id,null,null)]);
        Check(PhoneTaskSync.ApplyForScope(false,items,request,DateTimeOffset.Now,()=>throw new Exception()) == null, "Legacy phone protected");
        var paused=PhoneTaskSync.ApplyForScope(false,items,request with { SupportsScopes=true },DateTimeOffset.Now,()=>throw new Exception());
        Check(paused is {TasksPaused:true,Tasks.Count:0} && items.Count == 1,"Scope aware LAN pause leaves data unchanged");
        Check(PhoneTaskSync.ApplyForScope(true,items,request with { SupportsScopes=true, IncludeTasks=false },
            DateTimeOffset.Now,()=>throw new Exception())?.TasksPaused == true, "Scope re-enabled in flight preserves unsent phone edits");
        using var handler=new AccountStub();using var client=new HttpClient(handler);
        var cloud = new CloudSync(Path.Combine(scratch,"scope-account"),client) { TaskSyncEnabled=()=>false };
        await cloud.LoginAsync(project,key,email,"reset-password-for-test");
        await cloud.ExchangeLibraryAsync(cloud.Session!,new([],[]));
        bool refused=false;
        try { await cloud.ExchangeAsync([]); } catch (InvalidOperationException) { refused=true; }
        Check(refused && handler.TaskRequests==0 && handler.LibraryRequests==1,"Library-only cloud exchange skips task endpoint");
        Console.WriteLine("Settings pages, hotkey collision, quiet hours, defaults, storage, daily restore and sync scopes passed");
    }
}
