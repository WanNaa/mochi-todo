using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MoChiTodo;

internal static class ConflictCleanupScenarios
{
    internal static void Run(string scratch)
    {
        string root = Directory.CreateDirectory(Path.Combine(scratch, "conflict-test")).FullName;
        string bin = Directory.CreateDirectory(Path.Combine(root, "recycled")).FullName;
        string images = Directory.CreateDirectory(Path.Combine(root, "history-images")).FullName;
        void Write(string name, object value) => File.WriteAllText(Path.Combine(root, name), JsonSerializer.Serialize(value));
        string Conflict(string kind, int n) => $"{kind}.sync-conflict-20261124-0000{n:D2}-ABCDEFG.json";
        var old = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var recent = old.AddHours(2);
        const string imageId = "3105a790-77bd-4e88-9f73-25c69079d696";
        var photo = new { Id = imageId, MediaId = 7, Title = "A", SourcePage = "page", Extension = ".png",
            Origin = "online", ShownCount = 1, LastShownAt = old };
        object History(string source, int count) => new { Images = new[] { photo }, Quotes = new[] {
            new { Id = "a76eb9ca-b25e-4e57-87fd-1063fb07cdf4", Text = "Q", Source = source,
                  LastShownAt = old.AddMinutes(count), ShownCount = count } },
            RemovedOnlineMediaIds = Array.Empty<int>(), RemovedOnlineTitles = Array.Empty<string>(),
            SeenOnlineImageHashes = Array.Empty<string>(), ExistingImported = true };
        object Quote(string author, DateTimeOffset at) => new { Text = "Q", Author = author, Source = "S", Uuid = "123", UpdatedAt = at, Date = "2026-11-15" };
        object Playlist(string key, DateTimeOffset at) => new { ActiveKey = key, LastImageChangedAt = at, CurrentImageId = Guid.NewGuid(), CustomLists = Array.Empty<string>() };
        object Anime(byte[] bytes) => new { Date = "2026-11-15", UpdatedAt = old, MediaId = 7, Title = "A", SourcePage = "page", ImageData = bytes };
        Write("image-playlists.json", Playlist("online", recent));
        Write(Conflict("image-playlists", 1), Playlist("online", old));
        Write(Conflict("image-playlists", 2), Playlist("custom", old));
        Write(Conflict("image-playlists", 3), Playlist("online", recent.AddDays(1)));
        Write("saying.json", Quote("author", recent));
        Write(Conflict("saying", 1), Quote("author", old));
        Write(Conflict("saying", 2), Quote("other author", old));
        Write(Conflict("saying", 3), Quote("other author", old));
        Write("media-history.json", History("S", 3));
        Write(Conflict("media-history", 1), History("S", 2));
        Write(Conflict("media-history", 2), History("lost source", 1));
        byte[] content = [3, 1, 4];
        File.WriteAllBytes(Path.Combine(images, Guid.Parse(imageId).ToString("N") + ".png"), content);
        Write("anime.json", Anime([9]));
        Write(Conflict("anime", 1), Anime(content));
        Write(Conflict("anime", 2), Anime([3, 1, 5]));
        Write(Conflict("tasks", 1), new { Private = true });
        File.WriteAllText(Path.Combine(root, Conflict("saying", 4)), "{broken");

        Action<string> recycle = path => File.Move(path, Path.Combine(bin, Path.GetFileName(path)));
        using (File.Open(Path.Combine(root, Conflict("image-playlists", 1)), FileMode.Open, FileAccess.Write, FileShare.None))
            ConflictCleanup.Run(root, recycle: recycle);
        if (!File.Exists(Path.Combine(root, Conflict("image-playlists", 1)))) throw new Exception("Touched a busy conflict");
        ConflictCleanup.Run(root, recycle: recycle);
        ConflictCleanup.Run(root, recycle: recycle);
        var actual = Directory.GetFiles(bin).Select(Path.GetFileName).ToHashSet();
        if (!actual.SetEquals(new[] { Conflict("anime", 1), Conflict("image-playlists", 1), Conflict("media-history", 1),
            Conflict("saying", 1), Conflict("saying", 2) })) throw new Exception("Unexpected conflict selection");
        Console.WriteLine("Conflict cleanup passed: duplicates, superseded playback, attribution, image bytes, history, busy files and repeat scans.");
    }
}
