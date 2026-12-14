using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MoChiTodo;

public static class TaskFeatures
{
    internal static int WorkMask = 31;
    internal static bool SkipRest;
    internal static bool Working(DateOnly day) => (WorkMask & (1 << (((int)day.DayOfWeek + 6) % 7))) != 0;
    public static TodoTask? CreateNextTask(TodoTask task, DateOnly today, DateTimeOffset now)
    {
        task = TaskWorkspace.SeriesTemplate(task);
        if (task.RepeatKind == "none") return null;
        var anchor = task.PlannedDate ?? today;
        var after = anchor > today ? anchor : today;
        var date = FlexibleDate(task, anchor, after, today);
        return date is not { Year: <= 9998 } next ? null : new TodoTask
        {
            Id = RepeatedId(task.Id), SeriesId = task.SeriesId ?? task.Id, Text = task.Text, CreatedAt = now,
            Plan = task.Plan is {} plan ? plan with { Stage = 0, Progress = null, After = null, Deadline = null } : null,
            PlannedDate = next, RepeatKind = task.RepeatKind,
            MonthAnchorDay = task.RepeatKind == "monthly" ? task.MonthAnchorDay ?? anchor.Day : null,
            RepeatEveryDays = task.RepeatEveryDays, Recurrence = task.Recurrence,
            Note = task.Note, Reference = task.Reference,
            ListName = task.ListName, Priority = task.Priority,
            ReminderAt = MoveReminder(task.ReminderAt, anchor, next),
            Subtasks = task.Subtasks.Select(sub => new TodoSubtask { Id = RepeatedId(task.Id, sub.Id), Text = sub.Text }).ToList()
        };
    }

    internal static DateOnly? FlexibleDate(TodoTask task, DateOnly anchor, DateOnly after, DateOnly today)
    {
        var rule = task.Recurrence;
        if (rule?.AfterCompletion == true) anchor = after = today;
        DateOnly? next;
        try
        {
            if (task.RepeatKind == "weekly" && rule?.WeekMask is > 0 and <= 127)
            {
                var day = after.AddDays(1);
                while ((rule.WeekMask & (1 << (((int)day.DayOfWeek + 6) % 7))) == 0) day = day.AddDays(1);
                next = day;
            }
            else if (task.RepeatKind == "monthly" && rule?.LastWorkday == true)
            {
                DateOnly Last(DateOnly month)
                {
                    var day = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
                    while (!Working(day)) day = day.AddDays(-1);
                    return day;
                }
                next = Last(after);
                if (next <= after) next = Last(after.AddMonths(1));
            }
            else next = NextOccurrence(anchor, task.RepeatKind, task.RepeatEveryDays, after,
                rule?.AfterCompletion == true ? anchor.Day : task.MonthAnchorDay);
            if (SkipRest && next is {} chosen) { while (!Working(chosen)) chosen = chosen.AddDays(1); next = chosen; }
        }
        catch (ArgumentOutOfRangeException) { return null; }
        return rule?.EndsOn is {} end && next > end ? null : next;
    }

    public static DateTimeOffset? Alarm(TodoTask task) =>
        task.ReminderDecision is {} choice && choice.For == task.ReminderAt ? choice.Until : task.ReminderAt;

    internal static DateTimeOffset? UpcomingReminderTime(DateTimeOffset scheduled, DateTimeOffset now, AppSettings? settings)
    {
        var limit = now.AddHours(1);
        if (scheduled > limit) return null;
        var at = scheduled < now ? now : scheduled;
        if (settings?.IsQuiet(at.LocalDateTime) != true) return scheduled > now ? scheduled : null;
        if (settings.QuietStart == settings.QuietEnd) return null;
        // Notifications resume at a local minute boundary. Walk real instants so a clock change is handled too.
        at = at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMinute));
        do { at = at.AddMinutes(1); } while (at <= limit && settings.IsQuiet(at.LocalDateTime));
        return at <= limit ? at : null;
    }

    internal static Guid RepeatedId(Guid current, Guid? subtask = null)
    {
        string input = $"MochiTodo:repeat:v1:{current:D}" + (subtask is { } sub ? $":{sub:D}" : "");
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return Guid.ParseExact(Convert.ToHexString(bytes.AsSpan(0, 16)), "N");
    }

    public static string RepeatLabel(string kind, int days) => kind switch
    {
        "daily" => "每天",
        "weekdays" => "工作日",
        "weekly" => "每周",
        "monthly" => "每月",
        "custom" => $"每 {Math.Clamp(days, 1, 365)} 天",
        _ => "不重复"
    };

    public static string DescribeRepeat(TodoTask task)
    {
        string text=RepeatLabel(task.RepeatKind,task.RepeatEveryDays);
        if(task.Recurrence is not {} r)return text;
        if(task.RepeatKind=="weekly" && r.WeekMask>0) text="每周"+string.Join("、",Enumerable.Range(0,7).Where(i=>(r.WeekMask & 1<<i)!=0).Select(i=>"一二三四五六日"[i]));
        if(task.RepeatKind=="monthly" && r.LastWorkday)text="每月最后一个工作日";
        if(r.AfterCompletion)text+=" · 从完成日算";
        if(r.EndsOn is {} end)text+=" · 至 "+end.ToString("yyyy-MM-dd");
        return text;
    }

    public static DateOnly? NextOccurrence(DateOnly anchor, string kind, int days, DateOnly after, int? monthDay = null)
    {
        if (kind is null or "none") return null;
        if (anchor > after) return anchor;
        int interval = kind switch { "daily" or "weekdays" => 1, "weekly" => 7, "custom" => Math.Clamp(days, 1, 365), _ => 0 };
        if (interval > 0)
        {
            var calculated = anchor.AddDays(((after.DayNumber - anchor.DayNumber) / interval + 1) * interval);
            if (kind == "weekdays")
                while (!Working(calculated)) calculated = calculated.AddDays(1);
            return calculated;
        }
        if (kind == "monthly")
        {
            int day = Math.Clamp(monthDay ?? anchor.Day, 1, 31);
            var candidateMonth = new DateOnly(after.Year, after.Month, 1);
            DateOnly Candidate(DateOnly month) => month.AddDays(Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
            var date = Candidate(candidateMonth);
            if (date <= after || candidateMonth.Year == anchor.Year && candidateMonth.Month == anchor.Month)
            {
                if (candidateMonth.Year >= 9998 && candidateMonth.Month == 12) return null;
                date = Candidate(candidateMonth.AddMonths(1));
            }
            return date;
        }
        throw new ArgumentException("未知的重复规则", nameof(kind));
    }

    public static bool MatchesDate(DateOnly? planned, string view, DateOnly today) => view switch
    {
        "today" => planned == today,
        "tomorrow" => planned == today.AddDays(1),
        "overdue" => planned is { } overdue && overdue < today,
        "agenda" => planned is { } due && due <= today,
        "upcoming" => planned is { } date && date >= today && date <= today.AddDays(7),
        "undated" => planned is null,
        _ => true
    };

    public static DateTimeOffset? MoveReminder(DateTimeOffset? reminder, DateOnly? previous, DateOnly? next)
    {
        if (reminder is null || previous is null) return reminder;
        return next is null ? null : reminder.Value.AddDays(next.Value.DayNumber - previous.Value.DayNumber);
    }
}
