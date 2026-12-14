using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace MoChiTodo;

public sealed partial class MediaHistoryStore
{
    internal const string FavoriteImageFolder = "收藏图片";
    private const string OnlineImageFolder = "在线历史";
    private const string LocalImageFolder = "本地导入";
    internal const string LegacyImageFolder = "旧版缓存";
    internal static readonly string[] ImageFolders =
        [FavoriteImageFolder, OnlineImageFolder, LocalImageFolder, LegacyImageFolder];

    private AnimeFavorite[] imageFavorites = [];

    internal void RemoveEmptyArtistDirectory(string key)
    {
        if (!ArtistImagePlaylist.IsCustomKey(key)) return;
        string group = Path.Combine(imageDirectory, ArtistImagePlaylist.GroupName);
        string folder = Path.Combine(group, key);
        try
        {
            // Indexed photos continue to use their original paths after their folder is removed from the playlist.
            if (Directory.Exists(folder) && !IsLinked(imageDirectory) && !IsLinked(group) && !IsLinked(folder) &&
                !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }

    private static string ImageName(HistoryImage item) =>
        item.Id.ToString("N") + NormalizeExtension(item.Extension);

    private static string OriginFolder(HistoryImage item) =>
        item.Origin == "local" ? LocalImageFolder : OnlineImageFolder;

    internal static string GetImagePath(string directory, HistoryImage item)
    {
        if (item.Origin == WbossCoverSource.Key && WbossCoverSource.Find(item.SourcePage) is { } cover)
            return WbossCoverSource.LocalPath(directory, cover);

        string name = ImageName(item);
        if (ArtistImagePlaylist.Folder(item.ArtistKey) is { } artist)
            return Path.Combine(directory, ArtistImagePlaylist.GroupName, artist, name);
        string origin = Path.Combine(directory, OriginFolder(item), name);
        string favorite = Path.Combine(directory, FavoriteImageFolder, name);
        if (File.Exists(favorite)) return favorite;
        if (File.Exists(origin)) return origin;
        string old = Path.Combine(directory, name);
        if (File.Exists(old)) return old;
        string legacy = Path.Combine(directory, LegacyImageFolder, name);
        return File.Exists(legacy) ? legacy : origin;
    }

    internal static bool IsIndexedImageName(string name) =>
        AllowedImageExtension(name) && Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _);

    private static bool AllowedImageExtension(string name) =>
        Path.GetExtension(name) is ".jpg" or ".png" or ".gif" or ".webp" or ".img";

    internal void ReconcileImageFolders(AnimeFavorite[] favorites, bool migrateLegacy = false)
    {
        imageFavorites = favorites;
        try
        {
            string favoriteDirectory = Path.Combine(imageDirectory, FavoriteImageFolder);
            Directory.CreateDirectory(favoriteDirectory);
            if (IsLinked(imageDirectory) || IsLinked(favoriteDirectory)) return;
            var indexedFavorites = new HashSet<Guid>();
            var detached = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var favorite in favorites)
            {
                var item = index.Images.FirstOrDefault(image => MatchesFavorite(image, favorite));
                if (item is not null && item.Origin != WbossCoverSource.Key && item.ArtistKey is null &&
                    MoveToFolder(GetImagePath(item), FavoriteImageFolder, ImageName(item)))
                {
                    indexedFavorites.Add(item.Id);
                    continue;
                }
                if (item is not null) indexedFavorites.Add(item.Id);
                string key = FavoriteKey(favorite);
                if (favorite.Asset is { } asset && PictureCatalog.ValidAsset(asset))
                {
                    string? match = Directory.EnumerateFiles(favoriteDirectory, $"fav-{key}-{asset[..64]}.*").Select(x=>Path.GetFileName(x)).FirstOrDefault(IsDetachedFavoriteName);
                    if (match != null) { detached[key] = match; continue; }
                }
                byte[]? bytes = favorite.ImageData;
                if (item?.ArtistKey is not null && HasImageFile(item)) bytes = ReadImage(item);
                detached[key] = WriteDetachedFavorite(favorite, bytes);
            }

            foreach (var item in index.Images)
            {
                if (item.Origin == WbossCoverSource.Key || item.ArtistKey is not null ||
                    indexedFavorites.Contains(item.Id)) continue;
                string name = ImageName(item);
                string source = migrateLegacy ? GetImagePath(item) : Path.Combine(favoriteDirectory, name);
                MoveToFolder(source, OriginFolder(item), name);
            }

            if (migrateLegacy)
            {
                var indexedNames = index.Images.Select(ImageName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string source in Directory.EnumerateFiles(imageDirectory))
                {
                    string name = Path.GetFileName(source);
                    if (IsIndexedImageName(name) && !indexedNames.Contains(name))
                        MoveToFolder(source, LegacyImageFolder, name);
                }
            }

            foreach (string path in Directory.EnumerateFiles(favoriteDirectory, "fav-*"))
            {
                string name = Path.GetFileName(path);
                if (IsDetachedFavoriteName(name) && !IsLinked(path) &&
                    (!detached.TryGetValue(name.Substring(4, 64), out var wanted) ||
                        (wanted is not null && !string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))) &&
                    string.Equals(ReadImageHash(path), name.Substring(69, 64), StringComparison.OrdinalIgnoreCase))
                    File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(ex);
        }
    }

