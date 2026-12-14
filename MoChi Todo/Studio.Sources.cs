using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Windows.Networking.Connectivity;

namespace MoChiTodo;

public partial class MainWindow
{
    private sealed record PoolEntry(string Source, AnimeCache Image);
    private static string PoolFolder => Path.Combine(StoragePaths.Root, "offline-pool");
    private bool filling;
    private readonly HashSet<string> consuming = new();
    internal static ProviderStats NextStats(ProviderStats? before, bool ok, long ms, DateTimeOffset now)
    {
        int failures = ok ? 0 : Math.Min(10, (before?.Failures ?? 0) + 1);
        var retry = failures < 3 ? DateTimeOffset.MinValue : now.AddMinutes(Math.Min(60, Math.Pow(2, failures - 3)));
        return new((before?.Count ?? 0) + 1, (before?.Ok ?? 0) + (ok ? 1 : 0), (before?.Elapsed ?? 0) + ms, failures, retry);
    }
    private void ProviderResult(string key, bool ok, long start)
    {
        if (exitRequested || importing) return;
        Studio.Stats[key]=NextStats(Studio.Stats.GetValueOrDefault(key),ok,(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds,DateTimeOffset.Now);
        statsDirty=true;
    }
    private IEnumerable<string> SourceOrder(string? key = null)
    {
        var enabled = EnabledImageSources().Distinct();
        if (!string.IsNullOrEmpty(key)) return enabled.Where(x => x == key);
        return enabled.Where(x => Studio.Stats.GetValueOrDefault(x)?.Retry > DateTimeOffset.Now ? false : true)
            .OrderBy(x => -Math.Log(Math.Max(1e-12, Random.Shared.NextDouble())) / (Math.Clamp(Studio.Weights.GetValueOrDefault(x, 1), 1, 10)*Affinity(x)));
    }
    private static FileInfo[] PoolFiles() => !Directory.Exists(PoolFolder) ? [] : new DirectoryInfo(PoolFolder).GetFiles("*.json")
        .Where(f => f.Name.Length == 69 && f.Name[..64].All(Uri.IsHexDigit)).OrderBy(f => f.LastWriteTimeUtc).ToArray();
    private bool NetworkAllowed()
    {
        if (!Studio.Unmetered) return true;
        try { return NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost().NetworkCostType == NetworkCostType.Unrestricted; }
        catch { return false; }
    }
    private void TrimPool()
    {
        var files = PoolFiles().Where(x => !consuming.Contains(x.FullName)).ToList();
        long total = files.Sum(f => f.Length);
        foreach (var file in files.ToArray())
        {
            if (files.Count <= Studio.Pool && total <= Studio.PoolMb * 1048576L && file.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-7)) break;
            total -= file.Length; files.Remove(file); file.Delete();
        }
    }
    private async void FillPool()
    {
        if (suspended || LowSpace() || filling || Studio.Pool <= 0 || exitRequested || importing || !NetworkAllowed()) return;
        filling = true;
        try
        {
            TrimPool();
            int quota = Math.Min(4, Studio.Pool - PoolFiles().Length);
            if (quota <= 0) return;
            Directory.CreateDirectory(PoolFolder);
            if (mediaHistory is { } store) await store.LoadLegacyOnlineImageHashesAsync();
            while (quota-- > 0 && !LowSpace() && !exitRequested && !importing && Studio.Pool > 0)
            {
                var source = SourceOrder().FirstOrDefault(k => imagePlaylists?.IsArtist(k) != true);
                if (source == null) return;
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(18));
                bool Enabled() => Studio.Pool > 0 && !exitRequested && !importing && !cancel.IsCancellationRequested && EnabledImageSources().Contains(source);
                bool ok = false;
                long start = Stopwatch.GetTimestamp();
                await FetchCandidate(source, Enabled, async (img, _) =>
                {
                    if (!Enabled() || ShouldSkipOnlineAnime(img.MediaId, img.Title)) return false;
                    var hash = MediaHistoryStore.ImageHash(img.ImageData);
                    string path = Path.Combine(PoolFolder, hash + ".json");
                    if (File.Exists(path) || IsBlockedImageHash(hash) || mediaHistory?.HasShownOnlineImageHash(hash) == true) return false;
                    var bytes = await Task.Run(() => { DecodeBanner(img.ImageData, 120); return JsonSerializer.SerializeToUtf8Bytes(new PoolEntry(source, img)); });
                    if (!Enabled() || PoolFiles().Length >= Studio.Pool || PoolFiles().Sum(f => f.Length) + bytes.Length > Studio.PoolMb * 1048576L) return false;
                    string draft = path + ".part";
                    try
                    {
                        await File.WriteAllBytesAsync(draft, bytes, cancel.Token);
                        if (!Enabled()) return false;
                        File.Move(draft, path);
                        return ok = true;
                    }
                    finally { MediaPreferencesFile.Discard(draft); }
                }, cancel.Token);
                if (Enabled() || cancel.IsCancellationRequested) ProviderResult(source, ok, start);
                if (!ok) break;
                await Task.Delay(1200);
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally { filling = false; }
    }
    private async Task<bool> ConsumePool(string? source, Func<bool> current)
    {
        try
        {
            int edge = BannerDecodeEdge();
            foreach (var file in PoolFiles().OrderBy(_ => Random.Shared.Next()))
            {
                if (!current() || Studio.Pool <= 0) return false;
                if (!consuming.Add(file.FullName)) continue;
                bool discard = false;
                try
                {
                    if (file.Length > 40000000 || file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)) { discard = true; continue; }
                    var entry = await Task.Run(() => JsonSerializer.Deserialize<PoolEntry>(File.ReadAllBytes(file.FullName)));
                    if (entry?.Image?.ImageData == null || MediaHistoryStore.ImageHash(entry.Image.ImageData) + ".json" != file.Name) { discard = true; continue; }
                    if (!EnabledImageSources().Contains(entry.Source)) { discard = true; continue; }
                    if (!string.IsNullOrEmpty(source) && entry.Source != source) continue;
                    var decoded = await Task.Run(() => DecodeBanner(entry.Image.ImageData, edge));
                    if (!current() || !EnabledImageSources().Contains(entry.Source)) return false;
                    discard = true;
                    if (await TryShowOnlineAnimeAsync(entry.Image, decoded)) return true;
                }
                catch (Exception ex) { Debug.WriteLine(ex); discard = true; }
                finally { consuming.Remove(file.FullName); if (discard) MediaPreferencesFile.Discard(file.FullName); }
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        return false;
    }
    internal void SourceOptions(Window owner)
    {
        if (appSettings == null) return;
        var body = new StackPanel();
        var weights = new Dictionary<string, ComboBox>();
        var history = mediaHistory?.Images ?? [];
        var grouped = history.GroupBy(i => i.ArtistKey ?? OnlineImageGroup.Identify(i.MediaId, i.Title, i.SourcePage, i.CustomFeed, appSettings.State.CustomImageSources).Key).ToDictionary(g => g.Key);
        body.Children.Add(Line("图源抽取权重（1–10）", 17));
        foreach (var src in CustomImageFeed.Options(appSettings.State).Concat(ArtistSourceOptions()))
        {
            var weight = Options(Enumerable.Range(1, 10).Select(x => x.ToString()).ToArray()); weight.Width = 72;
            weight.SelectedIndex = Math.Clamp(Studio.Weights.GetValueOrDefault(src.Key, 1) - 1, 0, 9);
            weights[src.Key] = weight;
            var stat = Studio.Stats.GetValueOrDefault(src.Key);
            var images = grouped.GetValueOrDefault(src.Key);
            int total = images?.Count() ?? 0;
            int liked = images?.Count(i => IsFavoriteAnime(i.MediaId, i.Title)) ?? 0;
            var title = Line(src.Name + (src.Enabled ? "" : "（未启用）")); title.Width = 222;
            body.Children.Add(Bar(title, weight));
            string text = total > 0 ? $"喜欢 {liked}/{total}（{(double)liked / total:P0}）" : "暂无浏览记录";
            if (stat is { Count: > 0 }) text += $"    成功 {stat.Ok}/{stat.Count}（{(double)stat.Ok / stat.Count:P0}）    平均 {stat.Elapsed / stat.Count} ms";
            if (stat?.Retry > DateTimeOffset.Now) text += $"    {stat.Retry.LocalDateTime:HH:mm} 恢复";
            body.Children.Add(Line(text, 13));
        }
        var count = Options("0", "3", "5", "10", "20", "50"); count.IsEditable = true; count.Text = Studio.Pool.ToString();
        var limit = Options("50", "100", "200", "500"); limit.IsEditable = true; limit.Text = Studio.PoolMb.ToString();
        var cost = Tick("仅在非按流量计费网络预取", Studio.Unmetered);
        Field(body, "离线预取张数（0 关闭，最多 50）", count); Field(body, "空间上限（10–2048 MiB）", limit); body.Children.Add(cost);
        var crop = Tick("裁剪时自动寻找画面主体", Studio.SmartCrop); body.Children.Add(crop);
        while (Form("图源偏好与离线图片", body, owner))
        {
            if (!int.TryParse(count.Text, out int n) || n is < 0 or > 50 || !int.TryParse(limit.Text, out int mb) || mb is < 10 or > 2048)
            { MessageBox.Show("请检查预取张数和空间上限。"); continue; }
            SaveStudio(s =>
            {
                s.Pool = n; s.PoolMb = mb; s.Unmetered = cost.IsChecked == true; s.SmartCrop = crop.IsChecked == true;
                s.Weights = weights.Where(x => x.Value.SelectedIndex > 0).ToDictionary(x => x.Key, x => x.Value.SelectedIndex + 1);
            });
            try { TrimPool(); } catch (IOException ex) { MessageBox.Show(ex.Message); }
            FillPool(); ApplyCrop(); break;
        }
    }
}
