using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace MoChiTodo;

public partial class MainWindow
{
    private Window ToolWindow(string title, UIElement body, int width = 460) => new()
    {
        Title = title,
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Width = width,
        Height = Math.Min(565, SystemParameters.WorkArea.Height * .85),
        MinWidth = 320,
        MinHeight = 320,
        Content = body,
        Background = Background,
        Foreground = Foreground
    };
    private static Button ToolButton(string label, Action run)
    {
        var button = CloudSyncDialog.MakeButton(label);
        button.Click += (_, _) => run();
        return button;
    }
    private static void DockTop(DockPanel body, UIElement child)
    {
        DockPanel.SetDock(child, Dock.Top);
        body.Children.Add(child);
    }

    private void AddSortMenu(ItemsControl menu)
    {
        var sort = new MenuItem { Header = "列表排序" };
        foreach (var (key, name) in new[] { ("manual", "手动排序"), ("date", "计划日期"), ("priority", "优先级"), ("newest", "最近创建"), ("title", "标题") })
        {
            var item = new MenuItem { Header = name, Tag = key, IsCheckable = true };
            item.Click += (_, _) => { try { appSettings?.Change(s => s.TaskSort = key); Refresh(); } catch (Exception e) { MessageBox.Show(this, e.Message); } };
            sort.Items.Add(item);
        }
        sort.SubmenuOpened += (_, _) =>
        {
            string current = appSettings?.State.TaskSort ?? "manual";
            foreach (MenuItem item in sort.Items) item.IsChecked = Equals(item.Tag, current);
        };
        menu.Items.Add(sort);
    }

    private void DuplicateTask(TodoTask task)
    {
        if (!AllowMoreFiles(task.Attachments?.Sum(f => f.Data.Length) ?? 0)) return;
        ChangeTask(() => tasks.Insert(tasks.IndexOf(task), TaskWorkspace.Duplicate(task)), "复制待办");
    }
    private void SkipOccurrence(TodoTask task)
    {
        var initial = TaskWorkspace.SeriesTemplate(task);
        var anchor = initial.PlannedDate ?? DateOnly.FromDateTime(DateTime.Today);
        if (TaskFeatures.CreateNextTask(task, anchor, DateTimeOffset.Now) is not { } following) return;
        ChangeTask(() =>
        {
            task.PlannedDate = following.PlannedDate;
            task.ReminderAt = following.ReminderAt;
            task.Text = following.Text; task.Note = following.Note; task.Reference = following.Reference;
            task.Recurrence = following.Recurrence;
            task.RepeatKind = following.RepeatKind; task.RepeatEveryDays = following.RepeatEveryDays;
            task.SeriesCarry = null; task.FocusDate = null; task.MonthAnchorDay = following.MonthAnchorDay;
            foreach (var sub in task.Subtasks) sub.Done = false;
        }, "跳过一期并改到 " + following.PlannedDate?.ToString("yyyy-MM-dd"));
    }
    private void ManageLists()
    {
        if (appSettings is null) return;
        var body = new DockPanel { Margin = new Thickness(14) };
        var window = ToolWindow("管理清单", body);
        var list = new ListBox();
        string[] names = [];
        void Draw()
        {
            names = AllListNames().ToArray();
            list.ItemsSource = names.Select(n => Folders.Archived(n) ? n + "（已归档）" : n).ToArray();
        }
        void Update(bool rename)
        {
            if (list.SelectedIndex < 0) return;
            string name = names[list.SelectedIndex], action = Folders.Archived(name) ? "active" : "archive", target = "";
            if (rename)
            {
                var input = new TextBox { Text = name, MaxLength = 40, Height = 34, VerticalContentAlignment = VerticalAlignment.Center };
                if (!ConfirmPlannerOptions("清单重命名", "新名称", input, window) || TaskOrganization.ListName(input.Text) is not { } next) return;
                if (AllListNames().Concat(Folders.Names).Contains(next, StringComparer.OrdinalIgnoreCase))
                { MessageBox.Show(window, "这个清单名称已被使用。"); return; }
                action = "rename"; target = next;
            }
            try
            {
                var marks = Folders.Values.ToList();
                if (rename && Folders.Archived(name)) marks.Add(FolderCatalog.Mark(target, "archive"));
                marks.Add(FolderCatalog.Mark(name, action, target));
                appSettings.Change(s => s.FolderMarks = new FolderCatalog(marks).Values.ToList());
                NotifyCatalogSaved();
                if (listFilter == name) listFilter = action == "archive" ? null : rename ? target : name;
                TaskListInput.ItemsSource = null; Refresh(); Draw();
            }
            catch (Exception ex) { MessageBox.Show(window, ex.Message); }
        }
        var actions = new WrapPanel();
        actions.Children.Add(ToolButton("重命名", () => Update(true)));
        actions.Children.Add(ToolButton("归档 / 恢复", () => Update(false)));
        DockTop(body, actions);
        DockTop(body, new TextBlock { Text = "归档会收起清单，任务和提醒照常保留。", Margin = new Thickness(4, 6, 4, 10) });
        body.Children.Add(list); Draw(); window.ShowDialog();
    }

