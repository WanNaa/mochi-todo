using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MoChiTodo;

internal sealed record JournalChange(Guid Id, string Title, string Fields, TodoTask? Before, TodoTask? After);
internal sealed record JournalEntry(DateTimeOffset At, string Label, List<JournalChange> Changes, bool Reversible, bool Undone = false);

internal sealed class TaskJournal
{
    private readonly string path;
    public List<JournalEntry> Entries { get; private set; }
    public TaskJournal(string folder)
    {
        path = Path.Combine(folder, "task-activity.json");
        Entries = File.Exists(path) ? JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllText(path))
            ?? throw new InvalidDataException("操作记录格式无效") : [];
    }

    public void Record(List<TodoTask> before, List<TodoTask> after, string label, bool local)
    {
        var left = before.ToDictionary(t => t.Id);
        var right = after.ToDictionary(t => t.Id);
        var delta = new List<JournalChange>();
        bool reversible = local && left.Keys.All(right.ContainsKey);
        foreach (Guid id in left.Keys.Union(right.Keys))
        {
            left.TryGetValue(id, out var old);
            right.TryGetValue(id, out var next);
            if (CloudSync.Same(old, next)) continue;
            delta.Add(new(id, (next ?? old)!.Text, TaskOrganization.ChangedFields(old, next),
                reversible ? old : null, reversible ? next : null));
        }
        if (delta.Count == 0) return;
        var entry = new JournalEntry(DateTimeOffset.Now, label, delta, reversible);
        if (JsonSerializer.SerializeToUtf8Bytes(entry).Length > 3_000_000)
            entry = entry with { Reversible = false, Changes = delta.Select(c => c with { Before = null, After = null }).ToList() };
        var purged = left.Keys.Except(right.Keys).ToHashSet();
        var history = Entries.Where(e => !e.Changes.Any(c => purged.Contains(c.Id))).Prepend(entry).Take(60).ToList();
        while (history.Count > 1 && JsonSerializer.SerializeToUtf8Bytes(history).Length > 5_000_000) history.RemoveAt(history.Count - 1);
        Write(history);
    }

    public static List<TodoTask> Reverse(JournalEntry entry, List<TodoTask> current)
    {
        if (!entry.Reversible) throw new InvalidOperationException("这条记录不能撤销");
        var result = current.ToList();
        foreach (var c in entry.Changes)
        {
            int index = result.FindIndex(t => t.Id == c.Id);
            if (entry.Undone && c.Before is null && c.After is not null)
            {
                if (index >= 0) throw new InvalidOperationException("同一待办已经存在，无法重复创建。");
                result.Insert(0, TaskWorkspace.Clone(c.After)); continue;
            }
            if (index < 0 || c.After is null) throw new InvalidOperationException("待办已删除，无法撤销");
            if (c.Before is null)
            {
                if (!CloudSync.Same(result[index], c.After))
                    throw new InvalidOperationException("新建后已有其他修改，请在任务中处理。");
                result.RemoveAt(index);
            }
            else result[index] = TaskOrganization.Merge(entry.Undone ? c.Before : c.After, entry.Undone ? c.After : c.Before, result[index])
                ?? throw new InvalidOperationException("相同字段已有后续修改，请先查看较新的记录。");
        }
        return result;
    }

    public void MarkUndone(JournalEntry entry) => Write(Entries.Select(e => e == entry ? e with { Undone = !entry.Undone } : e).ToList());
    private void Write(List<JournalEntry> next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next));
        File.Move(path + ".tmp", path, true);
        Entries = next;
    }
}
