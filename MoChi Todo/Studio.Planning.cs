using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MoChiTodo;

public sealed partial class StudioOptions
{
    public DateOnly ReviewDate {get;set;}
    public List<string> TodaySeen {get;set;}=[];
    public int Workdays { get; set; } = 31;
    public bool AvoidRest { get; set; }
    public int Budget { get; set; } = 480;
    public int StartHour { get; set; } = 9;
    public bool PauseOnLock { get; set; } = true;
    public bool SmartSources { get; set; }
    public bool AutoFolders { get; set; }
    public bool NearDuplicates { get; set; }
    public List<string> Followed { get; set; } = [];
    public int Motion { get; set; } = 2;
    public Dictionary<string,string> Colors { get; set; } = [];
    public bool AutoColor { get; set; }
    public List<string> Modules { get; set; } = [];
    public List<string> HideModules { get; set; } = [];
    public List<string> HideActions { get; set; } = [];
    public List<string> TopActions { get; set; } = [];
    public Dictionary<string, Rect> Windows { get; set; } = [];
    internal void NormalizeExtras()
    {
        if (Workdays is < 1 or > 127) Workdays = 31;
        StartHour = Math.Clamp(StartHour,0,23); Budget = Math.Clamp(Budget,15,1440);
        Colors ??= []; Modules ??= []; HideModules ??= []; HideActions ??= []; TopActions ??= []; Windows ??= [];
        TodaySeen ??= []; Risks ??= []; Followed ??= []; PetRoster ??= []; RotationIds ??= [];
        PetSize = Math.Clamp(PetSize,50,250); PetAlpha = Math.Clamp(PetAlpha,25,100);
        Motion = Math.Clamp(Motion,0,2);
        Rotate = Math.Clamp(Rotate,0,4); Walk = Math.Clamp(Walk,0,2);
    }
}

