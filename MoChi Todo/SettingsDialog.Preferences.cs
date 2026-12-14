using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MoChiTodo;

public sealed partial class SettingsDialog
{
    private void Toggle(string title, bool value, Action<AppSettings, bool> save)
    {
        var box = Check(title, value);
        box.Click += (_, _) => ChangeSettings(s => save(s, box.IsChecked == true));
        content.Children.Add(box);
    }

    private void ClockField(string label, int minutes, Action<AppSettings,int> save)
    {
        var input = new TextBox { Width = 96, Height = 30, MaxLength = 5,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
        string Format(int value) => $"{value / 60:00}:{value % 60:00}";
        input.Text = Format(minutes);
        input.ToolTip = "24 小时制，例如 22:30";
        void Commit()
        {
            if (!TimeOnly.TryParseExact(input.Text.Trim(), new[] { "H:mm", "HH:mm" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                input.Text = Format(minutes);
                Error("请输入有效时间，例如 22:30。");
                return;
            }
            int next = time.Hour * 60 + time.Minute;
            if (next != minutes) ChangeSettings(s => save(s, next));
            minutes = next;
            input.Text = Format(minutes);
        }
        input.LostKeyboardFocus += (_, _) => Commit();
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        content.Children.Add(Row(label, input));
    }

    private void RenderTaskSettings()
    {
        var s = settings.State;
        Heading("任务与提醒");
        GroupHeading("新建待办");
        string[] names = main?.AvailableTaskLists ?? s.TaskLists.ToArray();
        var options = new[] { ("收件箱", "") }.Concat(names.Select(n => (n,n))).ToArray();
        content.Children.Add(Row("默认清单", TextChoice(options, main?.ResolvedDefaultList ?? (names.Contains(s.DefaultTaskList) ? s.DefaultTaskList : ""),
            v => ChangeSettings(x => x.DefaultTaskList = v))));
        content.Children.Add(Row("默认计划日期", TextChoice([("无日期","none"),("今天","today"),("明天","tomorrow")],
            s.DefaultDate, v => ChangeSettings(x => x.DefaultDate = v))));
        Toggle("为有计划日期的新待办设置提醒", s.DefaultReminder, (x,v) => x.DefaultReminder = v);
        ClockField("默认提醒时间", s.DefaultReminderMinute, (x,v) => x.DefaultReminderMinute = v);
        GroupHeading("通知偏好");
        Toggle("启用勿扰时段", s.QuietHours, (x,v) => x.QuietHours = v);
        ClockField("勿扰开始", s.QuietStart, (x,v) => x.QuietStart = v);
        ClockField("勿扰结束", s.QuietEnd, (x,v) => x.QuietEnd = v);
        Toggle("提醒声音", s.ReminderSound, (x,v) => x.ReminderSound = v);
        Toggle("通知显示任务正文", s.ShowReminderText, (x,v) => x.ShowReminderText = v);
        GroupHeading("待办卡片");
        content.Children.Add(Row("时间显示", TextChoice([("完整时间","full"),("简短时间","short"),("隐藏创建时间","hide")],
            s.CardTime, v => ChangeSettings(x => x.CardTime = v, true))));
    }

    private static string ShortcutName(uint mods, uint vk)
    {
        var parts = new List<string>();
        if ((mods & 2) != 0) parts.Add("Ctrl");
        if ((mods & 1) != 0) parts.Add("Alt");
        if ((mods & 4) != 0) parts.Add("Shift");
        if ((mods & 8) != 0) parts.Add("Win");
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        parts.Add(key == Key.Space ? "空格" : new KeyConverter().ConvertToString(key) ?? key.ToString());
        return string.Join(" + ", parts);
    }

    private void RenderShortcut()
    {
        var s = settings.State;
        var enable = Check("全局快速添加", s.QuickAddHotkey);
        content.Children.Add(enable);
        var record = Button(ShortcutName(s.HotkeyModifiers, s.HotkeyCode), "#F6F0FB", "#725D80");
        record.HorizontalAlignment = HorizontalAlignment.Left;
        content.Children.Add(Row("录制快捷键", record));
        var status = Description("");
        void ShowStatus(string text)
        {
            status.Text = text;
            status.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        ShowStatus(!s.QuickAddHotkey ? "快捷键已关闭" : main?.HotkeyActive == true ? "" : "注册失败，组合键可能已被占用，请重新录制。");
        content.Children.Add(status);
        bool recording = false;
        void Finish() { recording = false; record.Content = ShortcutName(s.HotkeyModifiers,s.HotkeyCode); }
        void Save(bool enabled, uint mods, uint code)
        {
            bool oldEnabled = s.QuickAddHotkey;
            uint oldMods = s.HotkeyModifiers, oldCode = s.HotkeyCode;
            if (main == null || !main.RegisterQuickAdd(enabled || recording, mods, code))
            {
                enable.IsChecked = oldEnabled;
                ShowStatus("组合键已被占用或由 Windows 保留，请换一个。");
                Finish();
                return;
            }
            if (!enabled) main.RegisterQuickAdd(false, mods, code);
            try { settings.Change(x => { x.QuickAddHotkey = enabled; x.HotkeyModifiers = mods; x.HotkeyCode = code; }); }
            catch (Exception ex)
            {
                main.RegisterQuickAdd(oldEnabled, oldMods, oldCode);
                enable.IsChecked = oldEnabled;
                Error(ex.Message);
            }
            Finish();
            ShowStatus(settings.State.QuickAddHotkey ? "" : "已保存 · 快捷键已关闭");
        }
        enable.Click += (_, _) => Save(enable.IsChecked == true, s.HotkeyModifiers, s.HotkeyCode);
        record.Click += (_, _) => { recording = true; record.Content = "请按组合键…"; ShowStatus("按 Ctrl、Alt 或 Win 加一个键，Esc 取消"); record.Focus(); };
        record.LostKeyboardFocus += (_, _) => { if (recording) { Finish(); ShowStatus("已取消录制"); } };
        record.PreviewKeyDown += (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { Finish(); ShowStatus("已取消录制"); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            uint mods = (uint)Keyboard.Modifiers;
            if ((mods & 11) == 0) { ShowStatus("请同时按住 Ctrl、Alt 或 Win"); return; }
            Save(s.QuickAddHotkey, mods, (uint)KeyInterop.VirtualKeyFromKey(key));
        };
    }

    private TextBlock[]? scheduleSummary;

    private void RefreshScheduleSummary()
    {
        if (scheduleSummary is null) return;
        var state = settings.State;
        string last = cloudSync?.LastSync is { } receipt ? receipt.At.ToLocalTime().ToString("M月d日 HH:mm") : "尚未同步";
        string sync = state.CloudSyncMinute < 0 ? "仅手动同步" :
            state.NextCloudSyncAt is { } next ? next.ToString("M月d日 HH:mm") : $"每天 {state.CloudSyncMinute / 60:00}:{state.CloudSyncMinute % 60:00}";
        string cleanup = state.ImageCleanupDays == 0 ? "已关闭" :
            state.NextImageCleanupAt is { } date ? date.ToLocalTime().ToString("M月d日 HH:mm") : $"每 {state.ImageCleanupDays} 天";
        scheduleSummary[0].Text = last;
        scheduleSummary[1].Text = sync;
        scheduleSummary[2].Text = cleanup;
    }

    private void RenderCloudSchedule()
    {
        string Format(int minute) => $"{minute / 60:00}:{minute % 60:00}";
        var choices = new[] { 6, 8, 9, 12, 15, 18, 21, 23 }.Select(hour =>
            ($"每天 {Format(hour * 60)}", hour * 60)).Append(("仅手动同步", -1)).ToArray();
        string[] timeFormats = ["H:mm", "HH:mm"];
        bool ParseTime(string text, out TimeOnly time) => TimeOnly.TryParseExact(text, timeFormats,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
        var picker = ImageIntervalPicker.CreatePreset(this, "账号云同步时间", choices, "自定义时间…",
            value => $"每天 {Format(value)}", () => settings.State.CloudSyncMinute, minute =>
            {
                if (settings.State.CloudSyncMinute == minute) return;
                ChangeSettings(s => s.SetCloudSyncTime(minute, DateTime.Now));
                main?.CloudScheduleChanged();
                RefreshScheduleSummary();
            }, current =>
            {
                string? text = NameDialog.Ask(this, "自定义云同步时间",
                    Format(current >= 0 ? current : AppSettings.DefaultCloudSyncMinute),
                    "每天同步时间（24 小时制）", maxLength: 5, validate: value => ParseTime(value, out _));
                return text is not null && ParseTime(text, out var time) ? time.Hour * 60 + time.Minute : null;
            });
        picker.Width = 150;
        picker.Height = 29;
        content.Children.Add(Row("账号云同步时间", picker));
        string[] labels = ["上次同步", "下次同步", "下次清理"];
        scheduleSummary = labels.Select(label =>
        {
            var value = new TextBlock { Foreground = Paint("#51465F"), TextWrapping = TextWrapping.Wrap };
            var row = Row(label, value);
            row.Margin = new Thickness(0, 0, 0, 5);
            content.Children.Add(row);
            return value;
        }).ToArray();
        RefreshScheduleSummary();
    }

    private void RenderSyncScope()
    {
        GroupHeading("本机同步范围");
        Toggle("待办与任务清单", settings.State.SyncTasks, (s,v) => s.SyncTasks = v);
        Toggle("收藏与播放列表", settings.State.SyncLibrary, (s,v) => s.SyncLibrary = v);
    }

    private void RenderBackups()
    {
        GroupHeading("自动备份与恢复");
        var enabled = Check("有改动时自动备份", settings.State.DailyBackup);
        content.Children.Add(enabled);
        enabled.Click += async (_, _) =>
        {
            ChangeSettings(s => s.DailyBackup = enabled.IsChecked == true);
            if (main != null && settings.State.DailyBackup)
            {
                await main.CheckDailyBackup();
                if (IsVisible && selectedSection == 4) ShowSection(4);
            }
        };
        content.Children.Add(Row("保留版本", Choice(new[] { 3,7,14,30 }.Select(n => ($"{n} 版", n)).ToArray(),
            settings.State.BackupVersions, v => ChangeSettings(s => s.BackupVersions = v))));
        var selector = new ComboBox { Height = 30, MinWidth = 145, HorizontalAlignment = HorizontalAlignment.Left };
        var restore = Button("预览并恢复…", "#F6F0FB", "#725D80");
        try
        {
            foreach (string path in DailyBackups.List(dataRoot))
                selector.Items.Add(new ComboBoxItem { Content = Path.GetFileNameWithoutExtension(path)["mochi-auto-".Length..], Tag = path });
        }
        catch (Exception e) { content.Children.Add(Description(e.Message)); }
        if (selector.Items.Count > 0)
        {
            selector.SelectedIndex = 0;
            content.Children.Add(Row("备份日期", selector));
            restore.HorizontalAlignment = HorizontalAlignment.Left;
            restore.Click += async (_, _) =>
            {
                if (main is not null && selector.SelectedItem is ComboBoxItem { Tag: string path })
                    await main.ImportDataAsync(this, path);
            };
            content.Children.Add(restore);
        }
        else content.Children.Add(Description("暂无自动备份。"));
        if (main?.BackupError is {} error) content.Children.Add(Description("上次备份未完成：" + error));
    }

    private void RenderStorage()
    {
        GroupHeading("图片存储占用");
        var summary = new ContentControl
        {
            Content = Description("图片资料暂时不可用。"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 10)
        };
        var overview = new Grid();
        overview.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 600 });
        overview.Children.Add(summary);
        content.Children.Add(overview);
        var actions = new WrapPanel();
        string imageDirectory = MediaHistoryStore.GetImageDirectory(dataRoot);
        var allImages = FolderButton("打开图片文件夹", imageDirectory);
        allImages.Margin = new Thickness(0, 0, 7, 5);
        actions.Children.Add(allImages);
        actions.Children.Add(FolderButton("打开收藏图片文件夹",
            Path.Combine(imageDirectory, MediaHistoryStore.FavoriteImageFolder)));
        content.Children.Add(actions);
        if (history != null && playlists != null) RenderImageCleanupSchedule();
        if (history == null || playlists == null || main?.CanCleanImages != true) return;

        summary.Content = Description("正在统计图片文件…");
        var reclaimable = new TextBlock
        {
            Foreground = Paint("#B6658B"), FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        var reclaimableCount = new TextBlock
        {
            Foreground = Paint("#51465F"), FontSize = UiTypography.FromPoints(10.25),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0)
        };
        var estimate = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 6)
        };
        estimate.Children.Add(reclaimable);
        estimate.Children.Add(reclaimableCount);
        var clean = Button("清理历史图片", "#F6F0FB", "#725D80");
        clean.VerticalAlignment = VerticalAlignment.Center;
        clean.Margin = new Thickness(0, 0, 0, 6);
        clean.IsEnabled = false;
        var cleanup = new WrapPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        cleanup.Children.Add(estimate);
        cleanup.Children.Add(clean);
        content.Children.Insert(content.Children.IndexOf(actions), cleanup);

        PictureUsageSnapshot Snapshot() => PictureUsageSnapshot.Capture(dataRoot, history, playlists.State, getPreferences(), main.DisplayedImageId);
        async Task RefreshUsage()
        {
            try
            {
                var snapshot = Snapshot();
                var usage = await Task.Run(snapshot.Measure);
                summary.Content = StorageOverview(usage);
                reclaimable.Text = $"预计释放 {FormatStorageSize(usage.Reclaimable)}";
                reclaimableCount.Text = usage.Ids.Count == 0 ? "暂无可清理的历史图片" : $"可清理 {usage.Ids.Count} 张未收藏的历史图片";
                clean.IsEnabled = usage.Ids.Count != 0;
                cleanup.Visibility = Visibility.Visible;
            }
            catch (Exception e)
            {
                summary.Content = Description(e.Message);
                cleanup.Visibility = Visibility.Collapsed;
            }
        }
        clean.Click += async (_, _) =>
        {
            clean.IsEnabled = false;
            try
            {
                var preview = await Task.Run(Snapshot().Measure);
                if (preview.Ids.Count > 0 && MessageBox.Show(this,
                    $"清理 {preview.Ids.Count} 张历史图片，预计释放 {FormatStorageSize(preview.Reclaimable)}？\n\n当前图片、收藏和播放列表中的图片会保留。",
                    "确认清理历史图片", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                {
                    var eligibleNow = Snapshot().EligibleIds;
                    var result = history.CleanOnlineHistory(preview.Ids.Where(eligibleNow.Contains).ToHashSet());
                    if (result.Removed > 0) main.UpdateMediaButtons();
                    if (result.Failed > 0) Error($"有 {result.Failed} 张历史图片未能清理。");
                }
            }
            catch (Exception e) { Error(e.Message); }
            await RefreshUsage();
        };
        _ = RefreshUsage();
    }

    private void RenderImageCleanupSchedule()
    {
        (string Label, int Days)[] presets =
        [
            ("关闭", 0), ("每天", 1), ("每 3 天", 3), ("每周", 7), ("每两周", 14),
            ("每 30 天", 30), ("每 60 天", 60), ("每 90 天", 90)
        ];
        var picker = ImageIntervalPicker.CreatePreset(this, "自动清理历史图片频率", presets, "自定义…",
            days => $"每 {days} 天", () => settings.State.ImageCleanupDays, days =>
            {
                if (settings.State.ImageCleanupDays == days) return;
                ChangeSettings(s => s.ScheduleImageCleanup(days, DateTimeOffset.UtcNow));
                RefreshScheduleSummary();
            }, current =>
            {
                string? value = NameDialog.Ask(this, "自定义清理频率",
                    Math.Max(1, current).ToString(CultureInfo.InvariantCulture),
                    $"每隔多少天清理（1–{AppSettings.MaxImageCleanupDays}）", maxLength: 3,
                    validate: text => int.TryParse(text, out int count) && count is >= 1 and <= AppSettings.MaxImageCleanupDays);
                return value is null ? null : int.Parse(value, CultureInfo.InvariantCulture);
            });
        picker.Width = 150;
        picker.Height = 29;
        content.Children.Add(Row("自动清理频率", picker));
        if (main?.ImageCleanupError is { } error && settings.State.ImageCleanupDays > 0)
            content.Children.Add(Description(error));
    }

    private static Border StorageOverview(PictureUsageSnapshot.Usage usage)
    {
        var card = new StackPanel();
        var total = StorageMetric("图片合计", usage.Total, prominent: true);
        total.Margin = new Thickness(0, 0, 0, 8);
        card.Children.Add(total);
        card.Children.Add(new Border
        {
            Height = 1, Background = Paint("#EAE4F8"), Margin = new Thickness(0, 0, 0, 6)
        });
        var grid = new UniformGrid { Columns = 2 };
        (string Label, long Bytes)[] items = [
            ("在线历史", usage.History), ("收藏图片", usage.Favorites),
            ("本地导入", usage.Local), ("商品封面", usage.Covers), ("旧版缓存", usage.Legacy)
        ];
        for (int i = 0; i < items.Length; i++)
        {
            var metric = StorageMetric(items[i].Label, items[i].Bytes);
            metric.Margin = i % 2 == 0 ? new Thickness(0, 3, 7, 3) : new Thickness(7, 3, 0, 3);
            grid.Children.Add(metric);
        }
        card.Children.Add(grid);
        return new Border
        {
            Background = Paint("#F8F1FA"), BorderBrush = Paint("#EAE4F8"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 9, 10, 9), Child = card
        };
    }

    private static Grid StorageMetric(string label, long bytes, bool prominent = false)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = label, Foreground = Paint("#51465F"), TextWrapping = TextWrapping.Wrap,
            FontSize = UiTypography.FromPoints(prominent ? 11.75 : 10.25),
            FontWeight = prominent ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0)
        });
        var amount = new TextBlock
        {
            Text = FormatStorageSize(bytes), Foreground = Paint(prominent ? "#B6658B" : "#51465F"),
            FontSize = UiTypography.FromPoints(prominent ? 14 : 10.25),
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(amount, 1);
        row.Children.Add(amount);
        return row;
    }

    private static string FormatStorageSize(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : bytes < 1048576 ? $"{bytes / 1024d:0.#} KiB" :
        bytes < 1073741824 ? $"{bytes / 1048576d:0.##} MiB" : $"{bytes / 1073741824d:0.##} GiB";
}
