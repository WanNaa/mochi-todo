using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace MoChiTodo;

public sealed partial class MediaHistoryStore
{
    private readonly string root;
    private readonly string indexPath;
    private readonly string imageDirectory;
    private MediaHistoryIndex index;
    private Task<string[]>? legacyImageHashLoad;

    public IReadOnlyList<HistoryImage> Images => index.Images;
    public IReadOnlyList<HistoryQuote> Quotes => index.Quotes;

    internal IEnumerable<HistoryImage> PlaylistImages(IEnumerable<Guid>? playlistIds = null) =>
        Images.Concat(WbossPlaylistItems(playlistIds?.ToHashSet())).DistinctBy(item => item.Id);

    internal Task FetchWbossCoversAsync() => WbossCoverSource.FetchMissingAsync(imageDirectory);

    internal IEnumerable<HistoryImage> ArtistImages(string key)
    {
        var imported = Images.Where(item => item.ArtistKey == key && HasImageFile(item));
        return key == WbossCoverSource.Key ? WbossPlaylistItems().Concat(imported) : imported;
    }

    internal string CreateArtistFolder(string key)
    {
        var folder = ArtistImagePlaylist.Folder(key);
        if (folder is null) throw new ArgumentException("画师不存在", nameof(key));
        return Directory.CreateDirectory(Path.Combine(imageDirectory, ArtistImagePlaylist.GroupName, folder)).FullName;
    }

    internal void RecordArtistOnline(HistoryImage item, string hash)
    {
        var saved = Images.FirstOrDefault(entry => entry.Id == item.Id) ?? item;
        Persist(() =>
        {
            saved.ShownInOnline = true;
            saved.LastShownAt = DateTimeOffset.UtcNow;
            index.Images.Remove(saved);
            index.Images.Insert(0, saved);
            index.SeenOnlineImageHashes.Add(hash);
        });
    }

    internal IEnumerable<HistoryImage> WbossPlaylistItems(IReadOnlySet<Guid>? included = null) => WbossCoverSource.Covers
        .Where(cover => (included is null || included.Contains(cover.ImageId)) &&
            File.Exists(WbossCoverSource.LocalPath(imageDirectory, cover)))
        .Select(cover => cover.PlaylistItem());

    public MediaHistoryStore(string? storageRoot = null)
    {
        root = storageRoot ?? StoragePaths.Root;
        indexPath = Path.Combine(root, "media-history.json");
        imageDirectory = GetImageDirectory(root);
        index = File.Exists(indexPath)
            ? JsonSerializer.Deserialize<MediaHistoryIndex>(File.ReadAllText(indexPath))
                ?? throw new InvalidDataException("历史索引为空")
            : new MediaHistoryIndex();
        index.Images ??= [];
        index.Quotes ??= [];
        index.RemovedOnlineMediaIds ??= [];
        index.RemovedOnlineTitles ??= [];
        index.SeenOnlineImageHashes ??= [];
        MigrateArtistFolders();
    }

