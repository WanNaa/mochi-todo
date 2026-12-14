using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MoChiTodo;

public sealed class ImagePlaylistStore
{
    public const string Online = "online";
    public const string Favorites = "favorites";
    private readonly string path;
    public ImagePlaylistState State { get; private set; }

    public ImagePlaylistStore(string? storageRoot = null)
    {
        string root = storageRoot ?? StoragePaths.Root;
        path = Path.Combine(root, "image-playlists.json");
        State = File.Exists(path)
            ? JsonSerializer.Deserialize<ImagePlaylistState>(File.ReadAllText(path))
                ?? throw new InvalidDataException("播放列表数据为空")
            : new ImagePlaylistState();
        State.FavoriteImageIds ??= [];
        State.CustomLists ??= [];
        State.Artists ??= [];
        State.ShuffleOrder ??= [];
        State.PlayedImageIds ??= [];
        State.CropPositions ??= [];
        if (State.BannerMode is null)
        {
            // Older versions saved the mode alongside each image's alignment.
            var currentMode = State.CurrentImageId is { } id
                ? State.CropPositions.GetValueOrDefault(id)?.LegacyMode : null;
            var preferences = State.CropPositions.Values.Select(frame => frame?.LegacyMode)
                .Where(mode => mode is "fit" or "stretch" or "original").Distinct().ToArray();
            State.BannerMode = currentMode ?? (preferences.Length == 1 ? preferences[0] : "crop");
        }
        foreach (var frame in State.CropPositions.Values)
            if (frame is not null) frame.LegacyMode = null;
        if (State.IntervalMinutes < 1) State.IntervalMinutes = 30;
        if (State.WbossIntervalMinutes < 1) State.WbossIntervalMinutes = WbossCoverSource.DefaultIntervalMinutes;
        foreach (var list in State.CustomLists) list.ImageIds ??= [];
        if (State.ActiveKey is not (Online or Favorites) && !IsArtist(State.ActiveKey) &&
            !State.CustomLists.Any(list => list.Id.ToString("N") == State.ActiveKey))
            State.ActiveKey = Online;
    }

    public string ActiveName => State.ActiveKey switch
    {
        Online => "在线更新",
        Favorites => "收藏精选",
        _ => Artists.FirstOrDefault(artist => artist.Key == State.ActiveKey)?.Name
            ?? State.CustomLists.FirstOrDefault(list => list.Id.ToString("N") == State.ActiveKey)?.Name
            ?? "在线更新"
    };

    internal IEnumerable<ArtistImagePlaylist> Artists => ArtistImagePlaylist.Builtins.Concat(State.Artists);

    internal bool IsArtist(string key) => Artists.Any(artist => artist.Key == key);

