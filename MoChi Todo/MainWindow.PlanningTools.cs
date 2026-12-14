using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace MoChiTodo;

public partial class MainWindow
{
    private SharedShelf? shelf;
    private const string SmartPrefix = "\u0001smart/";
    private bool IsSmart => listFilter?.StartsWith(SmartPrefix,StringComparison.Ordinal)==true;
    private SmartRule? CurrentSmart => IsSmart ? shelf?.Get(listFilter![1..])?.Deserialize<SmartRule>() : null;
    private IEnumerable<string> SmartKeys() => shelf?.Items("smart").OrderBy(r=>r.Value!["Name"]?.ToString()).Select(r=>"\u0001"+r.Key) ?? [];
    private string SmartName(string key) => shelf?.Get(key[1..])?["Name"]?.ToString() ?? "";
    private static ComboBox Options(params string[] values) => new() { ItemsSource=values, SelectedIndex=0, MinHeight=30 };
    private static void Field(Panel panel,string title,UIElement input)
    {
        double top = panel.Children.Count == 0 ? 0 : 8;
        panel.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, top, 0, 3) });
        panel.Children.Add(input);
    }
    private bool Form(string title,Panel panel, Window? owner = null)
    {
        var host=new ScrollViewer{Content=panel,MaxHeight=Math.Max(180,SystemParameters.WorkArea.Height*.70),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        try{return ConfirmPlannerOptions(title,null,host,owner);}finally{host.Content=null;}
    }
    private void BulkInput(string? initial=null, Guid? split=null, Window? owner = null)
    {
        var parent=tasks.Find(t=>t.Id==split);
        if(initial==null) {try { initial=Clipboard.GetText(); } catch { initial=""; }}
        var body=new StackPanel();
        var lines=new TextBox{Text=initial,Height=130,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap, VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Field(body,"每行一项，可直接改写或删除",lines);
        var mode=Options("分别新建待办","作为一条待办的子任务");
        var title=new TextBox {MaxLength=200,MinHeight=30};
        var destination=Options(new[]{"收件箱"}.Concat(TaskListNames()).ToArray());
        destination.SelectedItem=NewTaskList() ?? "收件箱";
        if(parent==null)
        {
            Field(body,"保存方式",mode); Field(body,"清单",destination);
            var heading=new TextBlock{Text="主待办标题",Visibility=Visibility.Collapsed}; body.Children.Add(heading);
            title.Visibility=Visibility.Collapsed; body.Children.Add(title);
            mode.SelectionChanged+=(_,_)=>heading.Visibility=title.Visibility=mode.SelectedIndex==1 ? Visibility.Visible:Visibility.Collapsed;
        }
        while(Form(parent==null?"批量添加":"拆成子任务",body,owner))
        {
            var items=lines.Text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            bool grouped=parent!=null || mode.SelectedIndex==1;
            if(items.Length==0 || items.Length>100 || items.Any(s=>s.Length>(grouped?120:200)) ||
               (grouped && (parent?.Subtasks.Count??0)+items.Length>500) || (parent==null && grouped && title.Text.Trim().Length==0))
            { MessageBox.Show(this,"请输入 1–100 行，每条待办最多 200 字、子任务最多 120 字。合并时请填写主待办标题，子任务总数上限为 500。"); continue; }
            string? list=destination.SelectedIndex<=0 ? null : destination.SelectedItem as string;
            TodoTask Make(string name) => SetTaskDefaults(new TodoTask { Id=Guid.NewGuid(), CreatedAt=DateTimeOffset.Now, Text=name, ListName=list });
            ChangeTask(()=>
            {
                if(!grouped) tasks.InsertRange(0,items.Select(Make));
                else { var task=parent ?? Make(title.Text.Trim()); task.Subtasks.AddRange(items.Select(s=>new TodoSubtask{Text=s})); if(parent==null)tasks.Insert(0,task); }
            },grouped?$"添加 {items.Length} 条子任务":$"批量添加 {items.Length} 条待办");
            return;
        }
    }
    private void FlexibleRepeat(TodoTask task)
    {
        var p=new StackPanel();
        string[] kinds=["none","daily","weekdays","weekly","monthly","custom"];
        var kind=Options("不重复","每天","工作日","每周","每月","每隔 N 天");kind.SelectedIndex=Math.Max(0,Array.IndexOf(kinds,task.RepeatKind));
        Field(p,"频率",kind);
        var days=new TextBox{Text=task.RepeatEveryDays.ToString(),MaxLength=3};
        var week=new WrapPanel();var checks=new List<CheckBox>();
        for(int i=0;i<7;i++){var c=new CheckBox{Content="一二三四五六日"[i].ToString(),IsChecked=((task.Recurrence?.WeekMask??0)&1<<i)!=0,Margin=new Thickness(2)};week.Children.Add(c);checks.Add(c);}
        var last=new CheckBox{Content="每月最后一个工作日（周一至周五）",IsChecked=task.Recurrence?.LastWorkday==true};
        p.Children.Add(week);p.Children.Add(last);p.Children.Add(days);
        void Adjust(){week.Visibility=kind.SelectedIndex==3?Visibility.Visible:Visibility.Collapsed;last.Visibility=kind.SelectedIndex==4?Visibility.Visible:Visibility.Collapsed;days.Visibility=kind.SelectedIndex==5?Visibility.Visible:Visibility.Collapsed;}
        kind.SelectionChanged+=(_,_)=>Adjust();Adjust();
        var origin=Options("按原计划计算","从实际完成日计算");origin.SelectedIndex=task.Recurrence?.AfterCompletion==true?1:0;Field(p,"下一期",origin);
        var end=new DatePicker{SelectedDate=task.Recurrence?.EndsOn?.ToDateTime(TimeOnly.MinValue)};Field(p,"截止日期（含当天，留空为长期）",end);
        var scope=Options("从这期起","整个系列");Field(p,"应用范围",scope);
        if(!Form("高级重复",p))return;
        if(!int.TryParse(days.Text,out int n)||n is <1 or >365){MessageBox.Show(this,"间隔须为 1–365 天");return;}
        var edit=TaskWorkspace.Clone(task);edit.RepeatKind=kinds[kind.SelectedIndex];edit.RepeatEveryDays=edit.RepeatKind=="custom"?n:1;
        int mask=checks.Select((c,i)=>c.IsChecked==true?1<<i:0).Sum();
        edit.Recurrence=kind.SelectedIndex==0?null:new(kind.SelectedIndex==3?mask:0,kind.SelectedIndex==4&&last.IsChecked==true,origin.SelectedIndex==1,end.SelectedDate is {} day?DateOnly.FromDateTime(day):null);
        ChangeTask(()=>TaskWorkspace.EditSeries(tasks,task,edit,scope.SelectedIndex==0?1:2),"更新重复安排");
    }
    private void SetReminderDecision(TodoTask task,DateTimeOffset? until)
    {
        if(task.ReminderAt is not {} time)return;
        ChangeTask(()=>task.ReminderDecision=new(time,until),until==null?"关闭本次提醒":"稍后提醒");RemoveReminderToast(task.Id);CheckReminders();
    }
    private void DecideReminder(TodoTask task)
    {
        var p=new StackPanel();var choice=Options("10 分钟后","30 分钟后","今晚 20:00","明早 09:00","自定义","关闭本次提醒");
        p.Children.Add(choice);var date=new DatePicker{SelectedDate=DateTime.Today};var time=new TextBox{Text="09:00",MaxLength=5};
        var custom=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,0)};Field(custom,"日期",date);Field(custom,"当地时间（HH:mm）",time);p.Children.Add(custom);
        choice.SelectionChanged+=(_,_)=>custom.Visibility=choice.SelectedIndex==4?Visibility.Visible:Visibility.Collapsed;
        if(!Form("稍后提醒",p))return;
        if(choice.SelectedIndex==5){SetReminderDecision(task,null);return;}
        var now=DateTimeOffset.Now;DateTimeOffset at;
        if(choice.SelectedIndex<=1)at=now.AddMinutes(choice.SelectedIndex==0?10:30);
        else {
            var wall=choice.SelectedIndex==2?DateTime.Today.AddHours(20):DateTime.Today.AddDays(1).AddHours(9);
            if(choice.SelectedIndex==4){
                if(date.SelectedDate is not {} day || !TimeOnly.TryParseExact(time.Text.Trim(),["H:mm","HH:mm"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var clock)){MessageBox.Show(this,"请输入日期和有效时间");return;}
                wall=day.Date+clock.ToTimeSpan();
            }
            if(TimeZoneInfo.Local.IsInvalidTime(wall)){MessageBox.Show(this,"当地没有这个时间");return;}
            at=new DateTimeOffset(wall);
        }
        if(at<=now){MessageBox.Show(this,"请选择将来的时间");return;} SetReminderDecision(task,at);
    }
    private void ManageSmart()
    {
        if(shelf==null)return;
        var panel=new DockPanel{Margin=new Thickness(14)};var actions=new WrapPanel();DockTop(panel,actions);
        var list=new ListBox();panel.Children.Add(list);var win=ToolWindow("智能清单",panel);
        string[] keys=[];
        void Draw(){keys=SmartKeys().ToArray();list.ItemsSource=keys.Select(SmartName).ToArray();}
        void Edit(string? key)
        {
            var old=key==null?null:shelf.Get(key[1..])?.Deserialize<SmartRule>();
            var p=new StackPanel();var name=new TextBox{Text=old?.Name??"",MaxLength=40};
            var date=Options("所有日期","今天","未来七天（含今天）","已逾期","无日期");date.SelectedIndex=old?.Date??0;
            var priority=Options("所有优先级","低及以上","中及以上","高");priority.SelectedIndex=old?.Priority??0;
            var status=Options("未完成","已完成","全部");status.SelectedIndex=old?.Status??0;
            var source=Options(new[]{"全部清单"}.Concat(TaskListNames()).ToArray());source.SelectedItem=old?.List??"全部清单";
            Field(p,"名称",name);Field(p,"日期",date);Field(p,"优先级",priority);Field(p,"状态",status);Field(p,"所属清单",source);
            if(!Form("保存智能清单",p,win)||name.Text.Trim().Length==0)return;
            var rule=new SmartRule(name.Text.Trim(),date.SelectedIndex,priority.SelectedIndex,status.SelectedIndex,source.SelectedIndex>0?source.SelectedItem as string:null);
            shelf.Put(key==null?"smart/"+Guid.NewGuid().ToString("N"):key[1..],JsonSerializer.SerializeToNode(rule)!.AsObject());
            TaskListInput.ItemsSource=null;NotifyCatalogSaved();Refresh();Draw();
        }
        actions.Children.Add(ToolButton("新建",()=>Edit(null)));
        actions.Children.Add(ToolButton("编辑",()=>{if(list.SelectedIndex>=0)Edit(keys[list.SelectedIndex]);}));
        actions.Children.Add(ToolButton("删除",()=>{if(list.SelectedIndex<0)return;string key=keys[list.SelectedIndex];shelf.Put(key[1..],null);if(listFilter==key)listFilter=null;NotifyCatalogSaved();Refresh();Draw();}));
        Draw();win.ShowDialog();
    }
    private void WeeklyReview()
    {
        var body = new DockPanel { Margin = new Thickness(14) };
        var group = Options("本周已完成", "本周推迟至少两次", "还没有计划日期");
        DockTop(body, group);
        // Each button already has a bottom margin so wrapped rows also have breathing room.
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 7) };
        DockTop(body, actions);
        var list = new ListBox { DisplayMemberPath = nameof(TodoTask.Text) };
        body.Children.Add(list);
        var monday = WeekReview.Monday(DateOnly.FromDateTime(DateTime.Today));
        var window = ToolWindow($"本周回顾 · {monday:MM/dd}–{monday.AddDays(6):MM/dd}", body);
        Guid? requested = null;

        void Draw() => list.ItemsSource = tasks.Where(t => WeekReview.Includes(t, group.SelectedIndex, monday))
            .OrderByDescending(t => t.CompletedAt ?? t.CreatedAt).ToList();
        void Act(Action<TodoTask> action)
        {
            if (list.SelectedItem is TodoTask task) { action(task); Draw(); }
        }
        void OpenTask(TodoTask task)
        {
            if (!tasks.Any(t => t.Id == task.Id))
            {
                Draw();
                MessageBox.Show(window, "这条任务已被移除。", "本周回顾");
                return;
            }
            requested = task.Id;
            window.DialogResult = true;
        }

        actions.Children.Add(ToolButton("安排到下周一", () => Act(t => Reschedule([t], monday.AddDays(7)))));
        actions.Children.Add(ToolButton("拆成子任务", () => Act(t => BulkInput("", t.Id, window))));
        actions.Children.Add(ToolButton("移到回收站", () => Act(t => ChangeTask(() => t.TrashedAt = DateTimeOffset.Now, "移到回收站"))));
        group.SelectionChanged += (_, _) => Draw();
        list.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source ||
                ItemsControl.ContainerFromElement(list, source) is not ListBoxItem { Content: TodoTask task }) return;
            e.Handled = true;
            OpenTask(task);
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || list.SelectedItem is not TodoTask task) return;
            e.Handled = true;
            OpenTask(task);
        };
        Draw();
        if (window.ShowDialog() == true && requested is Guid id) RevealReviewedTask(id);
    }
}
