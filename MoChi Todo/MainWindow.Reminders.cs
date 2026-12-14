using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Toolkit.Uwp.Notifications;
using Forms = System.Windows.Forms;

namespace MoChiTodo;

public partial class MainWindow
{
    private sealed record Delivery(DateTimeOffset Reminder, DateTimeOffset? Snooze, bool Shown);
    private readonly string reminderPath = Path.Combine(StoragePaths.Root, "reminders-device.json");
    private readonly Dictionary<Guid, Delivery> deliveries = [];
    private readonly DispatcherTimer remindersTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private (Guid Id, long Stamp)? balloonReminder;
    private DateOnly headerDay = DateOnly.FromDateTime(DateTime.Today);
    private (Guid Id, DateTimeOffset At, string Title)? headerReminder;

    private void HeaderDate_Click(object sender, RoutedEventArgs e) => OpenCalendar();

    private void NextReminder_Click(object sender, RoutedEventArgs e)
    {
        var id = headerReminder?.Id;
        CheckReminders();
        if (id is Guid target && target == headerReminder?.Id) RevealReviewedTask(target);
    }

    private void LayoutHeaderStatus()
    {
        double width = HeaderBar.ActualWidth;
        bool compact = width < 680;
        AppMenu.Tag = compact ? "compact" : null;
        string date = headerDay.ToString("yyyy年M月d日", CultureInfo.InvariantCulture);
        HeaderDateButton.Content = $"{date} 周{"日一二三四五六"[(int)headerDay.DayOfWeek]}";
        HeaderDateButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double statusWidth = 6 + HeaderDateButton.DesiredSize.Width + (headerReminder.HasValue ? 142 : 0);
        bool wrap = width - AppMenu.ActualWidth < statusWidth;
        Grid.SetRow(HeaderStatus, wrap ? 1 : 0);
        Grid.SetColumn(HeaderStatus, wrap ? 0 : 1);
        Grid.SetColumnSpan(HeaderStatus, wrap ? 2 : 1);
        HeaderStatus.Margin = wrap ? new Thickness(0,4,0,0) : new Thickness(6,0,0,0);
    }

    private void UpdateHeaderReminder(DateTimeOffset now, (TodoTask Task, DateTimeOffset At)? next)
    {
        var day = DateOnly.FromDateTime(now.LocalDateTime);
        (Guid Id, DateTimeOffset At, string Title)? reminder = next is { } item
            ? (item.Task.Id, item.At.ToLocalTime(), appSettings?.State.ShowReminderText == false ? "待办提醒" : item.Task.Text)
            : null;
        if (reminder == headerReminder && day == headerDay) return;
        headerReminder = reminder;
        headerDay = day;
        if (reminder is { } r)
        {
            string prefix = DateOnly.FromDateTime(r.At.LocalDateTime) == day ? "" : "明天 ";
            NextReminderText.Text = $"{prefix}{r.At:HH:mm}  {r.Title.ReplaceLineEndings(" ")}";
            AutomationPropertiesName(NextReminderButton, $"下一条提醒，{NextReminderText.Text}，定位到待办");
        }
        NextReminderButton.Visibility = reminder.HasValue ? Visibility.Visible : Visibility.Collapsed;
        LayoutHeaderStatus();
    }

