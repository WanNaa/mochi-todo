using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Toolkit.Uwp.Notifications;

namespace MoChiTodo;

public sealed record WorkPlan(int Stage, TimeOnly? Slot, DateTimeOffset? Deadline, string Zone, int[] Alerts)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Estimate { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int? Progress { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public Guid? After { get; init; }
}
public sealed record FocusEntry(Guid Id, string List, DateTimeOffset At, int Seconds) { public Guid? Run {get;init;} }
public sealed record Scene(int Hour, string Theme, string Playlist);
public sealed record ProviderStats(int Count, int Ok, long Elapsed, int Failures, DateTimeOffset Retry);
public sealed partial class StudioOptions
{
    public Dictionary<string, DateOnly> Achieved { get; set; } = [];
    public List<FocusEntry> Sessions { get; set; } = [];
    public Dictionary<Guid, string> Delivered { get; set; } = [];
    public Dictionary<string, string> Keys { get; set; } = [];
    public Dictionary<string, int> Weights { get; set; } = [];
    public Dictionary<string, ProviderStats> Stats { get; set; } = [];
    public Dictionary<string, string> Positions { get; set; } = [];
    public List<string> Recent { get; set; } = [];
    public List<string> Marks { get; set; } = [];
    public Dictionary<DateOnly, string> Themes { get; set; } = [];
    public List<Scene> Scenes { get; set; } = [];
    public bool Seasons { get; set; }
    public int Effect { get; set; }
    public int Pool { get; set; }
    public int PoolMb { get; set; } = 100;
    public bool Unmetered { get; set; } = true;
    public bool SystemSearch { get; set; }
    public bool SmartCrop { get; set; }
    public string? PetId { get; set; }
    public int PetColor { get; set; }
    public int Expression { get; set; }
    public int Accessory { get; set; }
    public bool Pet { get; set; }
    public bool Mini { get; set; }
    public bool Pin { get; set; } = true;
    public bool OnlyFocus { get; set; } = true;
    public bool Fold { get; set; } = true;
    public double Opacity { get; set; } = .95;
    public Dictionary<string, Point> Places { get; set; } = [];
    internal void Normalize()
    {
        NormalizeExtras(); Achieved ??= []; Sessions ??= []; Delivered ??= []; Keys ??= []; Weights ??= []; Stats ??= []; Positions ??= []; Recent ??= []; Marks ??= []; Themes ??= []; Scenes ??= []; Places ??= [];
        Pool = Math.Clamp(Pool, 0, 50); PoolMb = Math.Clamp(PoolMb, 10, 2048);
        Expression = Math.Clamp(Expression, 0, 2); PetColor = Math.Clamp(PetColor, 0, 3); Accessory = Math.Clamp(Accessory, 0, 2);
        Effect = Math.Clamp(Effect, 0, 4); Opacity = Math.Clamp(Opacity, .45, 1);
        Scenes = Scenes.Where(s => s is { Hour: >= 0 and < 24 } && (string.IsNullOrEmpty(s.Theme) || ThemeManager.IsKnown(s.Theme))).OrderBy(s => s.Hour).DistinctBy(s => s.Hour).Take(4).ToList();
        Sessions.RemoveAll(e => e is not { Seconds: > 0 and <= 21600 });
    }
}

internal static class StudioClock
{
    internal static string Duration(int seconds) => seconds < 60 ? $"{seconds} 秒" :
        seconds < 3600 ? $"{seconds / 60} 分钟" : $"{seconds / 3600} 小时 {seconds % 3600 / 60} 分";
    internal static string Remaining(DateTimeOffset due, DateTimeOffset now)
    {
        var d = (due - now).Duration();
        var delta = d.TotalDays >= 1 ? $"{d.Days} 天 {d.Hours} 小时" : d.TotalHours >= 1 ? $"{d.Hours} 小时 {d.Minutes} 分" : $"{Math.Ceiling(d.TotalMinutes)} 分钟";
        return $"截止 {due.LocalDateTime:M月d日 HH:mm}  {(now > due ? "已逾期" : "还剩")} {delta}";
    }
    internal static TimeZoneInfo Zone(string code) => code == "Local" ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(code);
    internal static DateTimeOffset? Convert(string raw, string zone)
    {
        if (!DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        var z = Zone(zone);
        return z.IsInvalidTime(date) || z.IsAmbiguousTime(date) ? null : new DateTimeOffset(date, z.GetUtcOffset(date));
    }
    internal static int? Alert(WorkPlan p, DateTimeOffset now) => p.Deadline is { } end
        ? (p.Alerts ?? []).Where(d => d >= 0 && d <= 365 && (end - now).TotalDays <= d).Order().Cast<int?>().FirstOrDefault() : null;
}

public partial class MainWindow
{
    internal StudioOptions Studio => appSettings?.State.Studio ?? new();
    internal void SaveStudio(Action<StudioOptions> change)
    {
        if (importing) return;
        try { appSettings?.Change(s => change(s.Studio)); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "偏好保存失败"); }
    }
    private static CheckBox Tick(string label, bool isOn) => new() { Content = label, IsChecked = isOn, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 6, 10, 6) };
    private static TextBlock Line(string text, double size = 15) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 5, 4, 5) };
    private static WrapPanel Bar(params UIElement[] parts)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 5) };
        foreach (var part in parts) row.Children.Add(part);
        return row;
    }
    private static void PinFooter(DockPanel dock, StackPanel body, WrapPanel buttons)
    {
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(14, 5, 12, 10);
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(Scroll(body));
    }
    private static ScrollViewer Scroll(UIElement element) => new() { Content = element, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private static DateOnly TodayDate => DateOnly.FromDateTime(DateTime.Today);
    private readonly DispatcherTimer studioTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private long lastStudioMinute = -1;
    private void InitializeStudio()
    {
        SetupCrop(); InitializeExtras();
        AddMenuAction(TaskMenu, "搜索待办和图片…", () => GlobalSearch(this));
        AddMenuAction(TaskMenu, "专注计时…", () => StartFocus(null));
        ViewMenu.Items.Add(new Separator());
        AddMenuAction(ViewMenu, "任务看板…", () => Board(false));
        AddMenuAction(ViewMenu, "每日时间轴…", () => Board(true));
        AddMenuAction(ViewMenu, "统计、周报与成就…", Reports);
        AddMenuAction(ViewMenu, "桌面小窗", ToggleMini);
        AddPetMenu();
        AddMenuAction(ViewMenu, "桌面、主题与快捷键…", StudioSettings);
        LibraryMenu.Items.Add(new Separator());
        AddMenuAction(LibraryMenu, "照片墙…", () => Gallery(this));
        AddMenuAction(LibraryMenu, "每日明信片…", Postcard);
        AddMenuAction(LibraryMenu, "图源偏好与离线图片…", () => SourceOptions(this));
        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || e.IsRepeat) return;
            if (StudioKeys.Match(Studio, "search", e)) { e.Handled = true; GlobalSearch(this); return; }
            if (Keyboard.FocusedElement is TextBoxBase or ComboBox || !AnimeBanner.IsVisible) return;
            foreach (var (id, button) in new[] { ("like", LikeAnimeButton), ("block", DislikeAnimeButton), ("undo", UndoAnimeButton), ("refresh", RefreshAnimeButton) })
                if (StudioKeys.Match(Studio, id, e) && button.IsEnabled && button.IsVisible)
                { e.Handled = true; button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return; }
        };
        PreviewMouseMove += (_, _) => lastActive = DateTime.Now;
        PreviewKeyDown += (_, _) => lastActive = DateTime.Now;
        Loaded += (_, _) =>
        {
            UpdateCatalog();
            if (Studio.Mini) ShowMini();
            if (Studio.Pet) ShowPet();
            studioTimer.Tick += (_, _) =>
            {
                TickFocus(); TickExtras();
                if (lastStudioMinute == DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute) return;
                lastStudioMinute = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute;
                if (importing || exitRequested) return;
                CheckDeadlines();
                CheckWorkload(); SampleStorage();
                ApplyScene();
                RefreshMini();
                FillPool();
                if (IsVisible && WindowState!=WindowState.Minimized && tasks.Any(t => !t.Done && t.Plan?.Deadline != null) && !IsMouseCaptureWithin) RefreshTaskResults();
            };
            studioTimer.Start();
        };
        Closed += (_, _) => { studioTimer.Stop(); StopFocus(false); mini?.Close(); pet?.Close(); };
    }
    private static readonly string[] stages = ["待办", "进行中", "等待中", "完成"];
    private void EditPlan(TodoTask t, Window? owner = null)
    {
        var body = new StackPanel();
        var step = Options(stages[..3]); step.SelectedIndex = Math.Clamp(t.Plan?.Stage ?? 0, 0, 2);
        var day = new TextBox { Text = t.PlannedDate?.ToString("yyyy-MM-dd") ?? "" };
        var time = new TextBox { Text = t.Plan?.Slot?.ToString("HH:mm") ?? "" };
        string[] zones = ["Local", "China Standard Time", "Dateline Standard Time", "Eastern Standard Time"];
        var zone = Options("本地时间", "北京时间", "AoE (UTC−12)", "美国东部时间");
        zone.SelectedIndex = Math.Max(0, Array.IndexOf(zones, t.Plan?.Zone));
        var end = new TextBox { Text = t.Plan?.Deadline is { } d ? TimeZoneInfo.ConvertTime(d, StudioClock.Zone(zones[zone.SelectedIndex])).ToString("yyyy-MM-dd HH:mm") : "" };
        var summary = Line("");
        void Preview()
        {
            if (zone.SelectedIndex < 0) return;
            var due = StudioClock.Convert(end.Text, zones[zone.SelectedIndex]);
            summary.Text = due is { } at ? $"北京时间  {TimeZoneInfo.ConvertTime(at, StudioClock.Zone(zones[1])):yyyy-MM-dd HH:mm}\n{StudioClock.Remaining(at, DateTimeOffset.Now)}" : "";
        }
        zone.SelectionChanged += (_, _) => Preview(); end.TextChanged += (_, _) => Preview(); Preview();
        if (!t.Done) Field(body, "进度", step);
        Field(body, "计划日期  yyyy-MM-dd", day); Field(body, "计划时间  HH:mm", time);
        Field(body, "截止时间  yyyy-MM-dd HH:mm（留空清除）", end); Field(body, "截止时区", zone);
        body.Children.Add(summary);
        int[] leads = [7, 3, 1, 0];
        var estimate = Options("0", "15", "30", "45", "60", "90", "120"); estimate.IsEditable = true; estimate.Text = (t.Plan?.Estimate ?? 0).ToString();
        var progress = Options("按子任务计算", "0", "25", "50", "75", "100"); progress.IsEditable = true;
        if (t.Plan?.Progress is int percent) progress.Text = percent.ToString();
        var candidates = tasks.Where(x => x != t && (Available(x) || x.Id == t.Plan?.After)).ToList();
        var dependency = Options(candidates.Select(x => x.Text).Prepend("无").ToArray());
        dependency.SelectedIndex = 1 + candidates.FindIndex(x => x.Id == t.Plan?.After);
        var choices = leads.Select(n => Tick(n == 0 ? "到期" : $"提前 {n} 天", t.Plan?.Alerts.Contains(n) ?? true)).ToArray();
        body.Children.Add(Bar(choices));
        Field(body,"预计分钟数（0 不设置）", estimate); Field(body,"完成进度（%）",progress);
        Field(body,"前置任务",dependency);
        while (Form("截止时间与安排", body, owner))
        {
            DateOnly? planned = null; TimeOnly? slot = null;
            string z = zones[zone.SelectedIndex];
            var due = StudioClock.Convert(end.Text, z);
            if (DateOnly.TryParseExact(day.Text.Trim(), "yyyy-MM-dd", out var date)) planned = date;
            if (TimeOnly.TryParseExact(time.Text.Trim(), "HH:mm", out var tm)) slot = tm;
            if ((day.Text.Trim() != "" && planned == null) || (time.Text.Trim() != "" && (slot == null || planned == null)) || (end.Text.Trim() != "" && due == null))
            { MessageBox.Show("请检查日期和时间。安排时刻需同时指定日期，夏令时跳过或重复的时刻请换用北京时间。"); continue; }
            int? pct = progress.Text.Trim() == "按子任务计算" ? null : int.TryParse(progress.Text.Trim().TrimEnd('%'),out var value) ? value : -1;
            var prior = dependency.SelectedIndex > 0 ? candidates[dependency.SelectedIndex - 1] : null;
            if (!int.TryParse(estimate.Text, out var mins) || mins is < 0 or > 1440 || pct is < 0 or > 100)
            { MessageBox.Show("预计用时须为 0–1440 分钟，进度须为 0–100。"); continue; }
            if (step.SelectedIndex==1 && prior!=null && Available(prior)) { MessageBox.Show("前置任务尚未完成，可以先设为等待中。");continue; }
            if (WouldCycle(t,prior,tasks)) { MessageBox.Show("前置任务不能形成循环。"); continue; }
            var plan = new WorkPlan(step.SelectedIndex, slot, due, z, leads.Where((_, i) => choices[i].IsChecked == true).ToArray())
                { Estimate = mins, Progress = pct, After = prior?.Id };
            if (planned is {} selectedDay && slot is {} proposed && HasOverlap(t, selectedDay, plan))
            {
                int at=StartOf(proposed);
                int remaining=BlockLength(plan);
                while(at+remaining<=1440 && HasOverlap(t,selectedDay,plan with {Slot=TimeOnly.MinValue.AddMinutes(at)}))at+=5;
                if(at+remaining<=1440)
                {
                    var free=TimeOnly.MinValue.AddMinutes(at);
                    var answer=MessageBox.Show($"与其他任务重叠。改到 {free:HH:mm} 的空闲时段吗？\n选“否”保留原时间，选“取消”继续编辑。","时间冲突",MessageBoxButton.YesNoCancel);
                    if(answer==MessageBoxResult.Cancel)continue;
                    if(answer==MessageBoxResult.Yes)plan=plan with {Slot=free};
                }
                else if(MessageBox.Show("当天后续没有足够的连续时间，仍按原时间保存吗？","时间冲突",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) continue;
            }
            if(!tasks.Contains(t))return;
            ChangeTask(() => { t.ReminderAt=TaskFeatures.MoveReminder(t.ReminderAt,t.PlannedDate,planned); t.PlannedDate = planned; t.Plan = plan; }, "时间与进度已更新");
            CheckDeadlines(); break;
        }
    }
    private void NotifyStudio(string title, string body)
    {
        try
        {
            var builder = new ToastContentBuilder().AddText(title).AddText(body);
            if (appSettings?.State.ReminderSound == false) builder.AddAudio(new ToastAudio { Silent = true });
            builder.Show();
        }
        catch { trayIcon?.ShowBalloonTip(5000, title, body, System.Windows.Forms.ToolTipIcon.Info); }
        PetBubble(title);
    }
    private void CheckDeadlines()
    {
        if (presenting || appSettings == null || appSettings.State.IsQuiet(DateTime.Now)) return;
        foreach (var t in tasks.Where(x => !x.Done && x.TrashedAt == null && x.ArchivedAt == null && x.Plan?.Deadline != null))
        {
            var p = t.Plan!;
            if (StudioClock.Alert(p, DateTimeOffset.Now) is not { } days) continue;
            var due = p.Deadline!.Value;
            string stamp = $"{due.UtcTicks}/{days}";
            if (Studio.Delivered.GetValueOrDefault(t.Id) == stamp) continue;
            NotifyStudio(StudioClock.Remaining(due, DateTimeOffset.Now), appSettings.State.ShowReminderText ? t.Text : "待办截止提醒");
            SaveStudio(s => s.Delivered[t.Id] = stamp);
        }
    }
    private void Board(bool timeline)
    {
        var dock = new DockPanel { Margin = new Thickness(14) };
        var win = ToolWindow(timeline ? "每日时间轴" : "任务看板", dock, timeline ? 690 : 1080);
        win.Width = Math.Min(win.Width, SystemParameters.WorkArea.Width * .94);
        var date = TodayDate;
        var caption = Line("", 18);
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        void Render()
        {
            var tasksHere = tasks.Where(t => t.TrashedAt == null && t.ArchivedAt == null).ToArray();
            var grid = new UniformGrid { Columns = timeline ? 1 : 4, Rows = timeline ? 0 : 1 };
            caption.Text = timeline ? date.ToString("yyyy年M月d日 ddd") : "拖动卡片调整进度";
            for (int i = timeline ? -1 : 0; i < (timeline ? 24 : 4); i++)
            {
                int n = i;
                var matches = tasksHere.Where(t => timeline ? (n == -1 ? !t.Done && (t.PlannedDate == null || (t.PlannedDate == date && t.Plan?.Slot == null)) : t.PlannedDate == date && t.Plan?.Slot?.Hour == n)
                    : (t.Done ? 3 : t.Plan?.Stage ?? 0) == n).ToArray();
                var stack = new StackPanel { Margin = new Thickness(5) };
                stack.Children.Add(Line((timeline ? n == -1 ? "未安排时间" : $"{n:00}:00" : stages[n]) + "    " + matches.Length, 16));
                foreach (var task in matches.OrderBy(x => x.Plan?.Slot))
                {
                    var block = new StackPanel();
                    block.Children.Add(Line((task.Done ? "✓  " : "") + task.Text));
                    if (TaskSchedule(task, false) is { Length: > 0 } desc) block.Children.Add(Line(desc, 13));
                    var card = new Border { Background = Brush("#FFFFFF"), BorderBrush = Brush("#EAE4F0"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(6), Margin = new Thickness(2, 4, 2, 4), Child = block, Cursor = Cursors.Hand };
                    Point origin = default;
                    card.MouseLeftButtonDown += (_, e) => { origin = e.GetPosition(win); if (e.ClickCount == 2) { EditPlan(task, win); Render(); } };
                    card.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed && origin != default && (e.GetPosition(win) - origin).Length > 6) { origin = default; DragDrop.DoDragDrop(card, task, DragDropEffects.Move); } };
                    var menu = new ContextMenu();
                    AddMenuAction(menu, "截止时间与安排…", () => { EditPlan(task, win); Render(); });
                    AddMenuAction(menu, task.Done ? "恢复" : "完成", () => { ToggleCompleted(task); Render(); });
                    card.ContextMenu = menu;
                    stack.Children.Add(card);
                }
                var target = new Border { Child = stack, Background = Brush("#F4E2EE"), Margin = new Thickness(3), CornerRadius = new CornerRadius(10), AllowDrop = true, MinHeight = 55 };
                target.Drop += (_, e) =>
                {
                    if (e.Data.GetData(typeof(TodoTask)) is not TodoTask task || !tasks.Contains(task)) return;
                    if (!timeline && (n == 1 || n == 3) && WaitingOn(task) != null)
                    { MessageBox.Show(win, "请先完成前置任务。"); return; }
                    ChangeTask(() =>
                    {
                        var plan = task.Plan ?? new WorkPlan(0, null, null, "Local", []);
                        if (timeline)
                        {
                            task.PlannedDate = date;
                            task.Plan = plan with { Slot = n == -1 ? null : new TimeOnly(n, task.Plan?.Slot?.Minute ?? 0) };
                        }
                        else
                        {
                            if (task.Done != (n == 3)) ApplyCompleted(task);
                            task.Plan = plan with { Stage = n == 3 ? 0 : n };
                        }
                    }, "安排已更新");
                    Render();
                };
                if (timeline) grid.Children.Add(target);
                else { var column = Scroll(target); column.VerticalContentAlignment = VerticalAlignment.Stretch; grid.Children.Add(column); }
            }
            if (timeline)
            {
                var rows = new StackPanel();
                while (grid.Children.Count > 0) { var row = grid.Children[0]; grid.Children.RemoveAt(0); rows.Children.Add(row); }
                var old = (host.Content as ScrollViewer)?.VerticalOffset ?? 0;
                var scroll = Scroll(rows); host.Content = scroll; scroll.ScrollToVerticalOffset(old);
                scroll.PreviewDragOver += (_, e) =>
                {
                    double y = e.GetPosition(scroll).Y;
                    if (y < 50) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 16);
                    if (y > scroll.ActualHeight - 50) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 16);
                };
            }
            else host.Content = grid;
        }
        DockTop(dock, timeline ? Bar(ToolButton("‹", () => { date = date.AddDays(-1); Render(); }), caption, ToolButton("›", () => { date = date.AddDays(1); Render(); }), ToolButton("今天", () => { date = TodayDate; Render(); })) : caption);
        dock.Children.Add(host); Render(); win.ShowDialog();
    }
}
