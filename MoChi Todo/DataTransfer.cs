using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace MoChiTodo;

public static class DataTransfer
{
    public sealed record Preview(IReadOnlyList<TodoTask> Tasks, DateTimeOffset? ExportedAt, int MediaEntries, bool HasSettings, int Favorites = 0);
    private static readonly HashSet<string> DataFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "tasks.json", "task-templates.json", "image-playlists.json",
        "media-preferences.json", "media-history.json", MediaHistoryStore.ViewedImagesFileName, "anime.json", "saying.json",
        "app-settings.json","shared-library-v1.json"
    };

    internal static IEnumerable<string> IncludedPaths(string root)
    {
        foreach (string name in DataFiles.Order(StringComparer.Ordinal))
            if (File.Exists(Path.Combine(root, name))) yield return name;
        foreach (var asset in PictureCatalog.ManifestAssets(root)) yield return asset;
        string imageDir = MediaHistoryStore.GetImageDirectory(root);
        if (!Directory.Exists(imageDir)) yield break;
        foreach (string path in Directory.EnumerateFiles(imageDir).Order(StringComparer.Ordinal))
            yield return "history-images/" + Path.GetFileName(path);
        foreach (string folder in MediaHistoryStore.ImageFolders)
        {
            string directory = Path.Combine(imageDir, folder);
            if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (string path in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                if (ValidImageName(folder, name) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    yield return $"history-images/{folder}/{name}";
            }
        }
        foreach (var cover in WbossCoverSource.Covers)
        {
            string path = WbossCoverSource.LocalPath(imageDir, cover);
            if (File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                yield return "history-images/" + Path.GetRelativePath(imageDir, path).Replace('\\', '/');
        }
        string artistRoot = Path.Combine(imageDir, ArtistImagePlaylist.GroupName);
        if (!Directory.Exists(artistRoot) || File.GetAttributes(artistRoot).HasFlag(FileAttributes.ReparsePoint))
            yield break;
        foreach (string directory in Directory.EnumerateDirectories(artistRoot).Order(StringComparer.Ordinal))
        {
            string folder = Path.GetFileName(directory);
            if (!ValidArtistFolder(folder) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (string path in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
                if (MediaHistoryStore.IsIndexedImageName(Path.GetFileName(path)) &&
                    !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    yield return $"history-images/{ArtistImagePlaylist.GroupName}/{folder}/{Path.GetFileName(path)}";
        }
    }

    public static void Export(string root, string destination, string? fingerprint = null)
    {
        if (fingerprint == null && !File.Exists(Path.Combine(root, "tasks.json")))
            throw new FileNotFoundException("还没有可导出的待办数据");
        string temp = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
            {
                var manifest = archive.CreateEntry("mochi-export.json");
                using (var writer = new StreamWriter(manifest.Open()))
                    writer.Write(JsonSerializer.Serialize(new
                    { App = "MochiTodo", Version = 1, Fingerprint = fingerprint, ExportedAt = DateTimeOffset.Now }));
                if (fingerprint != null && !File.Exists(Path.Combine(root, "tasks.json")))
                {
                    using var empty = new StreamWriter(archive.CreateEntry("tasks.json").Open());
                    empty.Write("[]");
                }
                foreach (string name in IncludedPaths(root))
                    archive.CreateEntryFromFile(Path.Combine(root, name), name,
                        name.StartsWith("history-images/", StringComparison.Ordinal) || name.StartsWith(PictureCatalog.Assets + "/", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            }
            File.Move(temp, destination, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static string? Import(string root, string source)
    {
        string fullRoot = Path.GetFullPath(root);
        if (Path.GetFullPath(source).StartsWith(fullRoot + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请先将数据包放到 MoChi Todo 数据文件夹以外");
        string parent = Path.GetDirectoryName(fullRoot)!;
        string leaf = Path.GetFileName(fullRoot);
        string stage = Path.Combine(parent, leaf + ".import-" + Guid.NewGuid().ToString("N"));
        string retired = Path.Combine(parent, leaf + ".replace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        bool switched = false;
        try
        {
            using var archive = ZipFile.OpenRead(source);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            if (archive.Entries.Count > 10000) throw new InvalidDataException("压缩包文件过多");
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName;
                if (name == "history-images/") continue;
                if (!ValidName(name) || !seen.Add(name))
                    throw new InvalidDataException("压缩包包含无效或重复的文件名");
                total = checked(total + entry.Length);
                if (entry.Length > 250_000_000 || total > 8_000_000_000)
                    throw new InvalidDataException("压缩包数据过大");
                string target = Path.GetFullPath(Path.Combine(stage,
                    name.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(stage + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("压缩包路径无效");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target);
            }
            Validate(stage);
            Directory.CreateDirectory(parent);
            bool hadCurrent = Directory.Exists(fullRoot);
            // Keep machine-local credentials, sync ledgers and independent conflict copies during a restore.
            if (hadCurrent)
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(fullRoot))
                {
                    string name = Path.GetFileName(path);
                    if (name is not (PictureCatalog.Assets or PictureCatalog.Database or "offline-pool") &&
                        !DataFiles.Contains(name) && !name.Equals("history-images", StringComparison.OrdinalIgnoreCase) &&
                        !name.Equals("mochi-export.json", StringComparison.OrdinalIgnoreCase))
                        PreserveLocalEntry(path, Path.Combine(stage, name));
                }
            }
            string cloudFolder = Path.Combine(stage, "cloud-sync");
            if (File.Exists(Path.Combine(cloudFolder, "account.json"))) File.WriteAllBytes(Path.Combine(cloudFolder, "paused"), []);
            if (hadCurrent) Directory.Move(fullRoot, retired);
            try { Directory.Move(stage, fullRoot); switched = true; }
            catch
            {
                if (hadCurrent) Directory.Move(retired, fullRoot);
                throw;
            }
            if (hadCurrent)
            {
                try { Directory.Delete(retired, true); }
                catch (Exception ex) { return $"旧数据清理失败：{retired}\n{ex.Message}"; }
            }
            return null;
        }
        finally
        {
            if (!switched && Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static void PreserveLocalEntry(string source, string target)
    {
        var flags = File.GetAttributes(source);
        if (flags.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("本机数据目录含有链接，无法安全替换：" + Path.GetFileName(source));
        if (!flags.HasFlag(FileAttributes.Directory)) { File.Copy(source, target); return; }
        Directory.CreateDirectory(target);
        foreach (string child in Directory.EnumerateFileSystemEntries(source))
            PreserveLocalEntry(child, Path.Combine(target, Path.GetFileName(child)));
    }

    public static Preview Inspect(string source)
    {
        using var archive = ZipFile.OpenRead(source);
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expandedSize = 0;
        if (archive.Entries.Count > 10_000) throw new InvalidDataException("压缩包文件过多");
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName == "history-images/") continue;
            expandedSize = checked(expandedSize + entry.Length);
            if (!ValidName(entry.FullName) || !distinct.Add(entry.FullName) ||
                entry.Length > 250_000_000 || expandedSize > 8_000_000_000)
                throw new InvalidDataException("压缩包包含无效、过大或重复的文件");
        }
        using var metadata = OpenLimited(archive, "mochi-export.json", 100_000);
        using var manifest = JsonDocument.Parse(metadata);
        if (manifest.RootElement.GetProperty("App").GetString() != "MochiTodo" ||
            manifest.RootElement.GetProperty("Version").GetInt32() != 1)
            throw new InvalidDataException("数据包版本不受支持");
        DateTimeOffset? exported = manifest.RootElement.TryGetProperty("ExportedAt", out var date) &&
            date.TryGetDateTimeOffset(out var stamp) ? stamp : null;
        using var stream = OpenLimited(archive, "tasks.json", 100_000_000);
        var tasks = JsonSerializer.Deserialize<List<TodoTask>>(stream) ?? throw new InvalidDataException("待办数据无效");
        if (tasks.Any(item => item is null || item.Id == Guid.Empty) || tasks.Select(item => item.Id).Distinct().Count() != tasks.Count)
            throw new InvalidDataException("数据包含无效或重复的待办 ID");
        if (tasks.Any(t => !TaskWorkspace.ValidFiles(t.Attachments)) || tasks.Sum(t => (long)(t.Attachments?.Sum(f => f.Data.Length) ?? 0)) > TaskWorkspace.LibraryBudget)
            throw new InvalidDataException("数据包包含无效附件或附件总量超过 8 MiB");
        return new(tasks, exported, distinct.Count(path => path.StartsWith("history-images/", StringComparison.Ordinal)),
            distinct.Contains("app-settings.json"), CountFavorites(archive));
    }

    private static int CountFavorites(ZipArchive archive)
    {
        if (archive.GetEntry("media-preferences.json") is null) return 0;
        using var stream = OpenLimited(archive, "media-preferences.json", 250_000_000);
        using var prefs = JsonDocument.Parse(stream);
        int Count(string name) => prefs.RootElement.TryGetProperty(name, out var items) &&
            items.ValueKind == JsonValueKind.Array ? items.GetArrayLength() : 0;
        return Count("FavoriteAnime") + Count("FavoriteQuotes");
    }

    private static Stream OpenLimited(ZipArchive archive, string name, long limit)
    {
        var entry = archive.GetEntry(name);
        return entry is not null && entry.Length <= limit ? entry.Open() :
            throw new InvalidDataException($"数据包中的 {name} 缺失或过大");
    }

    private static bool ValidName(string name)
    {
        if (name.Length == 0 || name.Contains('\\') || name.StartsWith('/') ||
            name.Contains(':')) return false;
        string[] parts = name.Split('/');
        return parts.Length == 1 && (DataFiles.Contains(parts[0]) || parts[0] == "mochi-export.json") ||
            parts.Length == 2 && parts[0] == PictureCatalog.Assets && PictureCatalog.ValidAsset(parts[1]) ||
            parts.Length == 2 && parts[0] == "history-images" &&
            parts[1].Length > 0 && parts[1] is not ("." or "..") &&
            parts[1].IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ||
            parts.Length == 3 && parts[0] == "history-images" &&
            (parts[1] == WbossCoverSource.Folder && WbossCoverSource.Covers.Any(cover => cover.FileName == parts[2]) ||
                MediaHistoryStore.ImageFolders.Contains(parts[1]) && ValidImageName(parts[1], parts[2])) ||
            parts.Length == 4 && parts[0] == "history-images" && parts[1] == ArtistImagePlaylist.GroupName &&
            ValidArtistFolder(parts[2]) && (MediaHistoryStore.IsIndexedImageName(parts[3]) ||
                parts[2] == WbossCoverSource.Name && WbossCoverSource.Covers.Any(cover => cover.FileName == parts[3]));
    }

    private static bool ValidArtistFolder(string folder) => folder is WbossCoverSource.Name or "WLOP" ||
        ArtistImagePlaylist.Folder(folder) == folder;

    private static bool ValidImageName(string folder, string name) =>
        MediaHistoryStore.IsIndexedImageName(name) ||
        folder == MediaHistoryStore.FavoriteImageFolder && MediaHistoryStore.IsDetachedFavoriteName(name);

    private static void Validate(string stage)
    {
        string manifestPath = Path.Combine(stage, "mochi-export.json");
        if (!File.Exists(manifestPath)) throw new InvalidDataException("不是 MoChi Todo 导出的数据包");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (manifest.RootElement.GetProperty("App").GetString() != "MochiTodo" ||
            manifest.RootElement.GetProperty("Version").GetInt32() != 1)
            throw new InvalidDataException("数据包版本不受支持");
        string taskPath = Path.Combine(stage, "tasks.json");
        if (!File.Exists(taskPath) ||
            JsonSerializer.Deserialize<List<TodoTask>>(File.ReadAllText(taskPath)) is not { } tasks ||
            tasks.Any(task => task is null))
            throw new InvalidDataException("待办数据缺失或无效");
        foreach (string name in DataFiles.Where(name => name != "tasks.json"))
        {
            string path = Path.Combine(stage, name);
            if (File.Exists(path))
                using (JsonDocument.Parse(File.ReadAllText(path))) { }
        }
        _ = new SharedShelf(stage);
        string preferencesPath = Path.Combine(stage, "media-preferences.json");
        if (File.Exists(preferencesPath)) PictureCatalog.Read(preferencesPath);
        string viewedPath = Path.Combine(stage, MediaHistoryStore.ViewedImagesFileName);
        if (File.Exists(viewedPath) && JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(viewedPath)) is null)
            throw new InvalidDataException("图片审阅记录无效");
        string animePath = Path.Combine(stage, "anime.json");
        if (File.Exists(animePath) &&
            JsonSerializer.Deserialize<AnimeCache>(File.ReadAllText(animePath)) is null)
            throw new InvalidDataException("图片缓存无效");
        string sayingPath = Path.Combine(stage, "saying.json");
        if (File.Exists(sayingPath) &&
            JsonSerializer.Deserialize<SayingCache>(File.ReadAllText(sayingPath)) is null)
            throw new InvalidDataException("一言缓存无效");
        _ = new TaskTemplateStore(stage);
        _ = new ImagePlaylistStore(stage);
        _ = new MediaHistoryStore(stage);
        _ = new AppSettingsStore(stage);
    }
}
