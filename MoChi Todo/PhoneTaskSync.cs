using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace MoChiTodo;

internal sealed record PhoneTaskEdit(Guid Id, string? Base, TodoTask? Task, bool GenerateNext = false);
internal sealed record PhoneTaskRequest(List<PhoneTaskEdit> Edits, List<string>? FolderMarks = null, List<string>? ListNames = null, ShelfPacket? Library = null, bool SupportsScopes = false, bool IncludeTasks = true);
internal sealed record PhoneTaskVersion(string Tag, TodoTask Task);
internal sealed record PhoneTaskReply(List<PhoneTaskVersion> Tasks, List<Guid> Conflicts, List<string>? FolderMarks = null, List<string>? ListNames = null, string? ChangeToken = null, ShelfPacket? Library = null, bool TasksPaused = false);

internal static class PhoneTaskSync
{
    internal static PhoneTaskReply? ApplyForScope(bool syncTasks, List<TodoTask> tasks, PhoneTaskRequest request,
        DateTimeOffset now, Action save)
    {
        if (syncTasks && request.IncludeTasks) return Apply(tasks, request, now, save);
        // Older phones interpret an empty task snapshot as deletions. They must retry with a scope-aware client.
        return request.SupportsScopes ? new PhoneTaskReply([], [], TasksPaused: true) : null;
    }

    public static bool Valid(PhoneTaskRequest? request) => request?.Edits is { Count: <= 500 } edits &&
        (request.FolderMarks is null || request.FolderMarks.Count <= 500 && request.FolderMarks.All(m => m is { Length: > 0 and <= 130 })) &&
        (request.ListNames is null || request.ListNames.Count <= 100 && request.ListNames.All(n => n is not null && TaskOrganization.ListName(n) == n)) &&
        (request.Library is null || request.Library is { Known: not null, Rows.Count: <= 8 } lib && lib.Rows.All(SharedShelf.Valid)) &&
        edits.All(edit => edit is not null && edit.Id != Guid.Empty &&
            (edit.Base is null || (edit.Base.Length == 64 && edit.Base.All(Uri.IsHexDigit))) &&
            (edit.Task is null || ValidTask(edit.Id, edit.Task))) &&
        edits.Select(edit => edit.Id).Distinct().Count() == edits.Count;

    private static bool ValidTask(Guid id, TodoTask task) => task.Id == id &&
        task.Text is { Length: > 0 and <= 200 } && !string.IsNullOrWhiteSpace(task.Text) &&
        task.Note is { Length: <= 30_000 } && task.Reference is { Length: <= 4_096 } &&
        (task.ListName is null || TaskOrganization.ListName(task.ListName) == task.ListName) &&
        TaskWorkspace.ValidFiles(task.Attachments) && task.Priority is >= 0 and <= 3 &&
        task.RepeatKind is "none" or "daily" or "weekdays" or "weekly" or "monthly" or "custom" &&
        (task.Recurrence is null || task.Recurrence.WeekMask is >=0 and <=127) &&
        (task.Postponements is null || task.Postponements.Count<=64) &&
        task.RepeatEveryDays is >= 1 and <= 365 &&
        (task.PlannedDate is null || task.PlannedDate.Value.Year <= 9998) &&
        task.Subtasks is { Count: <= 500 } && task.Subtasks.All(item => item is not null &&
            item.Id != Guid.Empty && item.Text is { Length: > 0 and <= 200 }) &&
        task.Subtasks.Select(item => item.Id).Distinct().Count() == task.Subtasks.Count;

    public static PhoneTaskReply Apply(List<TodoTask> tasks, PhoneTaskRequest request,
        DateTimeOffset now, Action persist)
    {
        // Replace records rather than mutating the originals so a failed write can roll back.
        var updated = tasks.ToList();
        var conflicts = new List<Guid>();
        bool changed = false;
        foreach (var edit in request.Edits)
        {
            int index = updated.FindIndex(task => task.Id == edit.Id);
            TodoTask? current = index < 0 ? null : updated[index];
            var incoming = edit.Task;
            string? currentTag = current is null ? null : Tag(current);
            if (incoming is not null)
                incoming.GeneratedNextId = current?.GeneratedNextId ??
                    (incoming.GeneratedNextId == TaskFeatures.RepeatedId(incoming.Id) ? incoming.GeneratedNextId : null);
            if (current is null ? incoming is null : incoming is not null && Tag(incoming) == currentTag)
                continue;
            if (edit.Base != currentTag)
            {
                conflicts.Add(edit.Id);
                continue;
            }

            changed = true;
            if (incoming is null) updated.RemoveAt(index);
            else
            {
                if (index < 0) updated.Insert(0, incoming);
                else updated[index] = incoming;
                if (incoming.Done && current?.Done != true &&
                    incoming.GeneratedNextId is null &&
                    TaskFeatures.CreateNextTask(incoming,
                        DateOnly.FromDateTime((incoming.CompletedAt ?? now).LocalDateTime), now) is { } next)
                {
                    incoming.GeneratedNextId = next.Id;
                    if (!updated.Any(task => task.Id == next.Id)) updated.Insert(updated.IndexOf(incoming), next);
                }
            }
        }

        if (changed)
        {
            var original = tasks.ToArray();
            tasks.Clear();
            tasks.AddRange(updated);
            try { persist(); }
            catch
            {
                tasks.Clear();
                tasks.AddRange(original);
                throw;
            }
        }
        var snapshot = tasks.Select(task => new PhoneTaskVersion(Tag(task), task)).ToList();
        return new PhoneTaskReply(snapshot, conflicts);
    }

    private static string Tag(TodoTask task) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(task)));
}
