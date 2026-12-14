using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MoChiTodo;

internal static class WorkspaceScenarios
{
    public static void Run(string temporaryFolder)
    {
        void Require(bool ok, string label) { if (!ok) throw new Exception(label); }
        var day = new DateOnly(2027, 1, 31);
        var now = new DateTimeOffset(2027, 1, 31, 9, 0, 0, TimeSpan.Zero);
        var parent = new TodoTask { Id = Guid.NewGuid(), Text = "月末整理", RepeatKind = "monthly", PlannedDate = day,
            Note = "核对", Subtasks = [new TodoSubtask { Text = "封面" }], Attachments = [new TaskAttachment("样例.txt", [0, 255, 27, 60])] };
        var feb = TaskFeatures.CreateNextTask(parent,day,now)!;
        var mar = TaskFeatures.CreateNextTask(feb,feb.PlannedDate!.Value,now)!;
        Require(feb.PlannedDate == new DateOnly(2027,2,28) && mar.PlannedDate == new DateOnly(2027,3,31), "month end chain");
        parent.GeneratedNextId = feb.Id; feb.GeneratedNextId = mar.Id;
        var chain = new List<TodoTask>{parent,feb,mar};
        var edit = TaskWorkspace.Clone(feb); edit.Text = "二月例外"; edit.RepeatKind = "none";
        TaskWorkspace.EditSeries(chain,feb,edit,0);
        var restore = TaskFeatures.CreateNextTask(chain[1],new DateOnly(2027,2,28),now)!;
        Require(chain[1].Text=="二月例外" && restore.Text==parent.Text && restore.PlannedDate==mar.PlannedDate, "one-off does not change future");
        edit=TaskWorkspace.Clone(chain[1]); edit.Note="第二批";
        TaskWorkspace.EditSeries(chain,chain[1],edit,1);
        Require(chain[0].Note=="核对" && chain[1].Note=="第二批" && chain[2].Note=="第二批","from here skips history");
        edit=TaskWorkspace.Clone(chain[2]); edit.Text="统一名称";
        TaskWorkspace.EditSeries(chain,chain[2],edit,2);
        Require(chain.All(t=>t.Text=="统一名称") && TaskWorkspace.SeriesTemplate(chain[1]).Text=="统一名称","full series clears superseded exceptions");
        var duplicate=TaskWorkspace.Duplicate(parent);
        Require(duplicate.Id!=parent.Id && duplicate.Subtasks[0].Id!=parent.Subtasks[0].Id && duplicate.GeneratedNextId is null &&
            duplicate.Attachments![0].Data.SequenceEqual(parent.Attachments![0].Data),"duplicate independent IDs and file bytes");
        Require(TaskWorkspace.ValidFiles(parent.Attachments) && !TaskWorkspace.ValidFiles([new TaskAttachment("../x",[1])]) &&
            !TaskWorkspace.ValidFiles([new TaskAttachment("x",new byte[524289])]),"attachment bounds");
        var phone=new List<TodoTask>(); var add=new PhoneTaskRequest([new(parent.Id,null,parent)]);
        Require(PhoneTaskSync.Valid(add),"LAN accepts attachments");
        var reply=PhoneTaskSync.Apply(phone,add,now,()=>{});
        Require(reply.Tasks[0].Task.Attachments![0].Data.SequenceEqual(new byte[]{0,255,27,60}),"LAN bytes");
        var icsTask=TaskWorkspace.Clone(parent);icsTask.Text=new string('测',50)+",;";icsTask.Note="a\nb";icsTask.ReminderAt=now;
        var ics=TaskWorkspace.CalendarFile([icsTask,new TodoTask{Text="无日期"}],now);
        Require(ics.Split("\r\n").All(line=>Encoding.UTF8.GetByteCount(line)<=75) && ics.Contains("DTEND;VALUE=DATE:20270201") &&
            ics.Contains("TRIGGER;VALUE=DATE-TIME:20270131T090000Z") && ics.Contains("DESCRIPTION:a\\nb") && ics.Contains("\\,\\;") &&
            !ics.Contains("无日期"),"folded unicode iCalendar and alarm");
        var list=new FolderCatalog(["1700000000000\tarchive\tA\t","1700000000001\trename\tA\tB","1700000000002\tarchive\tB\t"]);
        Require(list.Resolve("a")=="B" && list.Archived("A"),"old folder names resolve to archived successor");
        var journal=new TaskJournal(temporaryFolder);var original=TaskWorkspace.Clone(parent);
        var changed=TaskWorkspace.Clone(original);changed.Text="改标题";
        journal.Record([original],[changed],"编辑标题",true);
        var reopened=new TaskJournal(temporaryFolder);
        var other=TaskWorkspace.Clone(changed);other.Note="手机新备注";
        var undone=TaskJournal.Reverse(reopened.Entries[0],[other]);
        Require(undone[0].Text==original.Text && undone[0].Note=="手机新备注","undo preserves unrelated remote field after restart");
        other.Text="手机新标题";
        bool blocked=false;
        try{TaskJournal.Reverse(reopened.Entries[0],[other]);}catch(InvalidOperationException){blocked=true;}
        Require(blocked,"same-field undo blocks");
        reopened.MarkUndone(reopened.Entries[0]); Require(new TaskJournal(temporaryFolder).Entries[0].Undone,"undo recorded");
        var redo=TaskJournal.Reverse(new TaskJournal(temporaryFolder).Entries[0],undone);
        Require(redo[0].Text=="改标题" && redo[0].Note=="手机新备注","redo preserves independent edit");
        Console.WriteLine("Series scope, calendar, folders, attachments, journal and LAN regression checks passed");
    }
}