    private void MigrateArtistFolders()
    {
        string previous = Path.Combine(imageDirectory, WbossCoverSource.Folder);
        string group = Path.Combine(imageDirectory, ArtistImagePlaylist.GroupName);
        string destination = Path.Combine(group, WbossCoverSource.Name);
        if (!Directory.Exists(previous) || Directory.Exists(destination)) return;
        try
        {
            if (IsLinked(imageDirectory) || IsLinked(previous) ||
                (Directory.Exists(group) && IsLinked(group))) return;
            Directory.CreateDirectory(group);
            Directory.Move(previous, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The catalog can still read the original folder after a failed migration.
        }
    }

    public void ImportExisting(AnimeCache? anime, SayingCache? quote,
        MediaPreferences preferences, DateTimeOffset? animeTime, DateTimeOffset? quoteTime)
    {
        if (index.ExistingImported) return;
        if (anime?.ImageData is { Length: > 0 })
            RecordImage(anime.MediaId, anime.Title, anime.ImageData,
                anime.UpdatedAt ?? animeTime ?? DateTimeOffset.UtcNow, anime.SourcePage, anime.CustomCaption, anime.CustomFeed);
        foreach (var favorite in preferences.FavoriteAnime)
            if (favorite.ImageData is { Length: > 0 })
                RecordImage(favorite.MediaId, favorite.Title, favorite.ImageData,
                    favorite.SavedAt, favorite.SourcePage);
        if (!string.IsNullOrWhiteSpace(quote?.Text))
            RecordQuote(quote.Text, quote.Source,
                quote.UpdatedAt ?? quoteTime ?? DateTimeOffset.UtcNow);
        foreach (var favorite in preferences.FavoriteQuotes)
            if (!string.IsNullOrWhiteSpace(favorite.Text))
                RecordQuote(favorite.Text, favorite.Source, favorite.SavedAt);
        Persist(() => index.ExistingImported = true);
    }

    public void RecordAnime(AnimeCache anime) =>
        RecordImage(anime.MediaId, anime.Title, anime.ImageData,
            anime.UpdatedAt ?? DateTimeOffset.UtcNow, anime.SourcePage, anime.CustomCaption, anime.CustomFeed);

    public void RecordSaying(SayingCache quote) =>
        RecordQuote(quote.Text, quote.Source,
            quote.UpdatedAt ?? DateTimeOffset.UtcNow);

    public HistoryImage? FindAnime(int mediaId, string title) => index.Images.FirstOrDefault(item =>
        mediaId < 0 ? (item.Origin == WbossCoverSource.Key || item.ArtistKey is not null) && item.MediaId == mediaId
            : item.Origin == "online" && SameAnime(item.MediaId, item.Title, mediaId, title));

    public bool HasShownOnlineAnime(int mediaId, string title) =>
        index.RemovedOnlineMediaIds.Contains(mediaId) ||
        index.RemovedOnlineTitles.Contains(title.ToUpperInvariant()) ||
        FindAnime(mediaId, title) is not null;

    public bool HasShownOnlineImage(byte[] bytes) =>
        HasShownOnlineImageHash(ImageHash(bytes));

    internal bool HasShownOnlineImageHash(string hash) => index.SeenOnlineImageHashes.Contains(hash);

    internal string? FindBlockedImageHash(BlockedAnime block)
    {
        var item = Images.FirstOrDefault(item => SameAnime(item.MediaId, item.Title, block.MediaId, block.Title))
            ?? WbossPlaylistItems().FirstOrDefault(item =>
                SameAnime(item.MediaId, item.Title, block.MediaId, block.Title));
        return item is null ? null : ReadImageHash(GetImagePath(item));
    }

    public async Task LoadLegacyOnlineImageHashesAsync()
    {
        if (index.SeenOnlineImageHashesInitialized) return;
        if (legacyImageHashLoad is null)
        {
            var images = index.Images.Where(item => item.Origin != "local").ToArray();
            legacyImageHashLoad = Task.Run(() => images.Select(item => ReadImageHash(GetImagePath(item)) ??
                ReadImageHash(GetImagePath(item))).OfType<string>().ToArray());
        }
        var hashes = await legacyImageHashLoad;
        index.SeenOnlineImageHashes.UnionWith(hashes);
        index.SeenOnlineImageHashesInitialized = true;
    }

    public void SetChineseTitle(int mediaId, string original, string title)
    {
        var item = FindAnime(mediaId, original);
        if (item is not null && item.ChineseTitle != title)
            Persist(() => item.ChineseTitle = title);
    }

    public HistoryImage ImportLocalImage(string title, byte[] bytes) => ImportImage(title, bytes, null, "");

    internal HistoryImage ImportArtistImage(string artistKey, string title, byte[] bytes, string sourcePage = "")
    {
        if (ArtistImagePlaylist.Folder(artistKey) is null)
            throw new ArgumentException("画师不存在", nameof(artistKey));
        var existing = sourcePage.Length == 0 ? null : Images.FirstOrDefault(item =>
            item.ArtistKey == artistKey && item.SourcePage == sourcePage && HasImageFile(item));
        return existing ?? ImportImage(title, bytes, artistKey, sourcePage);
    }

    private HistoryImage ImportImage(string title, byte[] bytes, string? artistKey, string sourcePage)
    {
        if (bytes.Length == 0) throw new InvalidDataException("图片文件为空");
        var item = new HistoryImage
        {
            Id = Guid.NewGuid(), MediaId = NextLocalMediaId(), Title = title,
            Extension = DetectExtension(bytes),
            Origin = "local", ArtistKey = artistKey, SourcePage = sourcePage,
            LastShownAt = DateTimeOffset.UtcNow, ShownCount = 0
        };
        WriteNewImage(item, bytes);
        return item;
    }

    private void RecordImage(int mediaId, string title, byte[] bytes,
        DateTimeOffset shownAt, string sourcePage, string? caption = null, ImageFeedCredit? customFeed = null)
    {
        if (bytes.Length == 0) return;
        var cover = mediaId < 0 ? WbossCoverSource.Find(sourcePage) : null;
        string hash = ImageHash(bytes);
        var existing = cover is not null
            ? index.Images.FirstOrDefault(item => item.Id == cover.ImageId)
            : index.Images.FirstOrDefault(item => item.Origin == "online" && SameAnime(
                item.MediaId, item.Title, mediaId, title));
        if (existing is not null)
        {
            if (!File.Exists(GetImagePath(existing)))
            {
                string path = GetImagePath(existing);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
            Persist(() =>
            {
                if (shownAt > existing.LastShownAt) existing.LastShownAt = shownAt;
                if (!string.IsNullOrWhiteSpace(caption)) existing.ChineseTitle = caption;
                if (string.IsNullOrEmpty(existing.SourcePage)) existing.SourcePage = sourcePage;
                existing.CustomFeed ??= customFeed;
                existing.ShownCount++;
                index.Images.Remove(existing);
                index.Images.Insert(0, existing);
                index.SeenOnlineImageHashes.Add(hash);
            });
            return;
        }

        var item = cover?.PlaylistItem() ?? new HistoryImage
        {
            Id = Guid.NewGuid(), MediaId = mediaId, Title = title,
            Extension = DetectExtension(bytes), SourcePage = sourcePage
        };
        if (!string.IsNullOrWhiteSpace(caption)) item.ChineseTitle = caption;
        item.CustomFeed = customFeed;
        item.LastShownAt = shownAt;
        item.ShownCount = 1;
        WriteNewImage(item, bytes, hash);
    }

    internal HistoryImage? ReceivePreview(Guid id,int mediaId,string title,string page,byte[] preview,bool local,string? display = null)
    {
        var item=Images.FirstOrDefault(t=>t.Id==id || !local && t.MediaId==mediaId && (mediaId!=0 || t.Title==title));
        if(item!=null || preview.Length==0)return item;
        var cover=mediaId < 0 ? WbossCoverSource.Find(page) : null;
        item=cover?.PlaylistItem() ?? new HistoryImage{Id=id,MediaId=local?NextLocalMediaId():mediaId,
            Title=title,SourcePage=page,Origin=local?"local":"online",Extension=DetectExtension(preview)};
        if (!string.IsNullOrWhiteSpace(display) && display != title) item.ChineseTitle = display;
        WriteNewImage(item, preview, item.Origin == "online" ? ImageHash(preview) : null);
        return item;
    }

    private void WriteNewImage(HistoryImage item, byte[] bytes, string? onlineHash = null)
    {
        string path = GetImagePath(item);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bool writeFile = item.Origin != WbossCoverSource.Key || !File.Exists(path);
        try
        {
            if (writeFile) File.WriteAllBytes(path, bytes);
            Persist(() =>
            {
                index.Images.Insert(0, item);
                if (onlineHash is not null) index.SeenOnlineImageHashes.Add(onlineHash);
            });
        }
        catch
        {
            if (writeFile && File.Exists(path)) File.Delete(path);
            throw;
        }
        if (IsImageFavorite(item)) ReconcileImageFolders(imageFavorites);
    }

    private int NextLocalMediaId()
    {
        int id = -1;
        while (index.Images.Any(item => item.MediaId == id) || WbossCoverSource.Covers.Any(cover => -cover.ProductId == id)) id--;
        return id;
    }

    private void RecordQuote(string text, string source, DateTimeOffset shownAt)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var existing = index.Quotes.FirstOrDefault(item => item.Text == text);
        if (existing is not null)
        {
            Persist(() =>
            {
                existing.Source = source;
                if (shownAt > existing.LastShownAt) existing.LastShownAt = shownAt;
                existing.ShownCount++;
                index.Quotes.Remove(existing);
                index.Quotes.Insert(0, existing);
            });
            return;
        }
        Persist(() => index.Quotes.Insert(0, new HistoryQuote
        {
            Id = Guid.NewGuid(), Text = text, Source = source,
            LastShownAt = shownAt, ShownCount = 1
        }));
    }

    public byte[] ReadImage(HistoryImage item) => File.ReadAllBytes(GetImagePath(item));

    internal bool HasImageFile(HistoryImage item) => File.Exists(GetImagePath(item));

    public int DeleteImages(IEnumerable<Guid> ids)
    {
        var selected = index.Images.Where(item => ids.Contains(item.Id)).ToList();
        if (selected.Count == 0) return 0;
        var selectedIds = selected.Select(item => item.Id).ToHashSet();
        foreach (var item in selected.Where(IsImageFavorite))
            PreserveDetachedFavorite(item);
        Persist(() =>
        {
            foreach (var item in selected.Where(item => item.Origin == "online"))
                RememberRemovedImage(item);
            index.Images.RemoveAll(item => selectedIds.Contains(item.Id));
        });
        foreach (var item in selected.Where(item => item.Origin != WbossCoverSource.Key))
            File.Delete(GetImagePath(item));
        if (selected.Any(IsImageFavorite)) ReconcileImageFolders(imageFavorites);
        return selected.Count;
    }

    internal (int Removed, int Failed) CleanOnlineHistory(IReadOnlySet<Guid> ids)
    {
        var selected = index.Images.Where(item => ids.Contains(item.Id) && item.Origin == "online" && !IsImageFavorite(item))
            .Select(item => (Item: item, Path: GetImagePath(item)))
            .Where(entry => !string.Equals(Path.GetFileName(Path.GetDirectoryName(entry.Path)),
                FavoriteImageFolder, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (selected.Length == 0) return (0, 0);
        if (Directory.Exists(imageDirectory) && IsLinked(imageDirectory)) return (0, selected.Length);

        var safe = selected.Where(entry =>
        {
            string parent = Path.GetDirectoryName(entry.Path)!;
            return (!Directory.Exists(parent) || !IsLinked(parent)) && (!File.Exists(entry.Path) || !IsLinked(entry.Path));
        }).ToArray();
        if (safe.Length == 0) return (0, selected.Length);

        // Persist identities while the files still exist. Failed deletions retain their history rows for retry.
        Persist(() =>
        {
            foreach (var entry in safe) RememberRemovedImage(entry.Item);
        });
        var removed = new HashSet<Guid>();
        foreach (var entry in safe)
        {
            try
            {
                File.Delete(entry.Path);
                removed.Add(entry.Item.Id);
            }
            catch (DirectoryNotFoundException) { removed.Add(entry.Item.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        if (removed.Count > 0) Persist(() => index.Images.RemoveAll(item => removed.Contains(item.Id)));
        return (removed.Count, selected.Length - removed.Count);
    }

    private void RememberRemovedImage(HistoryImage item)
    {
        if (item.MediaId > 0) index.RemovedOnlineMediaIds.Add(item.MediaId);
        if (!string.IsNullOrWhiteSpace(item.Title))
            index.RemovedOnlineTitles.Add(item.Title.ToUpperInvariant());
        if (!index.SeenOnlineImageHashesInitialized && ReadImageHash(GetImagePath(item)) is { } hash)
            index.SeenOnlineImageHashes.Add(hash);
    }

    public bool DeleteQuote(Guid id)
    {
        if (!index.Quotes.Any(item => item.Id == id)) return false;
        Persist(() => index.Quotes.RemoveAll(item => item.Id == id));
        return true;
    }

    public (int Saved, int Failed) ExportImages(IEnumerable<Guid> ids, string destination)
    {
        Directory.CreateDirectory(destination);
        var selectedIds = ids.ToHashSet();
        int saved = 0, failed = 0;
        foreach (var item in index.Images.Where(item => selectedIds.Contains(item.Id)))
        {
            try
            {
                string name = SafeFileName(item.DisplayTitle);
                string suffix = item.MediaId > 0 ? item.MediaId.ToString() : item.Id.ToString("N")[..8];
                string baseName = $"{name}-{suffix}";
                string target = Path.Combine(destination, baseName + NormalizeExtension(item.Extension));
                int copy = 2;
                while (File.Exists(target))
                    target = Path.Combine(destination, $"{baseName}-{copy++}{NormalizeExtension(item.Extension)}");
                File.Copy(GetImagePath(item), target);
                saved++;
            }
            catch { failed++; }
        }
        return (saved, failed);
    }

    private string GetImagePath(HistoryImage item) => GetImagePath(imageDirectory, item);

    internal static string GetImageDirectory(string root) => Path.Combine(root, "history-images");

    internal static string ImageHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string? ReadImageHash(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void Persist(Action change)
    {
        string previous = JsonSerializer.Serialize(index);
        change();
        try
        {
            Directory.CreateDirectory(root);
            string temp = indexPath + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(index));
                File.Move(temp, indexPath, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch
        {
            index = JsonSerializer.Deserialize<MediaHistoryIndex>(previous)!;
            throw;
        }
    }

    private static bool SameAnime(int firstId, string firstTitle, int secondId, string secondTitle) =>
        firstId != 0 && secondId != 0
            ? firstId == secondId
            : string.Equals(firstTitle, secondTitle, StringComparison.OrdinalIgnoreCase);

    internal static string DetectExtension(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E)
            return ".png";
        if (bytes.Length >= 6 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
            return ".gif";
        if (bytes.Length >= 12 && bytes[0] == 0x52 && bytes[1] == 0x49 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
            return ".webp";
        return ".img";
    }

    private static string NormalizeExtension(string extension) => extension is
        ".jpg" or ".png" or ".gif" or ".webp" or ".img" ? extension : ".img";

    internal static string SafeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new(title.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        safe = safe.Trim(' ', '.');
        return safe.Length == 0 ? "anime" : safe[..Math.Min(safe.Length, 55)];
    }
}

public sealed class MediaHistoryIndex
{
    public bool ExistingImported { get; set; }
    public List<HistoryImage> Images { get; set; } = [];
    public List<HistoryQuote> Quotes { get; set; } = [];
    public HashSet<int> RemovedOnlineMediaIds { get; set; } = [];
    public HashSet<string> RemovedOnlineTitles { get; set; } = [];
    public HashSet<string> SeenOnlineImageHashes { get; set; } = [];
    public bool SeenOnlineImageHashesInitialized { get; set; }
}

public sealed class HistoryImage
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImageFeedCredit? CustomFeed { get; set; }
    public Guid Id { get; set; }
    public int MediaId { get; set; }
    public string Title { get; set; } = "";
    public string ChineseTitle { get; set; } = "";
    public string SourcePage { get; set; } = "";
    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(ChineseTitle) ? Title : ChineseTitle;
    public string Extension { get; set; } = ".img";
    public string Origin { get; set; } = "online";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ArtistKey { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShownInOnline { get; set; }
    public DateTimeOffset LastShownAt { get; set; }
    public int ShownCount { get; set; }
}

public sealed class HistoryQuote
{
    public Guid Id { get; set; }
    public string Text { get; set; } = "";
    public string Source { get; set; } = "";
    public DateTimeOffset LastShownAt { get; set; }
    public int ShownCount { get; set; }
}
