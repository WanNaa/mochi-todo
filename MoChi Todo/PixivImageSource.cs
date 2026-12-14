using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MoChiTodo;

internal static class PixivImageSource
{
    internal const string Key = "Pixiv";
    internal const string DisplayName = "Prxiv";
    private const string CreditSeparator = " — ";
    private const int LastRankingPage = 10;
    private const int RankingCacheLimit = 96;
    private static readonly (string Mode, DateOnly ArchiveStart)[] rankingModes =
    [
        ("daily", new(2008, 1, 15)), ("daily_ai", new(2022, 11, 1)),
        ("weekly", new(2010, 6, 15)), ("monthly", new(2010, 6, 15)),
        ("rookie", new(2010, 6, 15)), ("original", new(2014, 1, 15)),
        ("male", new(2012, 1, 15)), ("female", new(2012, 1, 15))
    ];
    private static readonly HttpClient http = new(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 8_000_000 };
    private static readonly ConcurrentDictionary<RankingQuery, (DateTimeOffset ReadAt, Ranking Ranking)> rankings = new();

    internal sealed record Ranking(List<Work> Works, int? Next);
    internal readonly record struct RankingQuery(string Mode, DateOnly? Date, int Page = 1)
    {
        internal Uri Url
        {
            get
            {
                string dateQuery = Date is { } date ? FormattableString.Invariant($"&date={date:yyyyMMdd}") : "";
                string pageQuery = Page > 1 ? FormattableString.Invariant($"&p={Page}") : "";
                return new Uri($"https://www.pixiv.net/ranking.php?mode={Mode}&format=json{dateQuery}{pageQuery}");
            }
        }
    }

    internal static IEnumerable<RankingQuery> SampleRankings(DateOnly latest, Random random)
    {
        var alternatives = new List<RankingQuery>(rankingModes.Length);
        foreach (var (mode, start) in rankingModes.OrderBy(_ => random.Next()))
        {
            var current = new RankingQuery(mode, null);
            int days = latest.DayNumber - start.DayNumber;
            if (days <= 0)
            {
                yield return current;
                continue;
            }

            // Mix recent editions with older ones so broadening the archive does not crowd out new work.
            int range = random.Next(2) == 0 ? Math.Min(days, 180) : days;
            int page = mode == "daily_ai" ? 1 : random.Next(1, 4);
            var archived = new RankingQuery(mode, latest.AddDays(-random.Next(1, range + 1)), page);
            bool preferArchive = random.Next(3) != 0;
            yield return preferArchive ? archived : current;
            alternatives.Add(preferArchive ? current : archived);
        }
        foreach (var query in alternatives) yield return query;
    }

    internal sealed record Work(long Id, string Name, string Artist, Uri Preview)
    {
        internal string Identity => $"Pixiv #{Id}";
        internal Uri Page => new($"https://www.pixiv.net/artworks/{Id}");
    }

    internal static bool IsWorkPage(Uri? page) =>
        page is { Scheme: "https", IdnHost: "www.pixiv.net" or "pixiv.net" } &&
        (page.AbsolutePath.StartsWith("/artworks/", StringComparison.Ordinal) || page.AbsolutePath == "/novel/show.php");

    internal static (string Prefix, string LinkText) SplitCredit(string caption, bool includeSeparator = true)
    {
        int separator = caption.LastIndexOf(CreditSeparator, StringComparison.Ordinal);
        int nameStart = separator + CreditSeparator.Length;
        return separator > 0 && nameStart < caption.Length
            ? (caption[..(includeSeparator ? nameStart : separator)], caption[nameStart..])
            : ("", caption);
    }

    private static Uri? ImageUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.IdnHost == "i.pximg.net" && uri.UserInfo.Length == 0 ? uri : null;

