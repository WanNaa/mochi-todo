using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using MoChiTodo;

internal static class PlanningLibraryScenarios
{
    internal static void Run(string scratch)
    {
        void Check(bool yes,string message){if(!yes)throw new Exception(message);}
        var mon=new DateOnly(2026,11,23);var now=new DateTimeOffset(2026,11,23,9,0,0,TimeSpan.Zero);
        var task=new TodoTask{Id=Guid.NewGuid(),Text="例行",Priority=3,PlannedDate=mon,RepeatKind="weekly",ReminderAt=now,
            Recurrence=new RepeatOptions(21,false,false,null)};
        Check(TaskFeatures.CreateNextTask(task,mon,now)?.PlannedDate==mon.AddDays(2),"MWF");
        var wed=TaskFeatures.CreateNextTask(task,mon,now)!;
        Check(wed.Id==TaskFeatures.RepeatedId(task.Id) && TaskFeatures.CreateNextTask(wed,mon.AddDays(2),now)?.PlannedDate==mon.AddDays(4),"stable series");
        task.Recurrence=task.Recurrence with {EndsOn=mon.AddDays(1)};Check(TaskFeatures.CreateNextTask(task,mon,now)==null,"end inclusive upper bound");
        task.RepeatKind="monthly";task.PlannedDate=new DateOnly(2026,1,30);task.Recurrence=new(0,true,false,null);
        Check(TaskFeatures.CreateNextTask(task,task.PlannedDate.Value,now)?.PlannedDate==new DateOnly(2026,2,27),"last weekday");
        task.RepeatKind="weekly";task.PlannedDate=mon;task.Recurrence=new(0,false,true,null);
        Check(TaskFeatures.CreateNextTask(task,mon.AddDays(2),now)?.PlannedDate==mon.AddDays(9),"completion anchored");
        var legacy=JsonSerializer.Deserialize<TodoTask>("{\"Text\":\"old\",\"RepeatKind\":\"weekly\",\"PlannedDate\":\"2026-11-23\"}")!;
        Check(!JsonSerializer.Serialize(legacy).Contains("Recurrence") && TaskFeatures.CreateNextTask(legacy,mon.AddDays(2),now)?.PlannedDate==mon.AddDays(7),"legacy");
        var desktop=new List<TodoTask>{task};var phone=TaskWorkspace.Clone(task);
        phone.ReminderDecision=new(now,now.AddMinutes(30));
        var applied=PhoneTaskSync.Apply(desktop,new([new(phone.Id,PhoneTaskSync.Apply(desktop,new([]),now,()=>{}).Tasks.Single().Tag,phone)]),now,()=>{});
        Check(TaskFeatures.Alarm(applied.Tasks[0].Task)==now.AddMinutes(30),"phone snooze reaches PC");
        var dismissed=TaskWorkspace.Clone(phone);dismissed.ReminderDecision=new(now,null);
        applied=PhoneTaskSync.Apply(desktop,new([new(phone.Id,applied.Tasks[0].Tag,dismissed)]),now,()=>{});
        Check(TaskFeatures.Alarm(applied.Tasks[0].Task)==null,"dismissed");
        var morning = new DateTimeOffset(new DateTime(2026, 11, 25, 7, 30, 0, DateTimeKind.Local));
        var quiet = new AppSettings { QuietHours = true, QuietStart = 22 * 60, QuietEnd = 8 * 60 };
        Check(TaskFeatures.UpcomingReminderTime(morning.AddHours(1), morning, null) == morning.AddHours(1) &&
            TaskFeatures.UpcomingReminderTime(morning.AddHours(1).AddSeconds(1), morning, null) == null,
            "Next reminder has an inclusive one-hour window");
        Check(TaskFeatures.UpcomingReminderTime(morning.AddHours(-1), morning, quiet) == morning.AddMinutes(30) &&
            TaskFeatures.UpcomingReminderTime(morning.AddMinutes(5), morning, quiet) == morning.AddMinutes(30),
            "Pending and future quiet-hour reminders preview the actual delivery time");
        quiet.QuietEnd = quiet.QuietStart;
        Check(TaskFeatures.UpcomingReminderTime(morning.AddMinutes(5), morning, quiet) == null,
            "All-day quiet hours leave the reminder slot empty");
        dismissed.ReminderAt=now.AddDays(1);Check(TaskFeatures.Alarm(dismissed)==dismissed.ReminderAt,"old dismissal cannot hide replacement");
        Check(TaskFeatures.CreateNextTask(phone,mon,now)?.ReminderDecision==null,"new occurrence has own alarm");
        var rule=new SmartRule("本周要紧事",2,3,0,null);Check(rule.Matches(task,mon,null),"smart matches");
        task.Done=true;Check(!rule.Matches(task,mon,null),"smart updates on completion");task.Done=false;
        task.PlannedDate=mon.AddDays(7);Check(!rule.Matches(task,mon,null),"seven-day upper bound");
        var start=WeekReview.Monday(mon.AddDays(6));Check(start==mon,"week start");
        task.Postponements=[now,now.AddMinutes(1)];Check(WeekReview.Includes(task,1,mon),"week postpone");task.Done=true;task.CompletedAt=now;Check(WeekReview.Includes(task,0,mon)&&!WeekReview.Includes(task,1,mon),"review completion");
        var journal=new TaskJournal(Path.Combine(scratch,"batch"));var batch=Enumerable.Range(1,5).Select(i=>new TodoTask{Id=Guid.NewGuid(),Text="第"+i+"项"}).ToList();
        journal.Record([],batch,"批量添加",true);var entry=journal.Entries.Single();Check(TaskJournal.Reverse(entry,batch).Count==0&&TaskJournal.Reverse(entry with{Undone=true},[]).Count==5,"atomic undo and redo");
        var a=new SharedShelf(Path.Combine(scratch,"shelfA"));var b=new SharedShelf(Path.Combine(scratch,"shelfB"));var smart=JsonSerializer.SerializeToNode(rule)!.AsObject();
        a.Batch(()=>{for(int i=0;i<19;i++)a.Put("smart/r"+i,smart);});
        int pages=0;while(a.Packet(b.Packet(null).Known) is {Rows.Count:>0} packet){b.Merge(packet.Rows);pages++;}
        Check(pages==3 && b.Items("smart").Count()==19,"paged replica");
        var older=a.Packet(null).Rows.ToList();b.Put("smart/r0",null);var back=b.Packet(a.Packet(null).Known);
        Check(a.Merge(back.Rows)&&a.Get("smart/r0")==null&&!a.Merge(older),"offline deletion survives replay");
        Check(new SharedShelf(Path.Combine(scratch,"shelfA")).Get("smart/r0")==null,"durable tombstone");
        Console.WriteLine("Planning/library tests passed: cross-device alarm, legacy and advanced recurrence, grouped undo, smart rules, weekly review, paged shelf convergence.");
    }
}
