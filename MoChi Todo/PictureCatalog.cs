using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MoChiTodo;

// The portable manifest is the commit point. A rebuildable SQLite index never owns the only copy.
internal static class PictureCatalog
{
    internal const string Assets = "favorite-assets";
    internal const string Database = "picture-index.sqlite";
    private static readonly ConditionalWeakTable<byte[], string> hashes = new();
    private static readonly object writeLock = new();
    private static readonly Lazy<bool> provider = new(() =>
    {
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3()); return true;
    });
    internal static string Hash(byte[] data) => hashes.GetValue(data, x => Convert.ToHexString(SHA256.HashData(x)));
    internal static bool ValidAsset(string file) => file.Length == 68 && file.EndsWith(".img", StringComparison.Ordinal)
        && file[..64].All(Uri.IsHexDigit);
    internal static IEnumerable<string> ManifestAssets(string root)
    {
        var path = Path.Combine(root, "media-preferences.json");
        if (!File.Exists(path)) yield break;
        using var input = File.OpenRead(path);
        using var doc = JsonDocument.Parse(input);
        if (!doc.RootElement.TryGetProperty("FavoriteAnime", out var list)) yield break;
        var seen = new HashSet<string>();
        foreach (var image in list.EnumerateArray())
            if (image.TryGetProperty("Asset", out var asset) && asset.GetString() is { } name && ValidAsset(name) && seen.Add(name))
                yield return Assets + "/" + name;
    }

    internal static byte[] Payload(string? root, string? file, bool strict = false)
    {
        if (root == null || file == null || !ValidAsset(file)) return [];
        try
        {
            var bytes = File.ReadAllBytes(Path.Combine(root, Assets, file));
            if (Hash(bytes) + ".img" != file) throw new InvalidDataException("收藏图片校验未通过 " + file);
            return bytes;
        }
        catch (Exception ex) when (!strict && ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { HealthLog.Note("收藏素材不可用", ex); return []; }
    }

    internal static MediaPreferences Read(string path, bool migrate = false)
    {
        MediaPreferences value;
        using (var input = File.OpenRead(path))
            value = JsonSerializer.Deserialize<MediaPreferences>(input) ?? throw new InvalidDataException("收藏数据为空");
        string root = Path.GetDirectoryName(path)!;
        bool legacy = false;
        foreach (var image in value.FavoriteAnime ?? [])
        {
            if (image.Asset is not { } file) { legacy |= image.HasPayload; continue; }
            if (!ValidAsset(file) && !migrate) throw new InvalidDataException("收藏图片路径无效");
            if (!migrate) Payload(root, file, true);
            image.Bind(root, file);
        }
        if (legacy && migrate)
        {
            var draft = MediaPreferencesFile.Stage(path, value);
            try
            {
                var check = Read(draft);
                if (!check.FavoriteAnime.Select(x => Hash(x.ImageData)).SequenceEqual(value.FavoriteAnime!.Select(x => Hash(x.ImageData))))
                    throw new InvalidDataException("迁移校验失败");
                File.Move(draft, path, true);
                value = check;
            }
            finally { MediaPreferencesFile.Discard(draft); }
        }
        return value;
    }

    internal static void Write(Stream stream, string root, MediaPreferences value)
    {
        string? Save(AnimeFavorite image)
        {
            if (image.Asset is { } saved && image.AssetRoot == root) return saved;
            byte[] data = image.ImageData;
            if (data.Length == 0) return image.Asset;
            string name = Hash(data) + ".img";
            var folder = Path.Combine(root, Assets);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name);
            var existing = new FileInfo(path);
            if (existing.Exists && existing.Length == data.LongLength && (image.Asset == name || Hash(File.ReadAllBytes(path)) + ".img" == name)) { image.Bind(root, name); return name; }
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp, data);
                if (Hash(File.ReadAllBytes(temp)) + ".img" != name) throw new IOException("收藏文件写入校验失败");
                File.Move(temp, path, true);
            }
            finally { MediaPreferencesFile.Discard(temp); }
            image.Bind(root, name);
            return name;
        }
        JsonSerializer.Serialize(stream, new
        {
            FavoriteAnime = value.FavoriteAnime.Select(x => new { x.MediaId, x.Title, x.SourcePage, x.SavedAt, Asset = Save(x) }),
            value.FavoriteQuotes,
            value.BlockedAnime,
            value.BlockedQuotes
        });
    }

    internal record Row(string Id, string Path, string Source, string Title, bool Liked, bool Reviewed, bool Blocked);
    internal static void Update(string root, IEnumerable<Row> records)
    {
        lock (writeLock)
        {
            _ = provider.Value;
            Directory.CreateDirectory(root);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, Database), Pooling = false }.ToString());
            db.Open();
            using var tx = db.BeginTransaction();
            using var sql = db.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = "CREATE TABLE IF NOT EXISTS pictures(id TEXT PRIMARY KEY,path TEXT,source TEXT,title TEXT,liked INTEGER,reviewed INTEGER,blocked INTEGER)";
            sql.ExecuteNonQuery();
            sql.CommandText = "SELECT * FROM pictures";
            var old = new Dictionary<string, Row>();
            using (var reader = sql.ExecuteReader())
                while (reader.Read()) old[reader.GetString(0)] = new Row(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.GetBoolean(6));
            foreach (var r in records.DistinctBy(r => r.Id))
            {
                if (old.Remove(r.Id, out var prev) && prev == r) continue;
                sql.CommandText = "INSERT OR REPLACE INTO pictures VALUES($id,$p,$s,$t,$l,$r,$b)";
                sql.Parameters.Clear();
                sql.Parameters.AddWithValue("$id", r.Id);
                sql.Parameters.AddWithValue("$p", r.Path);
                sql.Parameters.AddWithValue("$s", r.Source);
                sql.Parameters.AddWithValue("$t", r.Title);
                sql.Parameters.AddWithValue("$l", r.Liked);
                sql.Parameters.AddWithValue("$r", r.Reviewed);
                sql.Parameters.AddWithValue("$b", r.Blocked);
                sql.ExecuteNonQuery();
            }
            foreach (var id in old.Keys)
            {
                sql.CommandText = "DELETE FROM pictures WHERE id=$id";
                sql.Parameters.Clear(); sql.Parameters.AddWithValue("$id", id); sql.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}

