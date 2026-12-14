using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;

namespace MoChiTodo;

internal static class ConflictCleanup
{
    private static readonly Regex ConflictName = new(
        @"\A(anime|saying|image-playlists|media-history)\.sync-conflict-[0-9]{8}-[0-9]{6}-[A-Z2-7]{7}\.json\z",
        RegexOptions.CultureInvariant);
    private sealed record Evidence(string Path, byte[] Hash);
    private sealed record Snapshot(Evidence File, JsonObject Data);

    internal static void Run(string root, CancellationToken stop = default, Action<string>? recycle = null)
    {
        try
        {
            if (!Directory.Exists(root) || IsLink(root)) return;
            var files = Directory.GetFiles(root, "*.sync-conflict-*.json")
                .Where(path => ConflictName.IsMatch(Path.GetFileName(path)))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            var cache = new Dictionary<string, Snapshot?>(StringComparer.OrdinalIgnoreCase);
            Snapshot? Read(string path)
            {
                if (cache.TryGetValue(path, out var previous)) return previous;
                try
                {
                    if (File.Exists(path) && !IsLink(path))
                    {
                        using var input = File.OpenRead(path);
                        if (input.Length <= 20_000_000 && JsonNode.Parse(input) is JsonObject data)
                        {
                            input.Position = 0;
                            return cache[path] = new(new(path, SHA256.HashData(input)), data);
                        }
                    }
                }
                catch (Exception ex) when (CanSkip(ex)) { }
                return cache[path] = null;
            }

            foreach (string path in files)
            {
                if (stop.IsCancellationRequested) return;
                try
                {
                    if (Read(path) is not { } copy) continue;
                    string kind = ConflictName.Match(Path.GetFileName(path)).Groups[1].Value;
                    var canonical = Read(Path.Combine(root, kind + ".json"));
                    if (canonical is null) continue;
                    // Only use a later conflict as a witness. Two copies can never retire each other.
                    IEnumerable<Snapshot> Witnesses(string group) => files.Where(p =>
                        Path.GetFileName(p).StartsWith(group + ".", StringComparison.Ordinal) &&
                        (group != kind || string.CompareOrdinal(p, path) > 0))
                        .Select(Read).OfType<Snapshot>();
                    var other = Enumerable.Repeat(canonical, 1).Concat(Witnesses(kind))
                        .FirstOrDefault(s => Covers(kind, copy.Data, s.Data));
                    if (other != null)
                        RecycleVerified(copy.File, [other.File], stop, recycle ?? WindowsRecycleBin.MoveFile);
                    else if (kind == "anime")
                    {
                        var histories = new[] { Read(Path.Combine(root, "media-history.json")) }.OfType<Snapshot>()
                            .Concat(Witnesses("media-history"));
                        foreach (var history in histories)
                        {
                            var image = ArchivedImage(root, copy.Data, history.Data);
                            if (image == null) continue;
                            RecycleVerified(copy.File, [history.File, image], stop, recycle ?? WindowsRecycleBin.MoveFile);
                            break;
                        }
                    }
                }
                catch (Exception ex) when (CanSkip(ex)) { }
            }
        }
        catch (Exception ex) when (CanSkip(ex)) { Trace.TraceWarning("MoChi Todo conflict cleanup: {0}", ex.Message); }
    }

    private static bool Covers(string kind, JsonObject old, JsonObject kept)
    {
        if (JsonNode.DeepEquals(old, kept)) return true;
        return kind switch
        {
            "image-playlists" => AtLeastAsRecent(old, kept, "LastImageChangedAt") &&
                SameExcept(old, kept, "LastImageChangedAt", "CurrentImageId"),
            "saying" or "anime" => AtLeastAsRecent(old, kept, "UpdatedAt") &&
                SameExcept(old, kept, "Date", "UpdatedAt"),
            "media-history" => HistoryCovers(old, kept),
            _ => false
        };
    }

    private static bool AtLeastAsRecent(JsonObject old, JsonObject kept, string field) =>
        DateTimeOffset.TryParse(old[field]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var before) &&
        DateTimeOffset.TryParse(kept[field]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var after) &&
        after >= before;