public sealed partial class StudioOptions { public List<string> Risks {get;set;} = []; }
public partial class MainWindow
{
    internal static bool Available(TodoTask t) => !t.Done && t.ArchivedAt == null && t.TrashedAt == null;
    private TodoTask? WaitingOn(TodoTask t) => t.Plan?.After is Guid id ? tasks.FirstOrDefault(x => x.Id == id && Available(x)) : null;
    internal static bool WouldCycle(TodoTask t,TodoTask? previous,IEnumerable<TodoTask> all)
    {
        HashSet<Guid> seen = [t.Id];
        while (previous != null)
        {
            if (!seen.Add(previous.Id)) return true;
            previous = previous.Plan?.After is Guid id ? all.FirstOrDefault(x => x.Id == id) : null;
        }
        return false;
    }
    internal static int ProgressOf(TodoTask t) => t.Done ? 100 : Math.Clamp(t.Plan?.Progress ??
        (t.Subtasks.Count == 0 ? 0 : t.Subtasks.Count(s => s.Done)*100 / t.Subtasks.Count),0,100);
    internal static int BlockLength(WorkPlan? p) => p?.Estimate is > 0 and <= 1440 ? p.Estimate : 30;
    private static int StartOf(TimeOnly slot) => slot.Hour * 60 + slot.Minute;
    internal static bool Overlap(int a,int len,int b,int duration) => a < b + duration && b < a + len;
    private bool HasOverlap(TodoTask t, DateOnly date, WorkPlan plan) =>
        plan.Slot is {} slot && tasks.Any(x => x != t && Available(x) && x.PlannedDate is {} day &&
        x.Plan?.Slot is {} start && Math.Abs(day.DayNumber-date.DayNumber) <= 1 &&
        Overlap(StartOf(slot),BlockLength(plan),StartOf(start)+1440*(day.DayNumber-date.DayNumber),BlockLength(x.Plan)));
    private void WorkloadLabels(TodoTask t, List<string> parts)
    {
        if (t.Plan is not {} p) return;
        if (p.Estimate > 0) parts.Add("预计 " + p.Estimate + " 分钟");
        if (!t.Done && (p.Progress.HasValue || t.Subtasks.Count > 0)) parts.Add(ProgressOf(t) + "%");
        if (t.Done) return;
        if (WaitingOn(t) is {} prior) parts.Add("等待「" + prior.Text + "」");
        if (t.PlannedDate is {} date && HasOverlap(t,date,p)) parts.Add("时间冲突");
        if (Risk(t)) parts.Add("时间不足");
    }
    private bool Risk(TodoTask t) => t.Plan is { Deadline: {} end, Estimate: > 0 } p && end > DateTimeOffset.Now &&
        (end-DateTimeOffset.Now).TotalMinutes < p.Estimate * (100-ProgressOf(t))/100d;
    private void CheckWorkload()
    {
        if (presenting || appSettings?.State.IsQuiet(DateTime.Now) != false) return;
        foreach(var t in tasks.Where(t => Available(t) && Risk(t) && t.Plan!.Alerts is {Length:>0}))
        {
            var key = $"{t.Id:N}-{t.Plan!.Deadline!.Value.UtcTicks}";
            if (Studio.Risks.Contains(key)) continue;
            NotifyStudio("距截止时间已不足预计用时",appSettings.State.ShowReminderText ? t.Text : "请检查任务安排");
            SaveStudio(s => {s.Risks.Add(key); if(s.Risks.Count>256)s.Risks.RemoveAt(0);});
        }
    }
    private void ApplyWorkdays()
    {
        TaskFeatures.WorkMask = Studio.Workdays;
        TaskFeatures.SkipRest = Studio.AvoidRest;
    }
    internal void WorkOptions(Window? owner=null)
    {
        var body = new StackPanel();
        var days = "一二三四五六日".Select((x,i)=>Tick(x.ToString(), (Studio.Workdays & 1<<i)!=0)).ToArray();
        Field(body,"工作日",Bar(days));
        var avoid = Tick("重复任务遇休息日顺延",Studio.AvoidRest);
        var pauseLock = Tick("锁屏或休眠时暂停专注", Studio.PauseOnLock);
        body.Children.Add(avoid);body.Children.Add(pauseLock);
        var budget = Options("240","360","480","600","720"); budget.IsEditable=true; budget.Text=Studio.Budget.ToString();
        Field(body,"每日计划上限（分钟）",budget);
        var hour=Options(Enumerable.Range(0,24).Select(x=>$"{x:00}:00").ToArray()); hour.SelectedIndex=Studio.StartHour;
        Field(body,"工作开始时间",hour);
        while(Form("工作日与专注",body,owner))
        {
            var mask = days.Select((x,i)=>x.IsChecked==true?1<<i:0).Sum();
            if(mask==0 || !int.TryParse(budget.Text,out int minutes) || minutes is <15 or >1440)
            { MessageBox.Show("至少选一个工作日，每日计划须为 15–1440 分钟。");continue; }
            SaveStudio(s=>{s.Workdays=mask;s.AvoidRest=avoid.IsChecked==true;s.Budget=minutes;s.StartHour=hour.SelectedIndex;s.PauseOnLock=pauseLock.IsChecked==true;});
            ApplyWorkdays(); break;
        }
    }
    private void TodayPlan()
    {
        var day = TodayDate;
        var active=tasks.Where(Available).ToArray();
        var today=active.Where(t=>t.PlannedDate==day).ToArray();
        var frozen=today.Where(t=>t.Plan?.Slot!=null).ToList();
        int first = Math.Max(Studio.StartHour*60, (int)Math.Ceiling(DateTime.Now.TimeOfDay.TotalMinutes/5)*5);
        var busy=frozen.Select(t=>(at:StartOf(t.Plan!.Slot!.Value),len:BlockLength(t.Plan))).ToList();
        int fixedMinutes=busy.Sum(b=>b.len);
        foreach(var prior in active.Where(t=>t.PlannedDate==day.AddDays(-1) && t.Plan?.Slot!=null))
        {
            int carry=StartOf(prior.Plan!.Slot!.Value)+BlockLength(prior.Plan)-1440;
            if(carry>0)busy.Add((0,carry));
        }
        var assignments=new Dictionary<TodoTask,int>();
        var panel=new StackPanel();
        int load=today.Sum(t=>BlockLength(t.Plan));
        panel.Children.Add(Line($"今日 {today.Length} 项    {load} / {Studio.Budget} 分钟"+(load>Studio.Budget?"    超出 "+(load-Studio.Budget)+" 分钟":""),17));
        panel.Children.Add(Line($"未估时按 30 分钟安排{(TaskFeatures.Working(day)?"":"    今天是休息日")}"));
        foreach (var t in frozen.OrderBy(t=>t.Plan!.Slot))
            panel.Children.Add(Line($"{t.Plan!.Slot:HH:mm}  {t.Text}"+(HasOverlap(t,day,t.Plan)?"   时间冲突":"")));
        panel.Children.Add(Line("建议安排",17));
        foreach(var t in active.Where(t=>(t.PlannedDate==null || t.PlannedDate<=day) && !frozen.Contains(t) && t.Plan?.Stage!=2 && WaitingOn(t)==null)
            .OrderBy(t=>t.Plan?.Deadline ?? DateTimeOffset.MaxValue).ThenByDescending(t=>t.Priority).ThenBy(t=>t.PlannedDate??DateOnly.MaxValue))
        {
            int len=BlockLength(t.Plan), at=first;
            while(at+len<=1440 && busy.Any(b=>Overlap(at,len,b.at,b.len))) at+=5;
            if (at+len>1440 || fixedMinutes+len>Studio.Budget) {panel.Children.Add(Line("未排入    "+t.Text));continue;}
            assignments[t]=at; busy.Add((at,len));fixedMinutes+=len;
            string warn = t.Plan?.Deadline is {} end && DateTime.Today.AddMinutes(at+len)>end.LocalDateTime ? "   超过截止时间":"";
            panel.Children.Add(Line($"{at/60:00}:{at%60:00}    {t.Text}    {len} 分钟{warn}"));
        }
        panel.Children.Add(Line($"确认后安排 {assignments.Count} 项，保留已指定的时刻。"));
        if(!Form("今日工作量与智能安排",panel) || assignments.Count==0 || day!=TodayDate) return;
        ChangeTask(()=>{
            foreach(var (t,at) in assignments)
            {
                if(!tasks.Contains(t)||!Available(t))continue;
                t.ReminderAt=TaskFeatures.MoveReminder(t.ReminderAt,t.PlannedDate,day);
                t.PlannedDate=day; t.Plan=(t.Plan??new WorkPlan(0,null,null,"Local",[])) with {Slot=new TimeOnly(at/60,at%60)};
            }
        },"已安排今日任务，可撤销");
    }
    private void DeferToday()
    {
        var chosen=tasks.Where(t=>Available(t)&&t.PlannedDate==TodayDate).ToArray();
        if(chosen.Length==0){MessageBox.Show("今天没有需要顺延的任务。");return;}
        var panel=new StackPanel(); var date=new DatePicker{SelectedDate=DateTime.Today.AddDays(1)};
        Field(panel,$"将今天未完成的 {chosen.Length} 项移至",date);
        panel.Children.Add(Bar(ToolButton("明天",()=>date.SelectedDate=DateTime.Today.AddDays(1)),ToolButton("下周一",()=>date.SelectedDate=DateTime.Today.AddDays(7-((int)DateTime.Today.DayOfWeek+6)%7))));
        if(Form("顺延今日任务",panel)&&date.SelectedDate is {} d && d>DateTime.Today && d.Year<=9998) Reschedule(chosen,DateOnly.FromDateTime(d));
    }
}