    internal ArtistImagePlaylist AddArtist(string name, MediaHistoryStore history)
    {
        name = name.Trim();
        if (name.Length == 0 || Artists.Any(artist =>
            string.Equals(artist.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("请输入一个尚未使用的画师名称。", nameof(name));
        var artist = new ArtistImagePlaylist($"artist-{Guid.NewGuid():N}", name);
        string folder = history.CreateArtistFolder(artist.Key);
        try { Change(state => state.Artists.Add(artist)); }
        catch
        {
            try { Directory.Delete(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return artist;
    }

    internal bool DeleteArtist(string key, MediaHistoryStore history)
    {
        if (!ArtistImagePlaylist.IsCustomKey(key) || !State.Artists.Any(artist => artist.Key == key)) return false;
        Change(state =>
        {
            state.Artists.RemoveAll(artist => artist.Key == key);
            if (state.ActiveKey == key) SelectPlaylist(state, Online);
        });
        history.RemoveEmptyArtistDirectory(key);
        return true;
    }

    public int ActiveIntervalMinutes => GetIntervalMinutes(State.ActiveKey);

    internal int GetIntervalMinutes(string key) => key == WbossCoverSource.Key
        ? State.WbossIntervalMinutes : State.IntervalMinutes;

    internal void SetIntervalMinutes(string key, int minutes)
    {
        if (minutes < 1) throw new ArgumentOutOfRangeException(nameof(minutes));
        if (GetIntervalMinutes(key) == minutes) return;
        Change(state =>
        {
            bool covers = key == WbossCoverSource.Key;
            if (covers) state.WbossIntervalMinutes = minutes;
            else state.IntervalMinutes = minutes;
            if (covers == (state.ActiveKey == WbossCoverSource.Key))
                state.LastImageChangedAt = DateTimeOffset.UtcNow;
        });
    }

    public void Change(Action<ImagePlaylistState> change)
    {
        string previous = JsonSerializer.Serialize(State);
        change(State);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(State));
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch
        {
            State = JsonSerializer.Deserialize<ImagePlaylistState>(previous)!;
            throw;
        }
    }

    public List<HistoryImage> Items(MediaHistoryStore history, MediaPreferences preferences)
    {
        IEnumerable<HistoryImage> items;
        if (State.ActiveKey == Online)
            items = history.Images.Where(item => item.Origin == Online || item.ShownInOnline).Reverse();
        else if (IsArtist(State.ActiveKey))
            items = history.ArtistImages(State.ActiveKey);
        else
        {
            var ids = State.ActiveKey == Favorites
                ? State.FavoriteImageIds
                : State.CustomLists.FirstOrDefault(list => list.Id.ToString("N") == State.ActiveKey)?.ImageIds
                    ?? [];
            var byId = history.PlaylistImages(ids).ToDictionary(item => item.Id);
            items = ids.Distinct().Where(byId.ContainsKey).Select(id => byId[id]);
            if (State.ActiveKey == Favorites)
                items = items.Where(item => preferences.FavoriteAnime.Any(favorite =>
                    SameAnime(favorite.MediaId, favorite.Title, item.MediaId, item.Title)));
        }
        items = items.Where(item => !preferences.BlockedAnime.Any(blocked =>
            SameAnime(blocked.MediaId, blocked.Title, item.MediaId, item.Title)));
        var listItems = items.ToList();
        if (State.ActiveKey is not (Online or WbossCoverSource.Key) && State.Shuffle)
        {
            var positions = State.ShuffleOrder.Select((id, index) => (id, index))
                .ToDictionary(pair => pair.id, pair => pair.index);
            listItems = listItems.OrderBy(item => positions.GetValueOrDefault(item.Id, int.MaxValue))
                .ToList();
        }
        return listItems;
    }

    public void Select(string key)
    {
        if (key is not (Online or Favorites) && !IsArtist(key) &&
            !State.CustomLists.Any(list => list.Id.ToString("N") == key))
            throw new ArgumentException("播放列表不存在", nameof(key));
        Change(state => SelectPlaylist(state, key));
    }

    private static void SelectPlaylist(ImagePlaylistState state, string key)
    {
        state.ActiveKey = key;
        state.CurrentImageId = null;
        state.LastImageChangedAt = DateTimeOffset.UtcNow;
        state.ShuffleOrder.Clear();
        state.PlayedImageIds.Clear();
        state.PlayedKey = key;
    }

    public void SetCurrent(Guid id) => Change(state =>
    {
        state.CurrentImageId = id;
        state.LastImageChangedAt = DateTimeOffset.UtcNow;
        if (state.ActiveKey == Online) return;
        if (state.PlayedKey != state.ActiveKey)
        {
            state.PlayedKey = state.ActiveKey;
            state.PlayedImageIds.Clear();
        }
        if (!state.PlayedImageIds.Contains(id)) state.PlayedImageIds.Add(id);
    });

    public Guid? NextRandomId(IReadOnlyList<HistoryImage> items, Guid? current)
    {
        var choices = items.Where(item => item.Id != current &&
            State.PlayedKey == State.ActiveKey && !State.PlayedImageIds.Contains(item.Id)).ToList();
        if (choices.Count == 0)
        {
            choices = items.Where(item => item.Id != current).ToList();
            if (choices.Count == 0) return null;
            Change(state =>
            {
                state.PlayedKey = state.ActiveKey;
                state.PlayedImageIds.Clear();
                if (current is { } id) state.PlayedImageIds.Add(id);
            });
        }
        return choices[Random.Shared.Next(choices.Count)].Id;
    }

    public void RebuildShuffleOrder(IEnumerable<Guid> ids) => Change(state =>
    {
        state.ShuffleOrder = ids.OrderBy(_ => Random.Shared.Next()).ToList();
    });

    private static bool SameAnime(int firstId, string firstTitle, int secondId, string secondTitle) =>
        firstId != 0 && secondId != 0
            ? firstId == secondId
            : string.Equals(firstTitle, secondTitle, StringComparison.OrdinalIgnoreCase);
}

public sealed class ImagePlaylistState
{
    public string ActiveKey { get; set; } = ImagePlaylistStore.Online;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OnlineSourcesCollapsed { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ArtistsCollapsed { get; set; }
    public bool AutoAdvance { get; set; } = true;
    public bool Shuffle { get; set; }
    public int IntervalMinutes { get; set; } = 30;
    public int WbossIntervalMinutes { get; set; } = WbossCoverSource.DefaultIntervalMinutes;
    public DateTimeOffset LastImageChangedAt { get; set; }
    public Guid? CurrentImageId { get; set; }
    public List<Guid> FavoriteImageIds { get; set; } = [];
    public List<CustomImagePlaylist> CustomLists { get; set; } = [];
    public List<ArtistImagePlaylist> Artists { get; set; } = [];
    public List<Guid> ShuffleOrder { get; set; } = [];
    public string PlayedKey { get; set; } = "";
    public List<Guid> PlayedImageIds { get; set; } = [];
    public string? BannerMode { get; set; }
    public Dictionary<Guid, ImageCrop> CropPositions { get; set; } = [];
}

public sealed class ImageCrop
{
    public double? AnchorX { get; set; }
    public double? AnchorY { get; set; }
    public int Horizontal { get; set; } = 1;
    public int Vertical { get; set; } = 1;
    [JsonPropertyName("Mode"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyMode { get; set; }
}

public sealed class CustomImagePlaylist
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "我的列表";
    public List<Guid> ImageIds { get; set; } = [];
}