    private void UndoActivity(JournalEntry entry)
    {
        if (journal is null) return;
        var previous = tasks.ToList();
        try
        {
            var restored = TaskJournal.Reverse(entry, tasks);
            tasks.Clear(); tasks.AddRange(restored);
            try { Save(record: false); } catch { RestoreTasks(previous); throw; }
            ClearUndo(); Refresh();
            journal.MarkUndone(entry);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "撤销操作"); }
    }
    private void OpenHistory(Guid? taskId)
    {
        if (journal is null) { MessageBox.Show(this, "操作记录当前不可用"); return; }
        var body = new DockPanel { Margin = new Thickness(14) };
        var window = ToolWindow("操作记录", body);
        var rows = new ListBox();
        JournalEntry[] entries = [];
        void Draw()
        {
            entries = journal.Entries.Where(e => taskId is null || e.Changes.Any(c => c.Id == taskId)).ToArray();
            rows.ItemsSource = entries.Select(e => $"{e.At:MM-dd HH:mm}  {e.Label}{(e.Undone ? " · 已撤销" : "")}\n" +
                string.Join("\n", e.Changes.Where(c => taskId is null || c.Id == taskId).Take(5).Select(c => $"{c.Title} · {c.Fields}")) +
                (e.Changes.Count > 5 && taskId is null ? $"\n共 {e.Changes.Count} 条" : "")).ToArray();
            if (entries.Length != 0) rows.SelectedIndex = 0;
        }
        DockTop(body, new TextBlock { Text = "本机最近的任务操作", Margin = new Thickness(3, 0, 0, 8) });
        var undo = ToolButton("撤销所选操作", () =>
        {
            if (rows.SelectedIndex >= 0) { UndoActivity(entries[rows.SelectedIndex]); Draw(); }
        });
        rows.SelectionChanged += (_, _) =>
        {
            var selected = rows.SelectedIndex >= 0 && rows.SelectedIndex < entries.Length ? entries[rows.SelectedIndex] : null;
            undo.IsEnabled = selected?.Reversible == true;
            undo.Content = selected?.Undone == true ? "重做所选操作" : "撤销所选操作";
        };
        undo.IsEnabled = false;
        DockTop(body, undo); body.Children.Add(rows); Draw(); window.ShowDialog();
    }

    private bool AllowMoreFiles(int extra, Window? owner = null)
    {
        if (tasks.Sum(t => (long)(t.Attachments?.Sum(f => f.Data.Length) ?? 0)) + extra <= TaskWorkspace.LibraryBudget) return true;
        MessageBox.Show(owner ?? this, "同步附件总空间为 8 MiB，请先移除不再使用的附件。"); return false;
    }
    private void ManageFiles(Guid id)
    {
        var body = new DockPanel { Margin = new Thickness(14) };
        var window = ToolWindow("任务附件", body);
        var list = new ListBox();
        TodoTask Current() => tasks.First(t => t.Id == id);
        List<TaskAttachment> Files() => Current().Attachments ?? [];
        void Draw() => list.ItemsSource = Files().Select(f => $"{f.Name}   {Math.Ceiling(f.Data.Length / 1024d)} KiB").ToList();
        void Action(Action call) { try { call(); } catch (Exception ex) { MessageBox.Show(window, ex.Message, "任务附件"); } }
        var actions = new WrapPanel();
        actions.Children.Add(ToolButton("添加文件…", () => Action(() =>
        {
            var open = new OpenFileDialog { Multiselect = true, Title = "选择任务附件" };
            if (open.ShowDialog(window) != true) return;
            var files = Files().ToList();
            long extra = open.FileNames.Sum(p => new FileInfo(p).Length);
            if (files.Count + open.FileNames.Length > 8 || extra + files.Sum(f => f.Data.Length) > TaskWorkspace.AttachmentBudget)
                throw new IOException("每条待办最多 8 个附件，合计 512 KiB。");
            if (!AllowMoreFiles((int)extra)) return;
            foreach (var path in open.FileNames)
            {
                var file = new TaskAttachment(Path.GetFileName(path), File.ReadAllBytes(path));
                if (files.Any(f => f.Name == file.Name && f.Data.AsSpan().SequenceEqual(file.Data))) continue;
                files.Add(file);
            }
            if (!TaskWorkspace.ValidFiles(files)) throw new IOException("请选择非空文件，文件名最多 180 个字符。");
            ChangeTask(() => Current().Attachments = files, "添加附件"); Draw();
        })));
        actions.Children.Add(ToolButton("添加压缩图片…", () => Action(() =>
        {
            var open = new OpenFileDialog { Title = "将图片缩小后添加", Filter = "图片|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif" };
            if (open.ShowDialog(window) != true) return;
            var files = Files().ToList();
            if (files.Count >= 8) throw new IOException("每条待办最多 8 个附件。");
            var compressed = AttachmentPictures.Compress(open.FileName, TaskWorkspace.AttachmentBudget - files.Sum(f => f.Data.Length));
            if (!AllowMoreFiles(compressed.Data.Length)) return;
            files.Add(compressed);
            if (!TaskWorkspace.ValidFiles(files)) throw new IOException("图片名称过长。");
            ChangeTask(() => Current().Attachments = files, "添加压缩图片"); Draw();
        })));
        actions.Children.Add(ToolButton("预览图片", () => Action(() =>
        {
            if (list.SelectedIndex < 0) return;
            var file = Files()[list.SelectedIndex];
            using var source = new MemoryStream(file.Data);
            var panel = new Grid();
            panel.Children.Add(new Image { Source = AttachmentPictures.Read(source, 1400), Stretch = System.Windows.Media.Stretch.Uniform });
            var preview = ToolWindow(file.Name, panel, 600); preview.Owner = window; preview.ShowDialog();
        })));
        actions.Children.Add(ToolButton("另存为…", () => Action(() =>
        {
            if (list.SelectedIndex < 0) return;
            var item = Files()[list.SelectedIndex];
            var save = new SaveFileDialog { FileName = Path.GetFileName(item.Name), Title = "保存附件", AddExtension = false };
            if (save.ShowDialog(window) == true) File.WriteAllBytes(save.FileName, item.Data);
        })));
        actions.Children.Add(ToolButton("移除", () =>
        {
            if (list.SelectedIndex < 0) return;
            var files = Files().ToList(); files.RemoveAt(list.SelectedIndex);
            ChangeTask(() => Current().Attachments = files.Count == 0 ? null : files, "移除附件"); Draw();
        }));
        DockTop(body, actions);
        DockTop(body, new TextBlock { Text = "每条合计 512 KiB · 最多 8 个 · 随待办同步", Margin = new Thickness(3, 5, 3, 9) });
        body.Children.Add(list); Draw(); window.ShowDialog();
    }

    private static Button CalendarDayButton(DateOnly date, int total, bool selected, bool outsideMonth, Action select)
    {
        var button = ToolButton("", select);
        button.Margin = new Thickness(1);
        button.Padding = new Thickness(0);
        button.MinHeight = 28;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Stretch;
        button.UseLayoutRounding = true;
        string description = $"{date:yyyy-MM-dd} · {total} 条待办";
        button.ToolTip = description;
        AutomationProperties.SetName(button, description);
        if (selected) { button.Background = Pink; button.Foreground = ThemeManager.OnAccent(); }
        else if (outsideMonth) button.Foreground = Muted;

        var face = new Grid();
        var day = new TextBlock
        {
            Text = date.Day.ToString(), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        face.Children.Add(day);
        if (total > 0)
        {
            var badge = new Border
            {
                MinWidth = 19, Height = 19, CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 1, 2, 0), Padding = new Thickness(2, 0, 2, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Background = selected ? Brush("#FFFFFF") : Pink, IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = total > 99 ? "99+" : total.ToString(), FontSize = UiTypography.FromPoints(total > 99 ? 8.75 : 9.5), FontWeight = FontWeights.SemiBold,
                    Foreground = selected ? Brush("#A55E87") : ThemeManager.OnAccent(),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            face.Children.Add(badge);
            // Allow room above the centered date when a narrow cell cannot fit both side by side.
            face.SizeChanged += (_, e) =>
            {
                if (!e.WidthChanged) return;
                double widthNeeded = day.DesiredSize.Width + 2 * (badge.ActualWidth + badge.Margin.Right + 1);
                button.MinHeight = e.NewSize.Width < widthNeeded
                    ? Math.Ceiling(day.DesiredSize.Height + 2 * (badge.Height + badge.Margin.Top + 1))
                    : 28;
            };
        }
        button.Content = face;
        return button;
    }

    private IEnumerable<TodoTask> CalendarTasks() => tasks.Where(t =>
        !t.Done && t.TrashedAt is null && t.ArchivedAt is null && t.PlannedDate is not null && MatchesSelectedList(t));

    private void OpenCalendar()
    {
        var body = new DockPanel { Margin = new Thickness(14) };
        var page = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalContentAlignment = VerticalAlignment.Stretch };
        var window = ToolWindow("任务日历", page, 540);
        var bar = new WrapPanel();
        var weekdays = new UniformGrid { Columns = 7, Margin = new Thickness(0, 2, 0, 4) };
        foreach (char day in "一二三四五六日")
            weekdays.Children.Add(new TextBlock { Text = day.ToString(), HorizontalAlignment = HorizontalAlignment.Center });
        var grid = new UniformGrid { Columns = 7 };
        var navigation = new DockPanel { Margin = new Thickness(1, 5, 1, 4) };
        var previous = CloudSyncDialog.MakeButton("‹");
        var next = CloudSyncDialog.MakeButton("›");
        var heading = CloudSyncDialog.MakeButton("");
        previous.Width = next.Width = 32;
        previous.Margin = next.Margin = new Thickness(0);
        previous.Padding = next.Padding = heading.Padding = new Thickness(0, 3, 0, 3);
        previous.MinHeight = next.MinHeight = heading.MinHeight = 32;
        heading.Margin = new Thickness(4, 0, 4, 0);
        heading.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(previous, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        navigation.Children.Add(previous);
        navigation.Children.Add(next);
        navigation.Children.Add(heading);
        var agenda = new ListBox { MinHeight = 72 };
        agenda.SetBinding(MaxHeightProperty, new System.Windows.Data.Binding(nameof(Window.ActualHeight)) { Source = window });
        var hint = new TextBlock { Margin = new Thickness(4, 8, 2, 6) };
        DateOnly selected = DateOnly.FromDateTime(DateTime.Today);
        bool week = false;
        var mode = CalendarMode.Month;
        int browsingYear = selected.Year;
        double selectionHeight = 126;
        List<TodoTask> shown = [];
        void ChooseBroaderPeriod()
        {
            if (mode == CalendarMode.Month)
            {
                browsingYear = selected.Year;
                selectionHeight = Math.Max(126, grid.ActualHeight + weekdays.ActualHeight + weekdays.Margin.Top + weekdays.Margin.Bottom);
                mode = CalendarMode.Year;
            }
            else if (mode == CalendarMode.Year) mode = CalendarMode.Decade;
            Draw();
        }
        void Move(int direction)
        {
            switch (mode)
            {
                case CalendarMode.Decade:
                    browsingYear = Math.Clamp(browsingYear / 10 * 10 + 10 * direction, 1, 9999);
                    break;
                case CalendarMode.Year:
                    browsingYear = Math.Clamp(browsingYear + direction, 1, 9999);
                    break;
                default:
                    if (week)
                        selected = DateOnly.FromDayNumber(Math.Clamp(selected.DayNumber + 7 * direction,
                            DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber));
                    else if ((direction < 0 && (selected.Year > 1 || selected.Month > 1)) ||
                             (direction > 0 && (selected.Year < 9999 || selected.Month < 12)))
                        selected = selected.AddMonths(direction);
                    break;
            }
            Draw();
        }
        void AddPeriodButton(string label, bool current, Action choose)
        {
            var button = ToolButton(label, choose);
            button.Margin = new Thickness(1);
            button.MinHeight = 35;
            if (current) { button.Background = Pink; button.Foreground = ThemeManager.OnAccent(); }
            grid.Children.Add(button);
        }
        void Draw()
        {
            bool choosingPeriod = mode != CalendarMode.Month;
            weekdays.Visibility = choosingPeriod ? Visibility.Collapsed : Visibility.Visible;
            grid.Columns = choosingPeriod ? 4 : 7;
            grid.MinHeight = choosingPeriod ? selectionHeight : 0;
            grid.Children.Clear();
            string step = mode switch { CalendarMode.Decade => "个十年", CalendarMode.Year => "年", _ => week ? "周" : "个月" };
            previous.ToolTip = $"上{step}";
            next.ToolTip = $"下{step}";
            AutomationProperties.SetName(previous, (string)previous.ToolTip);
            AutomationProperties.SetName(next, (string)next.ToolTip);
            heading.IsEnabled = mode != CalendarMode.Decade;
            heading.ToolTip = mode switch { CalendarMode.Month => "选择月份", CalendarMode.Year => "选择年份", _ => null };
            int decade = browsingYear / 10 * 10;
            previous.IsEnabled = mode switch
            {
                CalendarMode.Decade => decade > 0, CalendarMode.Year => browsingYear > 1,
                _ => week ? selected.DayNumber >= 7 : selected.Year > 1 || selected.Month > 1
            };
            next.IsEnabled = mode switch
            {
                CalendarMode.Decade => decade < 9990, CalendarMode.Year => browsingYear < 9999,
                _ => week ? selected.DayNumber <= DateOnly.MaxValue.DayNumber - 7 : selected.Year < 9999 || selected.Month < 12
            };
            if (mode == CalendarMode.Year)
            {
                heading.Content = $"{browsingYear}年";
                foreach (int month in Enumerable.Range(1, 12))
                    AddPeriodButton($"{month}月", browsingYear == selected.Year && month == selected.Month, () =>
                    {
                        selected = new DateOnly(browsingYear, month, Math.Min(selected.Day, DateTime.DaysInMonth(browsingYear, month)));
                        mode = CalendarMode.Month;
                        Draw();
                    });
                return;
            }
            if (mode == CalendarMode.Decade)
            {
                heading.Content = $"{Math.Max(1, decade)}–{decade + 9}年";
                foreach (int year in Enumerable.Range(decade - 1, 12))
                {
                    if (year is < 1 or > 9999) grid.Children.Add(new Border());
                    else AddPeriodButton($"{year}年", year == selected.Year, () =>
                    {
                        browsingYear = year;
                        mode = CalendarMode.Year;
                        Draw();
                    });
                }
                return;
            }

            var first = week ? selected : new DateOnly(selected.Year, selected.Month, 1);
            int offset = ((int)first.DayOfWeek + 6) % 7;
            int startDay = first.DayNumber - offset;
            int count = week ? 7 : 7 * ((DateTime.DaysInMonth(selected.Year, selected.Month) + offset + 6) / 7);
            heading.Content = week
                ? $"{DateOnly.FromDayNumber(Math.Max(0, startDay)):yyyy-MM-dd} 至 {DateOnly.FromDayNumber(Math.Min(startDay + 6, DateOnly.MaxValue.DayNumber)):MM-dd}"
                : $"{selected.Year}年{selected.Month}月";
            var byDay = CalendarTasks().ToLookup(t => t.PlannedDate!.Value);
            for (int index = 0; index < count; index++)
            {
                int day = startDay + index;
                if (day < 0 || day > DateOnly.MaxValue.DayNumber)
                {
                    grid.Children.Add(new Border());
                    continue;
                }
                var date = DateOnly.FromDayNumber(day);
                grid.Children.Add(CalendarDayButton(date, byDay[date].Count(), date == selected,
                    !week && date.Month != selected.Month, () => { selected = date; Draw(); }));
            }
            shown = byDay[selected].OrderByDescending(t => t.Priority).ThenBy(t => t.ReminderAt).ToList();
            hint.Text = $"{selected:MM-dd} · {shown.Count} 条待办";
            agenda.ItemsSource = shown.Select(t => t.Text + (t.ReminderAt is { } time ? $"   {time.ToLocalTime():HH:mm}" : "")).ToArray();
        }
        previous.Click += (_, _) => Move(-1);
        next.Click += (_, _) => Move(1);
        heading.Click += (_, _) => ChooseBroaderPeriod();
        bar.Children.Add(ToolButton("今天", () => { selected = DateOnly.FromDateTime(DateTime.Today); mode = CalendarMode.Month; Draw(); }));
        bar.Children.Add(ToolButton("周 / 月", () => { week = !week; mode = CalendarMode.Month; Draw(); }));
        bar.Children.Add(ToolButton("当天新建…", () =>
        {
            var input = new TextBox { MaxLength = 200, Height = 34, VerticalContentAlignment = VerticalAlignment.Center };
            if (!ConfirmPlannerOptions("添加待办", $"{selected:yyyy-MM-dd} 的待办", input, window) || string.IsNullOrWhiteSpace(input.Text)) return;
            var task = new TodoTask { Id = Guid.NewGuid(), Text = input.Text.Trim(), CreatedAt = DateTimeOffset.Now,
                PlannedDate = selected, ListName = NewTaskList() };
            SetTaskDefaults(task);
            ChangeTask(() => tasks.Insert(0, task), "从日历新建待办"); Draw();
        }));
        bar.Children.Add(ToolButton("导出日历…", () =>
        {
            var save = new SaveFileDialog { FileName = "MoChi Todo-待办.ics", Filter = "iCalendar 日历|*.ics" };
            if (save.ShowDialog(window) != true) return;
            try { File.WriteAllText(save.FileName, TaskWorkspace.CalendarFile(CalendarTasks(), DateTimeOffset.UtcNow, name => Folders.Resolve(name)), new UTF8Encoding(false)); }
            catch (Exception ex) { MessageBox.Show(window, ex.Message); }
        }));
        void EditEntry(int index)
        {
            if (index < 0 || index >= shown.Count) return;
            EditTask(shown[index], window);
            Draw();
        }
        agenda.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source ||
                ItemsControl.ContainerFromElement(agenda, source) is not ListBoxItem row) return;
            e.Handled = true;
            EditEntry(agenda.ItemContainerGenerator.IndexFromContainer(row));
        };
        agenda.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || agenda.SelectedIndex < 0) return;
            e.Handled = true;
            EditEntry(agenda.SelectedIndex);
        };
        DockTop(body, bar);
        DockTop(body, navigation);
        DockTop(body, weekdays);
        DockTop(body, grid);
        DockTop(body, hint);
        body.Children.Add(agenda);
        Draw(); window.ShowDialog();
    }
}
