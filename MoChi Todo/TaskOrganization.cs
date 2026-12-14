using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MoChiTodo;

internal static class TaskOrganization
{
    public static string? ListName(string? value)
    {
        value = value?.Trim();
        return value is { Length: > 0 and <= 40 } && !value.Any(char.IsControl) ? value : null;
    }

    public static string PriorityLabel(int priority) => priority switch
    {
        3 => "高优先级", 2 => "中优先级", 1 => "低优先级", _ => "普通"
    };

    private static readonly Regex QuickDate = new(
        @"^(?<day>今天|明天|后天|下周[一二三四五六日天]|\d{4}-\d{1,2}-\d{1,2})\s*(?:(?<period>上午|中午|下午|晚上)?(?<hour>\d{1,2}|[一二三四五六七八九十两]{1,3})(?:点(?<minute>\d{1,2})?分?|[:：](?<minute>\d{2})))?\s*(?<title>.+)$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static (string Title, DateOnly Date, DateTimeOffset? Reminder)? ParseQuickAdd(string input, DateOnly today)
    {
        var match = QuickDate.Match(input.Trim());
        if (!match.Success || string.IsNullOrWhiteSpace(match.Groups["title"].Value)) return null;
        string day = match.Groups["day"].Value;
        DateOnly date;
        if (day.StartsWith("下周", StringComparison.Ordinal))
        {
            int dayOfWeek = "一二三四五六日天".IndexOf(day[^1]);
            date = today.AddDays(7 - (((int)today.DayOfWeek + 6) % 7) + Math.Min(dayOfWeek, 6));
        }
        else if (day is "今天" or "明天" or "后天") date = today.AddDays(day == "今天" ? 0 : day == "明天" ? 1 : 2);
        else if (!DateOnly.TryParseExact(day, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return null;
        DateTimeOffset? reminder = null;
        if (match.Groups["hour"].Success)
        {
            int hour = ParseHour(match.Groups["hour"].Value);
            string period = match.Groups["period"].Value;
            if (period is "中午" or "下午" or "晚上" && hour < 12) hour += 12;
            _ = int.TryParse(match.Groups["minute"].Value, out int minute);
            if (hour is < 0 or > 23 || minute > 59) return null;
            var wallTime = date.ToDateTime(new TimeOnly(hour, minute));
            reminder = new DateTimeOffset(wallTime, TimeZoneInfo.Local.GetUtcOffset(wallTime));
        }
        return (match.Groups["title"].Value.Trim(), date, reminder);
    }

    private static int ParseHour(string text)
    {
        if (int.TryParse(text, out int hour)) return hour;
        const string numbers = "零一二三四五六七八九";
        text = text.Replace('两', '二');
        int tens = text.IndexOf('十');
        return tens < 0 ? numbers.IndexOf(text[0]) :
            10 * (tens == 0 ? 1 : numbers.IndexOf(text[0])) +
            (tens + 1 < text.Length ? numbers.IndexOf(text[tens + 1]) : 0);
    }

    private static readonly (string Field, string Label)[] EditableFields =
    [
        (nameof(TodoTask.Recurrence), "高级重复"), (nameof(TodoTask.ReminderDecision), "提醒操作"), (nameof(TodoTask.Attachments), "附件"), (nameof(TodoTask.SeriesCarry), "后续重复安排"),
        (nameof(TodoTask.Plan), "截止与进度"),
        (nameof(TodoTask.Text), "标题"), (nameof(TodoTask.Note), "备注"), (nameof(TodoTask.Reference), "链接"),
        (nameof(TodoTask.Done), "完成状态"), (nameof(TodoTask.PlannedDate), "计划日期"), (nameof(TodoTask.ReminderAt), "提醒"),
        (nameof(TodoTask.ListName), "清单"), (nameof(TodoTask.Priority), "优先级"), (nameof(TodoTask.Subtasks), "子任务"),
        (nameof(TodoTask.RepeatKind), "重复规则"), (nameof(TodoTask.RepeatEveryDays), "重复间隔"),
        (nameof(TodoTask.ArchivedAt), "归档"), (nameof(TodoTask.TrashedAt), "回收站"), (nameof(TodoTask.FocusDate), "今日聚焦")
    ];

    public static string ChangedFields(TodoTask? baseline, TodoTask? side)
    {
        if (side is null) return "删除任务";
        if (baseline is null) return "新任务";
        var before = JsonSerializer.SerializeToNode(baseline)!;
        var after = JsonSerializer.SerializeToNode(side)!;
        return string.Join("、", EditableFields.Where(item => !JsonNode.DeepEquals(before[item.Field], after[item.Field]))
            .Select(item => item.Label).DefaultIfEmpty("暂无可见字段差异"));
    }

    public static TodoTask? Merge(TodoTask? baseline, TodoTask? local, TodoTask? remote, bool? preferLocal = null)
    {
        if (local is null || remote is null) return null;
        var ours = JsonSerializer.SerializeToNode(local)!.AsObject();
        var theirs = JsonSerializer.SerializeToNode(remote)!.AsObject();
        if (baseline is null)
        {
            if (local.Id != remote.Id || local.Id.ToString("N")[12] != '8') return null;
            ours.Remove(nameof(TodoTask.CreatedAt));
            theirs.Remove(nameof(TodoTask.CreatedAt));
            return JsonNode.DeepEquals(ours, theirs) ? remote : null;
        }
        var original = JsonSerializer.SerializeToNode(baseline)!.AsObject();
        var result = new JsonObject();
        foreach (string key in original.Select(pair => pair.Key).Concat(ours.Select(pair => pair.Key))
            .Concat(theirs.Select(pair => pair.Key)).Distinct(StringComparer.Ordinal))
        {
            JsonNode? before = original[key], left = ours[key], right = theirs[key];
            bool changedHere = !JsonNode.DeepEquals(before, left);
            if (changedHere && !JsonNode.DeepEquals(before, right) && !JsonNode.DeepEquals(left, right))
            {
                if (preferLocal is null) return null;
                changedHere = preferLocal.Value;
            }
            result[key] = (changedHere ? left : right)?.DeepClone();
            if (result[key] is null && key == nameof(TodoTask.Priority)) result.Remove(key);
        }
        return result.Deserialize<TodoTask>();
    }
}