public sealed partial class MediaHistoryStore
{
    internal string CatalogPath(HistoryImage item) => Path.GetRelativePath(root, GetImagePath(item));
}

public partial class MainWindow
{
    // Delete only retired, content-addressed files. Delayed saves and rapid re-likes must settle first.
    private async void RetireAssets(string[] removed)
    {
        await System.Threading.Tasks.Task.Delay(2500);
        if (exitRequested || importing || ImageFeedbackSaving || !mediaPreferencesAvailable) return;
        var keep = mediaPreferences.FavoriteAnime.Select(i => i.Asset).ToHashSet();
        var root = Path.GetDirectoryName(mediaPreferencesPath)!;
        try
        {
            var disk = PictureCatalog.ManifestAssets(root).Select(Path.GetFileName).ToHashSet();
            foreach (var name in removed.Where(PictureCatalog.ValidAsset).Distinct())
                if (!keep.Contains(name) && !disk.Contains(name))
                    MediaPreferencesFile.Discard(Path.Combine(root, PictureCatalog.Assets, name));
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }
    private int catalogVersion;
    private async void UpdateCatalog()
    {
        if (appSettings is null || !IsLoaded || mediaHistory is not { } history || !mediaPreferencesAvailable || importing) return;
        int version = ++catalogVersion;
        await System.Threading.Tasks.Task.Delay(450);
        if (catalogVersion != version || importing || exitRequested) return;
        try
        {
            var favorites = mediaPreferences.FavoriteAnime.Select(f => (Image: f, Blocked: IsBlockedAnime(f.MediaId, f.Title))).ToArray();
            var blocked = mediaPreferences.BlockedAnime.ToArray();
            var list = history.Images.Select(i => (Item: i, Viewed: history.HasViewedImage(i), Blocked: IsBlockedAnime(i.MediaId, i.Title), Liked: IsFavoriteAnime(i.MediaId, i.Title))).ToArray();
            await System.Threading.Tasks.Task.Run(() =>
            {
                var rows = favorites.Select(x =>
                {
                    var f = x.Image;
                    var existing = list.FirstOrDefault(e => SameAnime(e.Item.MediaId, e.Item.Title, f.MediaId, f.Title)).Item;
                    var i = existing ?? new HistoryImage { MediaId = f.MediaId, Title = f.Title };
                    return new PictureCatalog.Row(MediaHistoryStore.ViewedImageKey(i), PictureCatalog.Assets + "/" + (f.Asset ?? PictureCatalog.Hash(f.ImageData) + ".img"), f.SourcePage, f.Title, true, true, x.Blocked);
                }).Concat(list.Select(x => new PictureCatalog.Row(MediaHistoryStore.ViewedImageKey(x.Item), history.CatalogPath(x.Item), x.Item.SourcePage, x.Item.Title, x.Liked, x.Viewed || x.Blocked || x.Liked, x.Blocked)));
                var detached = blocked.Where(b => !list.Any(x => SameAnime(x.Item.MediaId, x.Item.Title, b.MediaId, b.Title)))
                    .Select(b => new PictureCatalog.Row(MediaHistoryStore.ViewedImageKey(new HistoryImage { MediaId = b.MediaId, Title = b.Title }), "", "", b.Title, false, true, true));
                if (catalogVersion == version) PictureCatalog.Update(Path.GetDirectoryName(mediaPreferencesPath)!, rows.Concat(detached));
            });
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }
}
