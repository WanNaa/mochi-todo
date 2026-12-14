using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MoChiTodo;

internal sealed class PictureUsageSnapshot
{
    private sealed record Entry(string Path, Guid Id, string Group, bool Eligible);
    private readonly List<Entry> files = [];
    private readonly string imageDirectory;

    private PictureUsageSnapshot(string imageDirectory) => this.imageDirectory = imageDirectory;

    internal HashSet<Guid> EligibleIds => files.Where(f => f.Eligible).Select(f => f.Id).ToHashSet();

    internal static PictureUsageSnapshot Capture(string root, MediaHistoryStore history,
        ImagePlaylistState lists, MediaPreferences prefs, Guid? current)
    {
        string directory = MediaHistoryStore.GetImageDirectory(root);
        var result = new PictureUsageSnapshot(directory);
        var favoriteIds = lists.FavoriteImageIds.ToHashSet();
        var retained = lists.CustomLists.SelectMany(list => list.ImageIds).ToHashSet();
        foreach (var id in new[] { current, lists.CurrentImageId }) if (id.HasValue) retained.Add(id.Value);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in history.Images)
        {
            string path = MediaHistoryStore.GetImagePath(directory, item);
            if (!seen.Add(path)) continue;
            bool favorite = favoriteIds.Contains(item.Id) || prefs.FavoriteAnime.Any(f =>
                f.MediaId != 0 && item.MediaId != 0 ? f.MediaId == item.MediaId :
                    string.Equals(f.Title, item.Title, StringComparison.OrdinalIgnoreCase));
            string group = string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), MediaHistoryStore.FavoriteImageFolder,
                StringComparison.OrdinalIgnoreCase) ? "favorite" :
                item.Origin == WbossCoverSource.Key ? "cover" : item.Origin == "local" ? "local" :
                favorite ? "favorite" : "history";
            result.files.Add(new(path, item.Id, group, item.Origin == "online" && group == "history" && !retained.Contains(item.Id)));
        }
        foreach (var cover in WbossCoverSource.Covers)
        {
            string path = WbossCoverSource.LocalPath(directory, cover);
            if (seen.Add(path)) result.files.Add(new(path, cover.ImageId, "cover", false));
        }
        return result;
    }

    internal sealed record Usage(long History, long Favorites, long Local, long Covers, long Legacy, long Reclaimable, HashSet<Guid> Ids)
    {
        internal long Total => History + Favorites + Local + Covers + Legacy;
    }

    private IEnumerable<Entry> FilesOutsideIndex()
    {
        var indexed = files.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var legacy = Path.Combine(imageDirectory, MediaHistoryStore.LegacyImageFolder);
        var favorites = Path.Combine(imageDirectory, MediaHistoryStore.FavoriteImageFolder);
        foreach (var (folder, group) in new[] { (legacy, "legacy"), (imageDirectory, "legacy"), (favorites, "favorite") })
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (string path in Directory.EnumerateFiles(folder))
            {
                string name = Path.GetFileName(path);
                if ((MediaHistoryStore.IsIndexedImageName(name) ||
                        group == "favorite" && MediaHistoryStore.IsDetachedFavoriteName(name)) && indexed.Add(path))
                    yield return new(path, Guid.Empty, group, false);
            }
        }
    }

    internal Usage Measure()
    {
        long history = 0, favorites = 0, local = 0, covers = 0, legacy = 0, reclaim = 0;
        var ids = new HashSet<Guid>();
        foreach (var entry in files.Concat(FilesOutsideIndex()))
        {
            var f = new FileInfo(entry.Path);
            if (!f.Exists || f.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            long bytes = f.Length;
            switch (entry.Group)
            {
                case "local": local += bytes; break;
                case "cover": covers += bytes; break;
                case "favorite": favorites += bytes; break;
                case "legacy": legacy += bytes; break;
                default: history += bytes; break;
            }
            if (entry.Eligible) { ids.Add(entry.Id); reclaim += bytes; }
        }
        return new(history, favorites, local, covers, legacy, reclaim, ids);
    }
}
