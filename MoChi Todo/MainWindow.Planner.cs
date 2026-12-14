using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MoChiTodo;

public partial class MainWindow
{
    private const string InboxKey = "\0inbox";
    private readonly HashSet<Guid> selectedTasks = [];
    private readonly Dictionary<Guid, (TodoTask Task, string State, Border Row)> taskRows = [];
    private List<TodoTask> visibleTasks = [];
    private string? listFilter;
    private bool selectingTasks;
    private bool refreshingLists;
    private bool changingReviewFilters;
    private int visibleTaskLimit = 80;
    private HwndSource? hotkeySource;
    private readonly QuickAddRegistration hotkey = new();
    internal bool HotkeyActive => hotkey.Active;
    internal string[] AvailableTaskLists => TaskListNames().ToArray();
    private Window? quickAddWindow;

    private string? SelectedTaskList => listFilter == InboxKey || IsSmart ? null : listFilter;
    private bool MatchesSelectedList(TodoTask task) => IsSmart ? CurrentSmart?.Matches(task, DateOnly.FromDateTime(DateTime.Today), EffectiveList(task.ListName)) == true : listFilter is null ||
        string.Equals(SelectedTaskList, EffectiveList(task.ListName), StringComparison.CurrentCultureIgnoreCase);

    private void InitializePlanner()
    {
        if (cloudSync is { } cloud) cloud.StateChanged += RefreshPlannerCloudState;
        RefreshPlannerCloudState();
        RefreshSyncSummary();
        ApplyCompactMode();
        SourceInitialized += (_, _) =>
        {
            hotkeySource = (HwndSource)PresentationSource.FromVisual(this);
            hotkeySource.AddHook(QuickAddHotkeyMessage);
            ApplyQuickAddHotkey();
            if (!RegisterSearch(Studio.SystemSearch, Studio.Keys.GetValueOrDefault("search","Ctrl+K")))
                Dispatcher.BeginInvoke(()=>NotifyStudio("全局搜索快捷键已被占用","仍可在 MoChi Todo 窗口内使用搜索。"));
        };
        Closed += (_, _) =>
        {
            if (cloudSync is { } current) current.StateChanged -= RefreshPlannerCloudState;
            if (hotkeySource is not null && !hotkeySource.IsDisposed)
            {
                searchHotkey.Set(hotkeySource.Handle,false,0,0);
                hotkey.Set(hotkeySource.Handle, false, 0, 0);
                hotkeySource.RemoveHook(QuickAddHotkeyMessage);
            }
        };
        DataObject.AddPastingHandler(TaskInput, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is string pasted && pasted.TrimEnd().Contains('\n'))
            { e.CancelCommand(); BulkInput(pasted); }
        });
        InitializeReminders();
    }

    private void ApplyCompactMode()
    {
        var visibility = appSettings?.State.CompactMode == true ? Visibility.Collapsed : Visibility.Visible;
        BannerRow.MinHeight = visibility == Visibility.Visible ? AppSettings.MinBannerHeight : 0;
        BannerRow.MaxHeight = visibility == Visibility.Visible ? appSettings?.State.BannerHeight ?? AppSettings.DefaultBannerHeight : 0;
        AnimeBanner.Visibility = MediaFooter.Visibility = visibility;
    }

    private void ApplyQuickAddHotkey()
    {
        if (appSettings is {} store)
            RegisterQuickAdd(store.State.QuickAddHotkey, store.State.HotkeyModifiers, store.State.HotkeyCode);
    }

    internal bool RegisterQuickAdd(bool enabled, uint modifiers, uint code) =>
        hotkeySource is { IsDisposed: false } source && hotkey.Set(source.Handle, enabled, modifiers, code);

    private IntPtr QuickAddHotkeyMessage(IntPtr window, int message, IntPtr key, IntPtr data, ref bool handled)
    {
        if (message==0x0312 && searchHotkey.Active && key==(IntPtr)searchHotkey.Id)
        {
            handled=true;
            Dispatcher.BeginInvoke(()=>{
                if (exitRequested || importing) return;
                var activeViewer=Application.Current.Windows.OfType<PlaylistImageViewer>().FirstOrDefault(v=>v.IsVisible);
                if (activeViewer==null && ComponentDispatcher.IsThreadModal) return;
                if (activeViewer!=null && !activeViewer.IsEnabled) return;
                RestoreFromTray();
                GlobalSearch((Window?)activeViewer??this);
            });
        }
        if (message == 0x0312 && hotkey.Active && key == (IntPtr)hotkey.Id)
        {
            handled = true;
            if (!ComponentDispatcher.IsThreadModal) Dispatcher.BeginInvoke(OpenQuickAdd);
        }
        return IntPtr.Zero;
    }

    private void OpenQuickAdd()
    {
        if (importing || exitRequested) return;
        if (quickAddWindow is { } previous) { previous.Activate(); return; }
        var panel = new StackPanel { Margin = new Thickness(16) };
        var input = new TextBox { Height = 35, MaxLength = 200,
            VerticalContentAlignment = VerticalAlignment.Center };
        var hint = new TextBlock { Text = "写下待办，例如 明天下午三点 交材料", TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 10) };
        var add = CloudSyncDialog.MakeButton("添加待办");
        add.IsDefault = true;
        add.IsEnabled = false;
        var cancel = CloudSyncDialog.MakeButton("取消");
        cancel.IsCancel = true;
        var actions = new WrapPanel();
        actions.Children.Add(add);
        actions.Children.Add(cancel);
        panel.Children.Add(input);
        panel.Children.Add(hint);
        panel.Children.Add(actions);
        var dialog = new Window { Title = "快速添加", Width = 370, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize, Content = panel,
            Topmost = true };
        cancel.Click += (_, _) => dialog.Close();
        bool useDate = true;
        input.TextChanged += (_, _) =>
        {
            add.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
            var suggestion = TaskOrganization.ParseQuickAdd(input.Text, DateOnly.FromDateTime(DateTime.Today));
            hint.Text = suggestion is { } match ? FormatQuickDate(match) : "直接输入标题，或在开头写日期和时间";
            useDate = suggestion is not null;
        };
        hint.MouseLeftButtonUp += (_, _) =>
        {
            if (!useDate) return;
            useDate = false;
            hint.Text = "将原样保存为标题";
        };
        add.Click += (_, _) =>
        {
            string text = input.Text.Trim();
            if (text.Length == 0) return;
            var task = new TodoTask { Id = Guid.NewGuid(), Text = text, CreatedAt = DateTimeOffset.Now };
            if (useDate && TaskOrganization.ParseQuickAdd(text, DateOnly.FromDateTime(DateTime.Today)) is { } match)
                (task.Text, task.PlannedDate, task.ReminderAt) = (match.Title, match.Date, match.Reminder);
            task.ListName = NewTaskList(quick: true);
            SetTaskDefaults(task);
            tasks.Insert(0, task);
            if (SaveAndRefresh()) dialog.Close();
            else tasks.Remove(task);
        };
        dialog.Loaded += (_, _) => input.Focus();
        dialog.Closed += (_, _) => quickAddWindow = null;
        quickAddWindow = dialog;
        dialog.Show();
        dialog.Activate();
    }

    private static string FormatQuickDate((string Title, DateOnly Date, DateTimeOffset? Reminder) match) =>
        $"{match.Title}  ·  计划 {match.Date:MM-dd}" +
        (match.Reminder is { } at ? $"  ·  提醒 {at:HH:mm}" : "");

    private bool ApplyQuickDate(TodoTask task)
    {
        if (TaskOrganization.ParseQuickAdd(task.Text, DateOnly.FromDateTime(DateTime.Today)) is not { } suggested)
            return true;
        var choice = MessageBox.Show(this, FormatQuickDate(suggested) + "\n\n应用识别出的日期和时间？",
            "快速安排", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.Yes)
            (task.Text, task.PlannedDate, task.ReminderAt) = (suggested.Title, suggested.Date, suggested.Reminder);
        return choice != MessageBoxResult.Cancel;
    }

    private IEnumerable<string> AllListNames() => (appSettings?.State.TaskLists ?? []).Concat(cloudSync?.ProfileLists ?? [])
        .Concat(tasks.Select(t => t.ListName)
        .OfType<string>()).Concat(Folders.Names).Select(name => Folders.Resolve(name))
        .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);
    private FolderCatalog Folders { get; set; } = new([]);
    private string catalogSignature = "";
    private void ReadFolderCatalog()
    {
        var marks = (appSettings?.State.FolderMarks ?? []).Concat(cloudSync?.ProfileFolderMarks ?? []).ToArray();
        string signature = string.Join('\n', marks);
        if (signature == catalogSignature) return;
        catalogSignature = signature;
        Folders = new FolderCatalog(marks);
        if (listFilter is not null && listFilter != InboxKey && !IsSmart)
            listFilter = Folders.Archived(listFilter) ? null : Folders.Resolve(listFilter);
    }
    private string? EffectiveList(string? name) => name is null ? null : Folders.Resolve(name);
    private IEnumerable<string> TaskListNames() => AllListNames().Where(name => !Folders.Archived(name));

    private void RefreshTaskLists()
    {
        if (TaskListInput is null) return;
        ReadFolderCatalog();
        if (cloudSync is { } service) service.LocalFolderMarks = (appSettings?.State.FolderMarks ?? []).ToArray();
        cloudSync?.SetLocalLists(appSettings?.State.TaskLists ?? []);
        var names = TaskListNames().ToArray();
        var keys = new string?[] { null, InboxKey }.Concat(names).Concat(SmartKeys()).ToArray();
        if (TaskListInput.ItemsSource is IEnumerable<ComboBoxItem> old &&
            old.Select(item => item.Tag as string).SequenceEqual(keys)) return;
        refreshingLists = true;
        TaskListInput.ItemsSource = keys.Select(key => new ComboBoxItem { Tag = key,
            Content = key is null ? "所有清单" : key == InboxKey ? "收件箱" : key.StartsWith(SmartPrefix) ? "◇ " + SmartName(key) : key }).ToArray();
        TaskListInput.SelectedIndex = Math.Max(0, Array.IndexOf(keys, listFilter));
        refreshingLists = false;
    }

    private void TaskListChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingLists || TasksPanel is null) return;
        listFilter = (TaskListInput.SelectedItem as ComboBoxItem)?.Tag as string;
        if (IsSmart) { filter = "all"; DateViewInput.SelectedIndex = 0; SearchInput.Clear(); }
        visibleTaskLimit = 80;
        Refresh();
    }

    private void AddTaskList()
    {
        if (appSettings is null) return;
        var input = new TextBox { Height = 34, MaxLength = 40, VerticalContentAlignment = VerticalAlignment.Center };
        if (!ConfirmPlannerOptions("新建清单", "清单名称", input)) return;
        var name = TaskOrganization.ListName(input.Text);
        if (name is null) return;
        if (Folders.Archived(name) || EffectiveList(name) != name) { MessageBox.Show(this, "名称已用于归档或重命名的清单"); return; }
        try
        {
            appSettings.Change(settings => settings.TaskLists.Add(name));
            NotifyCatalogSaved();
            listFilter = TaskListNames().First(candidate => string.Equals(candidate, name, StringComparison.CurrentCultureIgnoreCase));
            TaskListInput.ItemsSource = null;
            Refresh();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "清单保存失败"); }
    }

    private bool ConfirmPlannerOptions(string title, string? label, Control input, Window? owner = null,
        Func<bool>? canSubmit = null)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        if (!string.IsNullOrWhiteSpace(label))
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 7) });
        panel.Children.Add(input);
        var controls = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var save = CloudSyncDialog.MakeButton("确定");
        save.IsDefault = true;
        if (input is TextBox required)
        {
            save.IsEnabled = !string.IsNullOrWhiteSpace(required.Text);
            required.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(required.Text);
        }
        var cancel = CloudSyncDialog.MakeButton("取消");
        cancel.IsCancel = true;
        controls.Children.Add(save);
        controls.Children.Add(cancel);
        panel.Children.Add(controls);
        var dialog = new Window { Title = title, Owner = owner ?? this, Width = title switch {
            "桌面、主题与快捷键" => 508, "图源偏好与离线图片" => 462, "截止时间与安排" => 485, _ => 340 }, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Content = panel };
        save.Click += (_, _) => { if (canSubmit?.Invoke() != false) dialog.DialogResult = true; };
        dialog.Loaded += (_, _) => input.Focus();
        return dialog.ShowDialog() == true;
    }

    private void RevealReviewedTask(Guid id)
    {
        if (tasks.Find(t => t.Id == id) is not { } task) return;
        changingReviewFilters = true;
        try
        {
            RefreshTaskLists();
            string key = EffectiveList(task.ListName) ?? InboxKey;
            TaskListInput.SelectedItem = TaskListInput.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals(item.Tag as string, key, StringComparison.CurrentCultureIgnoreCase)) ?? TaskListInput.Items[0];
            SearchInput.Clear();
            DateViewInput.SelectedIndex = 0;
            filter = task.TrashedAt != null ? "trash" : task.ArchivedAt != null ? "archive" : task.Done ? "done" : "pending";
        }
        finally { changingReviewFilters = false; }
        Refresh(id);
        if (!taskRows.TryGetValue(id, out var target) || target.Row.Parent != TasksPanel) return;
        var row = target.Row;
        Activate();
        TasksPanel.UpdateLayout();
        row.Focusable = true;
        KeyboardNavigation.SetIsTabStop(row, false);
        row.Focus();
        row.BringIntoView(new Rect(0, 0, row.ActualWidth, Math.Min(row.ActualHeight, TaskScrollViewer.ViewportHeight)));
        var highlight = new ObjectAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(2), FillBehavior = FillBehavior.Stop };
        highlight.KeyFrames.Add(new DiscreteObjectKeyFrame(Brush("#F4E2EE"), KeyTime.FromTimeSpan(TimeSpan.Zero)));
        row.BeginAnimation(Border.BackgroundProperty, highlight);
    }

    private void RenderPlannerRows(List<TodoTask> visible, DateOnly today, Guid? revealTaskId)
    {
        visibleTasks = visible;
        bool agenda = dateView == "agenda" && filter is not ("trash" or "archive");
        IEnumerable<TodoTask> ordered = agenda ? visible.OrderBy(task => task.PlannedDate >= today)
            .ThenByDescending(task => task.Priority).ThenBy(task => task.PlannedDate) : appSettings?.State.TaskSort switch
            {
                "date" => visible.OrderBy(t => t.PlannedDate is null).ThenBy(t => t.PlannedDate),
                "priority" => visible.OrderByDescending(t => t.Priority).ThenBy(t => t.PlannedDate is null).ThenBy(t => t.PlannedDate),
                "newest" => visible.OrderByDescending(t => t.CreatedAt),
                "title" => visible.OrderBy(t => t.Text, StringComparer.CurrentCultureIgnoreCase),
                _ => visible
            };
        if (revealTaskId is Guid idToReveal)
        {
            var sorted = ordered.ToList();
            visibleTaskLimit = Math.Max(visibleTaskLimit, sorted.FindIndex(t => t.Id == idToReveal) + 1);
            ordered = sorted;
        }
        string? lastHeading = null;
        foreach (var task in ordered.Take(visibleTaskLimit))
        {
            if (agenda)
            {
                string heading = task.PlannedDate < today ? "逾期" : "今天";
                if (lastHeading != heading)
                {
                    lastHeading = heading;
                    TasksPanel.Children.Add(new TextBlock { Text = heading, Margin = new Thickness(3, 7, 0, 7),
                        FontWeight = FontWeights.SemiBold, Foreground = Ink });
                }
            }
            string rowState = System.Text.Json.JsonSerializer.Serialize(task.WithoutFiles()) + $"|{task.Attachments?.Count}|{appSettings?.State.TaskSort}|{filter}|{dateView}|{selectingTasks}|" +
                $"{EffectiveList(task.ListName)}|{expandedTasks.Contains(task.Id)}|{selectedTasks.Contains(task.Id)}|{today:yyyy-MM-dd}|{TaskSchedule(task,false)}";
            if (!taskRows.TryGetValue(task.Id, out var cached) || !ReferenceEquals(task, cached.Task) || cached.State != rowState)
                taskRows[task.Id] = cached = (task, rowState, task.TrashedAt is null ? CreateTaskRow(task) : CreateTrashRow(task));
            TasksPanel.Children.Add(cached.Row);
        }
        var active = tasks.Select(task => task.Id).ToHashSet();
        foreach (Guid id in taskRows.Keys.Where(id => !active.Contains(id)).ToArray()) taskRows.Remove(id);
        if (visible.Count > visibleTaskLimit)
        {
            var more = CloudSyncDialog.MakeButton($"显示更多（还剩 {visible.Count - visibleTaskLimit} 条）");
            more.Click += (_, _) => { visibleTaskLimit += 80; Refresh(); };
            TasksPanel.Children.Add(more);
        }
    }

    private Border CreateTrashRow(TodoTask task)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = task.Text, FontSize = UiTypography.FromPoints(13.25), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = $"移入回收站 {task.TrashedAt?.ToLocalTime():MM-dd HH:mm}", Margin = new Thickness(0, 4, 0, 6) });
        var buttons = new WrapPanel();
        var restore = CloudSyncDialog.MakeButton("恢复待办");
        restore.Click += (_, _) => ChangeTask(() => task.TrashedAt = null, "已恢复待办");
        var purge = CloudSyncDialog.MakeButton("彻底删除");
        purge.Click += (_, _) =>
        {
            if (MessageBox.Show(this, $"彻底删除“{task.Text}”？此操作会同步到其他设备。", "确认彻底删除",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var index = tasks.IndexOf(task);
            tasks.Remove(task);
            if (!SaveAndRefresh()) { tasks.Insert(index, task); Refresh(); }
        };
        buttons.Children.Add(restore);
        buttons.Children.Add(purge);
        panel.Children.Add(buttons);
        return new Border { Child = panel, CornerRadius = new CornerRadius(14), Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 7), Background = Brush("#FFF7FB") };
    }

    private void OpenPlanningMenu(Button anchor, TodoTask task, IReadOnlyList<(string Label, Action Run)>? shortcuts)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        if (shortcuts is { Count: > 0 })
        {
            foreach (var shortcut in shortcuts) AddMenuAction(menu, shortcut.Label, shortcut.Run);
            menu.Items.Add(new Separator());
        }
        if (!task.Done) AddMenuAction(menu, "开始专注…", () => StartFocus(task));
        AddMenuAction(menu, "截止时间与安排…", () => EditPlan(task));
        AddMenuAction(menu, $"附件…（{task.Attachments?.Count ?? 0}）", () => ManageFiles(task.Id));
        AddMenuAction(menu, "查看完整时间…", () => MessageBox.Show(this, TaskTimes(task, true), task.Text));
        AddMenuAction(menu, "复制为新待办", () => DuplicateTask(task));
        AddMenuAction(menu, "这条待办的操作记录…", () => OpenHistory(task.Id));
        if (!task.Done && task.GeneratedNextId is null && TaskWorkspace.SeriesTemplate(task).RepeatKind != "none")
            AddMenuAction(menu, "跳过这一期", () => SkipOccurrence(task));
        menu.Items.Add(new Separator());
        AddMenuAction(menu, "设为今天", () => Reschedule([task], DateOnly.FromDateTime(DateTime.Today)));
        AddMenuAction(menu, "改到明天", () => Reschedule([task], DateOnly.FromDateTime(DateTime.Today.AddDays(1))));
        AddMenuAction(menu, "改到下周", () => Reschedule([task], DateOnly.FromDateTime(DateTime.Today.AddDays(7))));
        AddMenuAction(menu, "清除计划日期", () => Reschedule([task], null));
        menu.Items.Add(new Separator());
        AddMenuAction(menu, "高级重复…", () => FlexibleRepeat(task));
        AddMenuAction(menu, "设置提醒…", () => EditReminder(task));
        if (task.ReminderAt is not null) AddMenuAction(menu, "稍后提醒或关闭…", () => DecideReminder(task));
        if (task.ReminderAt is not null) AddMenuAction(menu, "清除提醒", () => ChangeTask(() => task.ReminderAt = null, "提醒已清除"));
        AddListActions(menu, [task]);
        var priority = new MenuItem { Header = "优先级" };
        for (int value = 3; value >= 0; value--)
        {
            int next = value;
            var item = new MenuItem { Header = TaskOrganization.PriorityLabel(next), IsCheckable = true, IsChecked = task.Priority == next };
            item.Click += (_, _) => ChangeTask(() => task.Priority = next, "优先级已更新");
            priority.Items.Add(item);
        }
        menu.Items.Add(priority);
        menu.IsOpen = true;
    }

    private static void AddMenuAction(ItemsControl menu, string label, Action action)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void AddListActions(ItemsControl menu, IReadOnlyList<TodoTask> chosen)
    {
        var lists = new MenuItem { Header = "移到清单" };
        AddMenuAction(lists, "收件箱", () => MoveTasks(chosen, null));
        foreach (string name in TaskListNames()) AddMenuAction(lists, name, () => MoveTasks(chosen, name));
        menu.Items.Add(lists);
    }

    private void MoveTasks(IReadOnlyList<TodoTask> chosen, string? destination) => ChangeTask(() =>
    {
        foreach (var task in chosen) task.ListName = destination;
    }, $"已移动 {chosen.Count} 条待办");

    private void Reschedule(IReadOnlyList<TodoTask> chosen, DateOnly? date) => ChangeTask(() =>
    {
        foreach (var task in chosen)
        {
            task.ReminderAt = TaskFeatures.MoveReminder(task.ReminderAt, task.PlannedDate, date);
            if (task.RepeatKind == "monthly" && task.PlannedDate != date) task.MonthAnchorDay = date?.Day;
            task.PlannedDate = date;
        }
    }, date is null ? "计划日期已清除" : $"已改期至 {date:MM-dd}");

    private void SelectTasks_Click(object sender, RoutedEventArgs e)
    {
        selectingTasks = !selectingTasks;
        selectedTasks.Clear();
        SelectTasksButton.Content = selectingTasks ? "结束多选" : "多选";
        ManageSelectionButton.Content = "批量操作";
        ManageSelectionButton.Visibility = selectingTasks ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    private void ToggleSelected(Guid id, Button check)
    {
        if (!selectedTasks.Add(id)) selectedTasks.Remove(id);
        check.Content = selectedTasks.Contains(id) ? "✓" : "";
        ManageSelectionButton.Content = selectedTasks.Count > 0 ? $"批量操作 ({selectedTasks.Count})" : "批量操作";
    }

    private void ManageSelection_Click(object sender, RoutedEventArgs e)
    {
        var chosen = tasks.Where(task => task.TrashedAt is null && selectedTasks.Contains(task.Id)).ToList();
        var menu = new ContextMenu { PlacementTarget = ManageSelectionButton };
        AddMenuAction(menu, "选择当前筛选结果", () =>
        {
            selectedTasks.UnionWith(visibleTasks.Where(task => task.TrashedAt is null).Select(task => task.Id));
            ManageSelectionButton.Content = $"批量操作 ({selectedTasks.Count})";
            Refresh();
        });
        if (chosen.Count > 0)
        {
            AddMenuAction(menu, "标记所选为完成", () => ChangeTask(() =>
            {
                foreach (var item in chosen.Where(t => !t.Done)) ApplyCompleted(item);
            }, "批量完成待办"));
            AddMenuAction(menu, "全部改到明天", () => Reschedule(chosen, DateOnly.FromDateTime(DateTime.Today.AddDays(1))));
            AddMenuAction(menu, "全部改到下周", () => Reschedule(chosen, DateOnly.FromDateTime(DateTime.Today.AddDays(7))));
            AddMenuAction(menu, "清除计划日期", () => Reschedule(chosen, null));
            AddListActions(menu, chosen);
            AddMenuAction(menu, "移到回收站", () =>
            {
                selectedTasks.Clear();
                ManageSelectionButton.Content = "批量操作";
                ChangeTask(() => { foreach (var task in chosen) task.TrashedAt = DateTimeOffset.Now; }, $"已回收 {chosen.Count} 条待办");
            });
        }
        menu.IsOpen = true;
    }

    private void ToggleCompleted(TodoTask task, bool completeOnly = false)
    {
        if (task.TrashedAt is not null || completeOnly && task.Done) return;
        ChangeTask(() => ApplyCompleted(task), task.Done ? "已改回待办，可撤销" : "已完成，可撤销");
    }

    private void ApplyCompleted(TodoTask task)
    {
            task.Done = !task.Done;
            if (task.Done) PetJump();
            task.CompletedAt = task.Done ? DateTimeOffset.Now : null;
            if (task.Done &&
                (task.GeneratedNextId is not { } generatedId || !tasks.Any(item => item.Id == generatedId)) &&
                TaskFeatures.CreateNextTask(task, DateOnly.FromDateTime(DateTime.Today), DateTimeOffset.Now) is { } next)
            {
                task.GeneratedNextId = next.Id;
                tasks.Insert(tasks.IndexOf(task), next);
            }
            else if (task.Done && task.Recurrence?.EndsOn is not null) task.GeneratedNextId ??= TaskFeatures.RepeatedId(task.Id);
    }

    private void RefreshSyncSummary()
    {
        if (SyncSummaryButton is null) return;
        if (cloudSync is not { IsConfigured: true } cloud)
        {
            SyncActionLabel.Text = phoneSync?.Enabled == true ? "局域网同步" : "本机保存";
            LastCloudSyncLabel.Visibility = Visibility.Collapsed;
            SyncSummaryButton.IsEnabled = true;
            SyncSummaryButton.ToolTip = "账号云同步设置";
            System.Windows.Automation.AutomationProperties.SetName(SyncSummaryButton, SyncActionLabel.Text);
            return;
        }
        bool busy = exchangeRunning || cloud.Busy;
        SyncActionLabel.Text = busy ? "同步中…" : "手动同步";
        SyncSummaryButton.IsEnabled = !busy;
        DateTime? last = cloud.LastSync?.At.LocalDateTime;
        LastCloudSyncLabel.Text = last is { } time
            ? $"上次 {time.ToString(time.Date == DateTime.Today ? "HH:mm:ss" : "M/d HH:mm", CultureInfo.InvariantCulture)}"
            : "尚未同步";
        LastCloudSyncLabel.Visibility = Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetName(SyncSummaryButton, $"{SyncActionLabel.Text}，{LastCloudSyncLabel.Text}");

        var details = new List<string>
        {
            last is { } previous ? $"上次成功同步 {previous:yyyy-MM-dd HH:mm:ss}" : "尚无成功同步记录",
            cloud.NeedsLogin ? "登录已过期，点击重新登录" : cloud.IsPaused ? "同步已暂停，点击管理云同步" : cloud.Status
        };
        if (libraryStatus.Length > 0) details.Add(libraryStatus);
        if (appSettings?.State.NextCloudSyncAt is { } next) details.Add($"下次自动同步 {next:MM-dd HH:mm}");
        SyncSummaryButton.ToolTip = string.Join("\n", details);
    }

    private void RefreshPlannerCloudState()
    {
        string prior = catalogSignature;
        RefreshTaskLists();
        if (prior != catalogSignature && TasksPanel is not null) Refresh();
        else RefreshSyncSummary();
    }

    private async void ManualSync_Click(object sender, RoutedEventArgs e) => await RunManualSyncAsync();

    private async Task RunManualSyncAsync()
    {
        if (cloudSync is not { IsConfigured: true, IsPaused: false, NeedsLogin: false })
        {
            await ShowCloudSyncAsync(this);
            return;
        }
        await SyncCloudAsync();
    }

    private void OpenToday()
    {
        filter = "all";
        listFilter = null;
        TaskListInput.SelectedIndex = 0;
        DateViewInput.SelectedIndex = 1;
        visibleTaskLimit = 80;
        Refresh();
    }
}
