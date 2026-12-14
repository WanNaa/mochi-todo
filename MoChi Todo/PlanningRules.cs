using System;
namespace MoChiTodo;
internal static class WeekReview
{
    internal static DateOnly Monday(DateOnly today)=>today.AddDays(-(((int)today.DayOfWeek+6)%7));
    internal static bool Includes(TodoTask task,int group,DateOnly start)
    {
        bool ThisWeek(DateTimeOffset t){var d=DateOnly.FromDateTime(t.LocalDateTime);return d>=start && d<start.AddDays(7);}
        return task.TrashedAt==null && (group switch {
            0=>task.Done && task.CompletedAt is {} done && ThisWeek(done),
            1=>!task.Done && task.ArchivedAt==null && System.Linq.Enumerable.Count(task.Postponements??[],ThisWeek)>=2,
            _=>!task.Done && task.ArchivedAt==null && task.PlannedDate==null});
    }
}

public sealed record RepeatOptions(int WeekMask, bool LastWorkday, bool AfterCompletion, DateOnly? EndsOn);
public sealed record ReminderDecision(DateTimeOffset For, DateTimeOffset? Until);
public sealed record SmartRule(string Name, int Date, int Priority, int Status, string? List)
{
    public bool Matches(TodoTask task, DateOnly today, string? list) =>
        task.TrashedAt is null && task.ArchivedAt is null && (Status == 2 || task.Done == (Status == 1)) &&
        task.Priority >= Priority && (List is null || string.Equals(List,list,StringComparison.OrdinalIgnoreCase)) &&
        Date switch { 1 => task.PlannedDate == today, 2 => task.PlannedDate >= today && task.PlannedDate < today.AddDays(7),
          3 => task.PlannedDate < today, 4 => task.PlannedDate is null, _ => true };
}
