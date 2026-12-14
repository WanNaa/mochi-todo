using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MoChiTodo;

public sealed record TaskAttachment(string Name, byte[] Data);

internal static class TaskWorkspace
{
    internal const int AttachmentBudget = 512 * 1024;
    internal const int LibraryBudget = 8 * 1024 * 1024;
    internal static bool ValidFiles(List<TaskAttachment>? files) => files is null ||
        files.Count <= 8 && files.All(f => f?.Data is { Length: > 0 and <= AttachmentBudget } &&
            f.Name is { Length: > 0 and <= 180 } && !f.Name.Any(char.IsControl) &&
            !f.Name.Contains('/') && !f.Name.Contains('\\')) && files.Sum(f => f.Data.Length) <= AttachmentBudget;
    internal static TodoTask Clone(TodoTask task)
    {
        var copy = task.WithoutFiles();
        // Attachment contents are immutable once picked. Each snapshot owns its collection.
        copy.Attachments = task.Attachments?.ToList();
        copy.SeriesCarry = task.SeriesCarry?.DeepClone().AsObject();
        copy.Subtasks = task.Subtasks.Select(s => new TodoSubtask { Id = s.Id, Text = s.Text, Done = s.Done }).ToList();
        return copy;
    }
    internal static TodoTask Duplicate(TodoTask source)
    {
        var copy = Clone(source);
        copy.Id = Guid.NewGuid();
        copy.CreatedAt = DateTimeOffset.Now;
        copy.Done = false;
        copy.CompletedAt = copy.TrashedAt = copy.ArchivedAt = null;
        copy.FocusDate = null;
        copy.Postponements = null; copy.ReminderDecision = null;
        copy.GeneratedNextId = copy.SeriesId = null;
        copy.SeriesCarry = null;
        foreach (var sub in copy.Subtasks) { sub.Id = Guid.NewGuid(); sub.Done = false; }
        return copy;
    }

    internal static readonly string[] SeriesFields = ["Text", "Note", "Reference", "RepeatKind", "RepeatEveryDays", "Recurrence", "PlannedDate", "ReminderAt"];
    internal static TodoTask SeriesTemplate(TodoTask source)
    {
        if (source.SeriesCarry is not { Count: > 0 } values) return source;
        var node = JsonSerializer.SerializeToNode(source)!.AsObject();
        foreach (string key in SeriesFields.Where(values.ContainsKey)) node[key] = values[key]?.DeepClone();
        node.Remove("SeriesCarry");
        return node.Deserialize<TodoTask>()!;
    }

    internal static List<TodoTask> Members(List<TodoTask> tasks, TodoTask current, bool future)
    {
        var ids = new HashSet<Guid> { current.Id };
        if (!future) ids.Add(current.SeriesId ?? current.Id);
        bool changed;
        do
        {
            changed = false;
            foreach (var item in tasks)
            {
                if (ids.Contains(item.Id))
                {
                    if (item.GeneratedNextId is { } next) changed |= ids.Add(next);
                    if (!future && item.SeriesId is { } root) changed |= ids.Add(root);
                }
                if (!future && (item.GeneratedNextId is { } child && ids.Contains(child) ||
                    item.SeriesId is { } series && ids.Contains(series))) changed |= ids.Add(item.Id);
            }
        } while (changed);
        return tasks.Where(x => ids.Contains(x.Id) && x.TrashedAt is null).ToList();
    }

    // 0 applies to one occurrence, 1 to this and successors, 2 to the full linked series.
    internal static void EditSeries(List<TodoTask> tasks, TodoTask current, TodoTask edited, int scope)
    {
        var old = JsonSerializer.SerializeToNode(current)!.AsObject();
        var next = JsonSerializer.SerializeToNode(edited)!.AsObject();
        var keys = SeriesFields.Where(k => !JsonNode.DeepEquals(old[k], next[k])).ToArray();
        var baseNode = JsonSerializer.SerializeToNode(SeriesTemplate(current))!.AsObject();
        var targets = scope == 0 ? [current] : Members(tasks, current, scope == 1);
        foreach (var target in targets)
        {
            var result = JsonSerializer.SerializeToNode(target)!.AsObject();
            var carry = target.SeriesCarry?.DeepClone().AsObject() ?? new JsonObject();
            foreach (string key in keys)
            {
                if (scope == 0) carry[key] = baseNode[key]?.DeepClone();
                else carry.Remove(key);
                if (target != current && key == "PlannedDate" && target.PlannedDate is { } date &&
                    current.PlannedDate is { } from && edited.PlannedDate is { } to)
                    result[key] = date.AddDays(to.DayNumber - from.DayNumber).ToString("yyyy-MM-dd");
                else if (target != current && key == "ReminderAt" && target.ReminderAt is { } time &&
                    current.ReminderAt is { } was && edited.ReminderAt is { } now)
                    result[key] = JsonValue.Create(time + (now - was));
                else result[key] = next[key]?.DeepClone();
            }
            if (scope != 0 && keys.Contains("PlannedDate") && result["RepeatKind"]?.GetValue<string>() == "monthly")
                result["MonthAnchorDay"] = result["PlannedDate"] is { } planned ? DateOnly.Parse(planned.GetValue<string>(), CultureInfo.InvariantCulture).Day : null;
            result["SeriesCarry"] = carry.Count == 0 ? null : carry;
            tasks[tasks.IndexOf(target)] = result.Deserialize<TodoTask>()!;
        }
    }

    internal static string CalendarFile(IEnumerable<TodoTask> tasks, DateTimeOffset stamp, Func<string, string>? listDisplay = null)
    {
        var result = new StringBuilder();
        void Line(string line)
        {
            int bytes = 0;
            foreach (var rune in line.EnumerateRunes())
            {
                if (bytes + rune.Utf8SequenceLength > 75) { result.Append("\r\n "); bytes = 1; }
                result.Append(rune.ToString());
                bytes += rune.Utf8SequenceLength;
            }
            result.Append("\r\n");
        }
        static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\r\n", "\n").Replace("\r", "\n")
            .Replace("\n", "\\n").Replace(",", "\\,").Replace(";", "\\;");
        Line("BEGIN:VCALENDAR"); Line("VERSION:2.0"); Line("PRODID:-//MoChi Todo//Calendar//ZH"); Line("CALSCALE:GREGORIAN");
        foreach (var t in tasks.Where(t => t.PlannedDate.HasValue && t.TrashedAt is null && t.ArchivedAt is null && !t.Done))
        {
            var date = t.PlannedDate!.Value;
            Line("BEGIN:VEVENT"); Line($"UID:{t.Id:D}@mochi.todo");
            Line("DTSTAMP:" + stamp.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
            Line("DTSTART;VALUE=DATE:" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Line("DTEND;VALUE=DATE:" + date.AddDays(1).ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Line("SUMMARY:" + Escape(t.Text));
            if (t.Note.Length > 0) Line("DESCRIPTION:" + Escape(t.Note));
            if (t.ListName is { } list) Line("CATEGORIES:" + Escape(listDisplay?.Invoke(list) ?? list));
            if (t.ReminderAt is { } alarm)
            {
                Line("BEGIN:VALARM"); Line("ACTION:DISPLAY"); Line("DESCRIPTION:" + Escape(t.Text));
                Line("TRIGGER;VALUE=DATE-TIME:" + alarm.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)); Line("END:VALARM");
            }
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return result.ToString();
    }
}