    private static bool SameExcept(JsonObject a, JsonObject b, params string[] ignored) =>
        a.Select(p => p.Key).Union(b.Select(p => p.Key)).Except(ignored).All(k =>
            a.ContainsKey(k) && b.ContainsKey(k) && JsonNode.DeepEquals(a[k], b[k]));

    private static bool HistoryCovers(JsonObject old, JsonObject kept)
    {
        string[] fields = ["Images", "Quotes", "RemovedOnlineMediaIds", "RemovedOnlineTitles", "SeenOnlineImageHashes"];
        if (!SameExcept(old, kept, fields)) return false;
        foreach (string field in fields)
        {
            if (old[field] is not JsonArray prior || kept[field] is not JsonArray current) return false;
            if (field is "Images" or "Quotes")
            {
                var rows = current.OfType<JsonObject>().ToLookup(r => r["Id"]?.ToString());
                foreach (var node in prior)
                {
                    if (node is not JsonObject row || !Guid.TryParse(row["Id"]?.ToString(), out _) ||
                        !rows[row["Id"]!.ToString()].Any(r => JsonNode.DeepEquals(row, r) ||
                            (int?)r["ShownCount"] >= (int?)row["ShownCount"] && AtLeastAsRecent(row, r, "LastShownAt") &&
                            SameExcept(row, r, "LastShownAt", "ShownCount"))) return false;
                }
            }
            else
            {
                var values = current.Select(n => n?.ToJsonString()).ToHashSet(StringComparer.Ordinal);
                if (prior.Any(n => !values.Contains(n?.ToJsonString()))) return false;
            }
        }
        return true;
    }

    private static Evidence? ArchivedImage(string root, JsonObject cache, JsonObject history)
    {
        string[] fields = ["Date", "UpdatedAt", "MediaId", "Title", "SourcePage", "ImageData"];
        if (cache.Count != fields.Length || !fields.All(cache.ContainsKey) || history["Images"] is not JsonArray images ||
            cache["ImageData"] is not JsonValue data || !data.TryGetValue<string>(out var encoded) || encoded.Length == 0)
            return null;
        var directory = Path.Combine(root, "history-images");
        if (!Directory.Exists(directory) || IsLink(directory)) return null;
        foreach (var item in images.OfType<JsonObject>())
        {
            if (!JsonNode.DeepEquals(item["Title"], cache["Title"]) || !JsonNode.DeepEquals(item["MediaId"], cache["MediaId"]) ||
                !JsonNode.DeepEquals(item["SourcePage"], cache["SourcePage"]) ||
                !Guid.TryParse(item["Id"]?.ToString(), out _)) continue;
            string path = MediaHistoryStore.GetImagePath(directory, item.Deserialize<HistoryImage>()!);
            if (!File.Exists(path) || IsLink(Path.GetDirectoryName(path)!) || IsLink(path)) continue;
            var bytes = Convert.FromBase64String(encoded);
            using var input = File.OpenRead(path);
            if (input.Length != bytes.Length) continue;
            byte[] hash = SHA256.HashData(input);
            if (hash.AsSpan().SequenceEqual(SHA256.HashData(bytes))) return new(path, hash);
        }
        return null;
    }

    private static void RecycleVerified(Evidence copy, Evidence[] witnesses, CancellationToken stop, Action<string> recycle)
    {
        // Pin the witness files through the operation. A changed or busy file waits for the next sweep.
        var handles = new List<FileStream>();
        try
        {
            foreach (var file in witnesses.Append(copy))
            {
                if (stop.IsCancellationRequested || IsLink(file.Path) || IsLink(Path.GetDirectoryName(file.Path)!)) return;
                var share = file == copy ? FileShare.Read | FileShare.Delete : FileShare.Read;
                var stream = File.Open(file.Path, FileMode.Open, FileAccess.Read, share);
                handles.Add(stream);
                if (!SHA256.HashData(stream).AsSpan().SequenceEqual(file.Hash)) return;
            }
            if (!stop.IsCancellationRequested) recycle(copy.Path);
        }
        finally { foreach (var handle in handles) handle.Dispose(); }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static bool CanSkip(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException or
        FormatException or InvalidOperationException or InvalidCastException or ArgumentException or OverflowException or
        System.Runtime.InteropServices.COMException;
}