    private bool MoveToFolder(string source, string folder, string name)
    {
        if (!File.Exists(source)) return false;
        string directory = Path.Combine(imageDirectory, folder);
        string target = Path.Combine(directory, name);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            Directory.CreateDirectory(directory);
            if (IsLinked(Path.GetDirectoryName(source)!) || IsLinked(source) || IsLinked(directory)) return false;
            if (!File.Exists(target)) File.Move(source, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(ex);
            return false;
        }
    }

    private static bool MatchesFavorite(HistoryImage item, AnimeFavorite favorite) =>
        (item.Origin == WbossCoverSource.Key) == (favorite.MediaId < 0 && WbossCoverSource.Find(favorite.SourcePage) is not null) &&
        SameAnime(item.MediaId, item.Title, favorite.MediaId, favorite.Title);

    private bool IsImageFavorite(HistoryImage item) =>
        imageFavorites.Any(favorite => MatchesFavorite(item, favorite));

    private static string FavoriteKey(AnimeFavorite favorite) => ImageHash(Encoding.UTF8.GetBytes(
        favorite.MediaId != 0 ? FormattableString.Invariant($"id:{favorite.MediaId}") :
            "title:" + favorite.Title.ToUpperInvariant()));

    private static bool IsLinked(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    internal static bool IsDetachedFavoriteName(string name)
    {
        if (!AllowedImageExtension(name)) return false;
        string stem = Path.GetFileNameWithoutExtension(name);
        return stem.Length == 133 && stem.StartsWith("fav-", StringComparison.Ordinal) && stem[68] == '-' &&
            stem.Substring(4, 64).All(char.IsAsciiHexDigit) && stem.Substring(69, 64).All(char.IsAsciiHexDigit);
    }

    private string? WriteDetachedFavorite(AnimeFavorite favorite, byte[]? bytes)
    {
        if (bytes is not { Length: > 0 }) return null;
        string name = $"fav-{FavoriteKey(favorite)}-{ImageHash(bytes)}{DetectExtension(bytes)}";
        string directory = Path.Combine(imageDirectory, FavoriteImageFolder);
        Directory.CreateDirectory(directory);
        if (IsLinked(imageDirectory) || IsLinked(directory)) return null;
        string target = Path.Combine(directory, name);
        if (!File.Exists(target))
        {
            string temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, target);
            }
            finally { File.Delete(temp); }
        }
        return name;
    }

    private void PreserveDetachedFavorite(HistoryImage item)
    {
        var favorite = imageFavorites.First(f => MatchesFavorite(item, f));
        if (item.Origin == WbossCoverSource.Key) return;
        byte[]? bytes = favorite.ImageData;
        if (bytes is not { Length: > 0 } && File.Exists(GetImagePath(item)))
            bytes = ReadImage(item);
        WriteDetachedFavorite(favorite, bytes);
    }
}
