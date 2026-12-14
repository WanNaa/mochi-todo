using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoChiTodo;

internal static class DailyBackups
{
    private const string Pattern = "'mochi-auto-'yyyy-MM-dd'.zip'";
    private static string Folder(string root) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root))!, "backups");

    internal static List<string> List(string root) => !Directory.Exists(Folder(root)) ? [] :
        Directory.EnumerateFiles(Folder(root), "mochi-auto-*.zip")
            .Where(p => DateOnly.TryParseExact(Path.GetFileName(p), Pattern, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _)).OrderDescending(StringComparer.Ordinal).ToList();

    private static string? SavedFingerprint(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var entry = archive.GetEntry("mochi-export.json");
            if (entry == null || entry.Length > 100000) return null;
            using var stream = entry.Open();
            using var json = JsonDocument.Parse(stream);
            return json.RootElement.GetProperty("App").GetString() == "MochiTodo" &&
                json.RootElement.TryGetProperty("Fingerprint", out var fp) ? fp.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or KeyNotFoundException) { return null; }
    }

    // Image files are immutable in normal use. Cache their digests between periodic checks.
    private static readonly ConcurrentDictionary<string,(long Length,long Time,string Hash)> digests = new(StringComparer.OrdinalIgnoreCase);
    private static string Digest(FileInfo file)
    {
        long length = file.Length, time = file.LastWriteTimeUtc.Ticks;
        if (digests.TryGetValue(file.FullName, out var old) && old.Length == length && old.Time == time) return old.Hash;
        using var stream = File.OpenRead(file.FullName);
        string hash = Convert.ToHexString(SHA256.HashData(stream));
        digests[file.FullName] = (length, time, hash);
        return hash;
    }

    private static string Fingerprint(string root)
    {
        var records = new StringBuilder();
        foreach (string name in DataTransfer.IncludedPaths(root))
        {
            var file = new FileInfo(Path.Combine(root, name));
            records.Append(name).Append('|');
            if (name == "app-settings.json")
            {
                var state = new AppSettingsStore(root).State;
                state.WindowBounds = null;
                records.Append(JsonSerializer.Serialize(state));
            }
            else records.Append(Digest(file));
            records.AppendLine();
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(records.ToString())));
    }

    internal static void Update(string root, int keep, DateOnly day)
    {
        if (!Directory.Exists(root) || !DataTransfer.IncludedPaths(root).Any(p => p != "app-settings.json")) return;
        string folder = Folder(root);
        string target = Path.Combine(folder, day.ToString(Pattern, CultureInfo.InvariantCulture));
        var previous = List(root);
        string fingerprint = Fingerprint(root);
        if (previous.FirstOrDefault() is not {} latest || SavedFingerprint(latest) != fingerprint)
        {
            if (File.Exists(target) && SavedFingerprint(target) is null)
                throw new IOException("当天的备份文件无法识别，已保留原文件。");
            Directory.CreateDirectory(folder);
            string stage = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                DataTransfer.Export(root, stage, fingerprint);
                if (Fingerprint(root) != fingerprint) return;
                _ = DataTransfer.Inspect(stage);
                File.Move(stage, target, true);
            }
            finally { File.Delete(stage); }
        }
        foreach (string old in List(root).Where(p => SavedFingerprint(p) != null).Skip(Math.Max(1, keep)))
            File.Delete(old);
    }
}