    internal static Ranking? ParseRanking(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var works = new List<Work>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("contents", out var contents) || contents.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var item in contents.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Field(item, "illust_type") != "0" ||
                item.TryGetProperty("is_masked", out var masked) && masked.ValueKind != JsonValueKind.False ||
                !long.TryParse(Field(item, "illust_id"), out var id) || id <= 0 ||
                ImageUrl(Field(item, "url")) is not { } preview) continue;
            string name = Field(item, "title"), artist = Field(item, "user_name");
            if (name.Length > 0 && artist.Length > 0) works.Add(new Work(id, name, artist, preview));
        }
        int? next = int.TryParse(Field(doc.RootElement, "next"), out int page) ? page : null;
        return new Ranking(works, next);
    }

    private static string Field(JsonElement item, string key) =>
        item.TryGetProperty(key, out var field) ? field.ToString().Trim() : "";

    private static async Task<byte[]?> ReadAsync(Uri url, Uri? page, string type, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("MoChiTodo/1.6");
            request.Headers.Referrer = page;
            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            string? mime = response.Content.Headers.ContentType?.MediaType;
            if (!response.IsSuccessStatusCode || mime?.StartsWith(type, StringComparison.OrdinalIgnoreCase) != true)
                return null;
            return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }
        catch (HttpRequestException) { return null; }
        catch (OperationCanceledException) { return null; }
    }

    internal static async IAsyncEnumerable<AnimeCache> ReadImages(Func<string, bool> eligible,
        [EnumeratorCancellation] CancellationToken cancellation)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = budget.Token;
        try
        {
            var japanTime = DateTime.UtcNow.AddHours(9);
            var latest = DateOnly.FromDateTime(japanTime).AddDays(japanTime.Hour < 12 ? -2 : -1);
            var pages = new Queue<RankingQuery>(SampleRankings(latest, Random.Shared));
            var requestedPages = new HashSet<RankingQuery>();
            var attempted = new HashSet<long>();
            while (pages.TryDequeue(out var page) && !token.IsCancellationRequested)
            {
                if (!requestedPages.Add(page)) continue;
                var ranking = await ReadRankingAsync(page, token);
                if (ranking is null)
                {
                    if (page.Page > 1) pages.Enqueue(page with { Page = 1 });
                    continue;
                }
                if (ranking.Next is int next && next > page.Page && next <= LastRankingPage)
                    pages.Enqueue(page with { Page = next });

                using var pageBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
                pageBudget.CancelAfter(TimeSpan.FromSeconds(8));
                var pending = ranking.Works.Where(work => !attempted.Contains(work.Id) && eligible(work.Identity))
                    .DistinctBy(work => work.Id).OrderBy(_ => Random.Shared.Next()).Take(3)
                    .Select(work =>
                    {
                        attempted.Add(work.Id);
                        return ReadCandidateAsync(work, pageBudget.Token);
                    }).ToList();
                while (pending.Count > 0 && !token.IsCancellationRequested)
                {
                    var completed = await Task.WhenAny(pending);
                    pending.Remove(completed);
                    if (await completed is { } candidate && !token.IsCancellationRequested && eligible(candidate.Title))
                        yield return candidate;
                }
            }
        }
        finally { budget.Cancel(); }
    }

    private static async Task<Ranking?> ReadRankingAsync(RankingQuery query, CancellationToken token)
    {
        var cacheDuration = query.Date is null ? TimeSpan.FromMinutes(3) : TimeSpan.FromMinutes(30);
        if (rankings.TryGetValue(query, out var cached) && DateTimeOffset.UtcNow - cached.ReadAt < cacheDuration)
            return cached.Ranking;
        using var requestBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
        requestBudget.CancelAfter(TimeSpan.FromSeconds(4));
        byte[]? payload = await ReadAsync(query.Url, null, "application/json", requestBudget.Token);
        if (payload is null) return null;
        try
        {
            var result = ParseRanking(payload);
            if (result != null)
            {
                rankings[query] = (DateTimeOffset.UtcNow, result);
                if (rankings.Count > RankingCacheLimit)
                    foreach (var entry in rankings.OrderBy(item => item.Value.ReadAt).Take(rankings.Count - RankingCacheLimit))
                        rankings.TryRemove(entry.Key, out _);
            }
            return result;
        }
        catch (JsonException) { return null; }
    }

    private static async Task<AnimeCache?> ReadCandidateAsync(Work work, CancellationToken token)
    {
        try
        {
            byte[]? image = await ReadWorkAsync(work, token).ConfigureAwait(false);
            return image is { Length: > 0 } ? new AnimeCache
            {
                Title = work.Identity, CustomCaption = work.Name + CreditSeparator + work.Artist,
                SourcePage = work.Page.AbsoluteUri, ImageData = image
            } : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static Uri? RankingMasterUrl(Uri preview)
    {
        string path = preview.AbsolutePath;
        int start = path.IndexOf("/img-master/", StringComparison.Ordinal);
        return start > 3 && path.StartsWith("/c/", StringComparison.Ordinal)
            ? new Uri(preview, path[start..]) : null;
    }

    private static async Task<byte[]?> ReadWorkAsync(Work work, CancellationToken token)
    {
        var page = work.Page;
        var detail = new Uri($"https://www.pixiv.net/ajax/illust/{work.Id}");
        var master = RankingMasterUrl(work.Preview);
        using var earlyDownloadScope = CancellationTokenSource.CreateLinkedTokenSource(token);
        var earlyDownload = master == null ? null : ReadAsync(master, page, "image/", earlyDownloadScope.Token);
        try
        {
            byte[]? metadata = await ReadAsync(detail, page, "application/json", token).ConfigureAwait(false);
            if (metadata == null)
                return await ReadAsync(work.Preview, page, "image/", token).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(metadata);
            if (!doc.RootElement.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object ||
                Field(body, "xRestrict") != "0" ||
                body.TryGetProperty("illustType", out var type) && type.ToString() != "0") return null;

            Uri? regular = body.TryGetProperty("urls", out var urls) && urls.ValueKind == JsonValueKind.Object
                ? ImageUrl(Field(urls, "regular")) : null;
            if (urls.ValueKind == JsonValueKind.Object && ImageUrl(Field(urls,"original")) is {} full && full != regular)
            {
                using var prefer = CancellationTokenSource.CreateLinkedTokenSource(token);
                prefer.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var high = await ReadAsync(full,page,"image/",prefer.Token).ConfigureAwait(false);
                    if (high is {Length: > 0}) return high;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                catch (HttpRequestException) { }
            }
            byte[]? image = regular == null ? null : regular == master && earlyDownload != null
                ? await earlyDownload.ConfigureAwait(false) : await ReadAsync(regular, page, "image/", token).ConfigureAwait(false);
            return image ?? await ReadAsync(work.Preview, page, "image/", token).ConfigureAwait(false);
        }
        finally { earlyDownloadScope.Cancel(); }
    }
}