    private void InitializeReminders()
    {
        try
        {
            if (File.Exists(reminderPath) && JsonSerializer.Deserialize<Dictionary<Guid, Delivery>>(
                    File.ReadAllText(reminderPath)) is { } saved)
                foreach (var entry in saved) deliveries[entry.Key] = entry.Value;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }

        try
        {
            ToastNotificationManagerCompat.OnActivated += args => Dispatcher.BeginInvoke(() =>
            {
                var values = ToastArguments.Parse(args.Argument);
                if (values.TryGetValue("id", out string id) && Guid.TryParse(id, out Guid taskId) &&
                    values.TryGetValue("stamp", out string stamp) && long.TryParse(stamp, out long run))
                    HandleReminderAction(taskId, run, values.TryGetValue("action", out string action) ? action : "open");
            });
        }
        catch (Exception) { /* The tray notification remains available if system registration fails. */ }
        remindersTimer.Tick += (_, _) => CheckReminders();
        Loaded += (_, _) =>
        {
            remindersTimer.Start();
            CheckReminders();
            if (trayIcon is not null) trayIcon.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (balloonReminder is { } reminder) HandleReminderAction(reminder.Id, reminder.Stamp, "open");
            });
        };
        Closed += (_, _) => remindersTimer.Stop();
    }

    private void EditReminder(TodoTask task)
    {
        var old = task.ReminderAt?.ToLocalTime();
        var nextHour = DateTime.Now.AddHours(1);
        var date = new DatePicker { SelectedDate = old?.DateTime.Date ??
            (task.PlannedDate is { } planned && planned > DateOnly.FromDateTime(DateTime.Today)
                ? planned.ToDateTime(TimeOnly.MinValue) : nextHour.Date) };
        var time = new TextBox { Text = old?.ToString("HH:mm") ?? nextHour.ToString("HH:00"), MaxLength = 5,
            Height = 32, Margin = new Thickness(0, 8, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationPropertiesName(date, "提醒日期");
        AutomationPropertiesName(time, "提醒时间 HH:mm");
        var fields = new StackPanel();
        fields.Children.Add(date);
        fields.Children.Add(time);
        var error = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("#B6658B"), Margin = new Thickness(0, 6, 0, 0) };
        fields.Children.Add(error);
        DateTimeOffset reminder = default;
        bool Validate()
        {
            if (date.SelectedDate is not { } day) { error.Text = "请选择提醒日期。"; date.Focus(); }
            else if (!TimeOnly.TryParseExact(time.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var clock)) { error.Text = "请输入 24 小时时间，例如 15:30。"; time.Focus(); }
            else
            {
                var wall = day.Date + clock.ToTimeSpan();
                if (!TimeZoneInfo.Local.IsInvalidTime(wall))
                {
                    reminder = new DateTimeOffset(wall, TimeZoneInfo.Local.GetUtcOffset(wall));
                    return true;
                }
                error.Text = "当地时区没有这个时间，请换一个时间。";
                time.Focus();
            }
            error.Visibility = Visibility.Visible;
            return false;
        }
        time.TextChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        date.SelectedDateChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        if (!ConfirmPlannerOptions("设置提醒", "请选择日期并输入时间（HH:mm）",
                new ContentControl { Content = fields }, canSubmit: Validate)) return;
        ChangeTask(() => { task.ReminderAt = reminder; task.ReminderDecision=null; }, "提醒已保存");
        CheckReminders();
    }

    private static void AutomationPropertiesName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);

    private void CheckReminders()
    {
        if (importing || exitRequested) return;
        var now = DateTimeOffset.Now;
        bool changed = false;
        var eligible = tasks.Where(task => TaskFeatures.Alarm(task) is not null && !task.Done &&
            task.TrashedAt is null && task.ArchivedAt is null).ToDictionary(task => task.Id);
        foreach (var id in deliveries.Keys.ToArray())
        {
            if (eligible.TryGetValue(id, out var task) && TaskFeatures.Alarm(task) == deliveries[id].Reminder) continue;
            deliveries.Remove(id);
            RemoveReminderToast(id);
            changed = true;
        }
        (TodoTask Task, DateTimeOffset At)? next = null;
        var settings = appSettings?.State;
        bool quiet = settings?.IsQuiet(now.LocalDateTime) == true;
        foreach (var task in eligible.Values)
        {
            DateTimeOffset reminder = TaskFeatures.Alarm(task)!.Value;
            var state = deliveries.GetValueOrDefault(task.Id) ?? new Delivery(reminder, null, false);
            if (state.Shown) continue;
            var due = state.Snooze ?? reminder;
            if (due > now || quiet)
            {
                if (TaskFeatures.UpcomingReminderTime(due, now, settings) is { } at &&
                    (next is null || at < next.Value.At || at == next.Value.At && task.Id.CompareTo(next.Value.Task.Id) < 0))
                    next = (task, at);
                continue;
            }
            ShowReminderToast(task, due.ToUnixTimeSeconds());
            deliveries[task.Id] = state with { Shown = true };
            changed = true;
        }
        UpdateHeaderReminder(now, next);
        if (changed) SaveReminderDeliveries();
    }

    private void SaveReminderDeliveries()
    {
        string temp = reminderPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(reminderPath)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(deliveries));
            File.Move(temp, reminderPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private const string ReminderTitle = "待办提醒";

    private static string ReminderTag(Guid id) => id.ToString("N")[..16];

    private static void RemoveReminderToast(Guid id)
    {
        try { ToastNotificationManagerCompat.History.Remove(ReminderTag(id), "mochi-reminder"); }
        catch (Exception) { }
    }

    private void ShowReminderToast(TodoTask task, long stamp)
    {
        string body = appSettings?.State.ShowReminderText == false ? "你有一项待办到期" : task.Text;
        bool silent = appSettings?.State.ReminderSound == false;
        try
        {
            var builder = new ToastContentBuilder();
            if (silent) builder.AddAudio(new ToastAudio { Silent = true });
            builder.AddArgument("id", task.Id.ToString()).AddArgument("stamp", stamp.ToString())
                .AddText(ReminderTitle).AddText(body)
                .AddButton(new ToastButton().SetContent("完成").AddArgument("action", "done"))
                .AddButton(new ToastButton().SetContent("稍后提醒…").AddArgument("action", "snooze"))
                .AddButton(new ToastButton().SetContent("关闭本次").AddArgument("action", "dismiss"))
                .Show(toast => { toast.Tag = ReminderTag(task.Id); toast.Group = "mochi-reminder"; });
        }
        catch (Exception)
        {
            balloonReminder = (task.Id, stamp);
            if (silent) ShowSilentReminder(body, task.Id, stamp);
            else trayIcon?.ShowBalloonTip(6000, ReminderTitle, body, Forms.ToolTipIcon.Info);
        }
    }

    private void ShowSilentReminder(string body, Guid id, long stamp)
    {
        var area = SystemParameters.WorkArea;
        var open = CloudSyncDialog.MakeButton("查看待办");
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 22, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            MaxHeight = 66, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(open);
        var popup = new Window { Title = ReminderTitle, Content = panel, Width = 280, SizeToContent = SizeToContent.Height,
            Left = area.Right - 292, Top = area.Bottom - 150, ShowActivated = false, ShowInTaskbar = false,
            Topmost = true, ResizeMode = ResizeMode.NoResize };
        popup.SizeChanged += (_, e) => popup.Top = Math.Max(area.Top, area.Bottom - e.NewSize.Height - 12);
        open.Click += (_, _) => { popup.Close(); HandleReminderAction(id, stamp, "open"); };
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        timeout.Tick += (_, _) => popup.Close();
        popup.Closed += (_, _) => timeout.Stop();
        popup.Show();
        timeout.Start();
    }

    private void HandleReminderAction(Guid id, long stamp, string action)
    {
        if (importing || exitRequested || tasks.FirstOrDefault(task => task.Id == id) is not
            { Done: false, TrashedAt: null, ArchivedAt: null, ReminderAt: { } time } task) return;
        if (TaskFeatures.Alarm(task) is not {} effective) return;
        var state = deliveries.GetValueOrDefault(id) ?? new Delivery(effective, null, false);
        if (state.Reminder != effective || (state.Snooze ?? effective).ToUnixTimeSeconds() != stamp) return;
        if (action == "done") { ToggleCompleted(task, completeOnly: true); CheckReminders(); }
        else if (action == "snooze")
        {
            RestoreFromTray(); DecideReminder(task);
        }
        else if (action == "dismiss") SetReminderDecision(task, null);
        else
        {
            RestoreFromTray();
            SearchInput.Text = task.Text;
            DateViewInput.SelectedIndex = 0;
            TaskListInput.SelectedIndex = 0;
            filter = "all";
            Refresh();
        }
    }
}
