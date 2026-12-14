using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoChiTodo;

public partial class MainWindow
{
    private sealed record BannerFrame(byte[] Bytes, BitmapSource Bitmap);
    private readonly Dictionary<Guid, Task<BannerFrame?>> nearbyBannerFrames = [];
    private (Guid Image, string? List, int Edge) bannerPrefetchKey;
    private int localBannerRequest;
    private Guid? requestedBannerId;
    private Task bannerCacheWrite = Task.CompletedTask;

    private int BannerDecodeEdge() => Math.Clamp(
        (int)Math.Ceiling(Math.Max(AnimeBanner.ActualWidth, AnimeBanner.ActualHeight) *
            VisualTreeHelper.GetDpi(AnimeBanner).PixelsPerDip), 720, 2560);

    private static BitmapSource DecodeBanner(byte[] bytes, int edge)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return AttachmentPictures.Read(stream, edge);
    }

    private static Task<BannerFrame?> ReadBannerAsync(MediaHistoryStore history, HistoryImage item, int edge) =>
        Task.Run<BannerFrame?>(() =>
        {
            try
            {
                byte[] bytes = history.ReadImage(item);
                return new BannerFrame(bytes, DecodeBanner(bytes, edge));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return null;
            }
        });

    private void PrefetchBannerNeighbors(List<HistoryImage> items, int position)
    {
        if (mediaHistory is not { } history || position < 0 || items.Count < 2) return;
        var key = (Image: items[position].Id, List: imagePlaylists?.State.ActiveKey, Edge: BannerDecodeEdge());
        if (key == bannerPrefetchKey) return;
        bool sameSize = key.Edge == bannerPrefetchKey.Edge;
        bannerPrefetchKey = key;
        bool online = key.List is null or ImagePlaylistStore.Online;
        var neighbors = new[] { position - 1, position + 1 }
            .Select(i => online ? i : (i + items.Count) % items.Count)
            .Where(i => i >= 0 && i < items.Count).Select(i => items[i]).DistinctBy(item => item.Id).ToArray();
        var keep = neighbors.Select(item => item.Id).ToHashSet();
        foreach (var id in nearbyBannerFrames.Keys.Where(id => !sameSize || !keep.Contains(id)).ToArray())
            nearbyBannerFrames.Remove(id);
        foreach (var item in neighbors)
            if (!nearbyBannerFrames.ContainsKey(item.Id))
                nearbyBannerFrames.Add(item.Id, ReadBannerAsync(history, item, key.Edge));
    }

    private void QueueBannerCache(AnimeCache anime)
    {
        string path = animePath;
        bannerCacheWrite = bannerCacheWrite.ContinueWith(_ =>
        {
            string draft = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var stream = File.Create(draft)) JsonSerializer.Serialize(stream, anime);
                File.Move(draft, path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(draft); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }, TaskScheduler.Default);
    }
}
