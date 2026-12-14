using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MoChiTodo;

internal enum WebScreenshotSite { AnimeHistory, AnimationScreencaps, AnimeScreens4K }

internal static class WebScreenshotSource
{
    private static readonly Uri animeHistory = new("https://animehistory.org/gallery/screencaps/");
    private static readonly Uri animationScreencaps = new("https://animationscreencaps.com/category/non-disney/studio-ghibli/");
    private static readonly Uri animeScreens4K = new("https://www.animescreens4k.fr/");
    private static readonly HttpClient client = new()
    {
        MaxResponseContentBufferSize = 12_000_000,
        Timeout = TimeSpan.FromSeconds(8)
    };
    private static readonly ConcurrentDictionary<string, DateTimeOffset> pausedHosts = new();

    private sealed record Work(string Title, Uri Page);

    public static async Task<AnimeCache?> FindAsync(WebScreenshotSite site, Func<string, bool> canShow, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var token = deadline.Token;
        Uri catalog = site switch
        {
            WebScreenshotSite.AnimeHistory => animeHistory,
            WebScreenshotSite.AnimationScreencaps => animationScreencaps,
            _ => animeScreens4K
        };
        string pattern = site switch
        {
            WebScreenshotSite.AnimeHistory =>
                """href="(?<url>/gallery/screencaps/[\w-]+/)"[^>]*class="gal-series-card[^"]*"[^>]*>.{0,2000}?class="gal-card-title-text">(?<title>[^<]+)""",
            WebScreenshotSite.AnimationScreencaps =>
                """href="(?<url>https://animationscreencaps\.com/[\w-]+/?)"\s+rel="bookmark">(?<title>[^<]+)""",
            _ =>
                """class="as4k-ac"\s+href="(?<url>https://www\.animescreens4k\.fr/[\w-]+/)"[^>]*>.{0,1400}?class="as4k-ac-t">(?<title>[^<]+)"""
        };
        string html = await ReadPageAsync(catalog, token);
        var works = Matches(html, pattern)
            .Select(match => new Work(WorkTitle(match.Groups["title"].Value),
                new Uri(catalog, WebUtility.HtmlDecode(match.Groups["url"].Value))))
            .Where(work => work.Title.Length > 0 && canShow(work.Title))
            .DistinctBy(work => work.Page)
            .OrderBy(_ => Random.Shared.Next())
            .Take(2);

        foreach (var work in works)
        {
            try
            {
                var (page, images) = await FindImagesAsync(site, work.Page, token);
                foreach (var image in images.OrderBy(_ => Random.Shared.Next()).Take(2))
                {
                    using var response = await GetAsync(image, token);
                    if (!response.IsSuccessStatusCode ||
                        response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
                        continue;
                    byte[] bytes = await response.Content.ReadAsByteArrayAsync(token);
                    byte[]? validImage = await Task.Run(() => ValidateImage(bytes), token);
                    if (validImage is null) continue;
                    return new AnimeCache { Title = work.Title, ImageData = validImage, SourcePage = page.AbsoluteUri };
                }
            }
            catch (HttpRequestException) { /* Try another work if its gallery is unavailable. */ }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
        return null;
    }

    private static async Task<(Uri Page, Uri[] Images)> FindImagesAsync(
        WebScreenshotSite site, Uri page, CancellationToken token)
    {
        string html = await ReadPageAsync(page, token);
        if (site == WebScreenshotSite.AnimeHistory)
        {
            var episodes = ReadLinks(html, page,
                @"href=""(?<url>/gallery/screencaps/\?series=\d+&(?:amp;)?folder=[^""]+)""");
            if (episodes.Length > 0)
            {
                page = episodes[Random.Shared.Next(episodes.Length)];
                html = await ReadPageAsync(page, token);
            }
            return (page, ReadLinks(html, page,
                @"src=""(?<url>/uploads/screencaps/[^""]+\.(?:jpe?g|png|webp))"""));
        }
        if (site == WebScreenshotSite.AnimationScreencaps)
        {
            string path = page.AbsolutePath.TrimEnd('/');
            string pagePattern = Regex.Escape(path) + @"/page/(?<number>\d{1,4})\b";
            int pageCount = Matches(html, pagePattern)
                .Select(match => int.Parse(match.Groups["number"].Value))
                .DefaultIfEmpty(1).Max();
            int number = Random.Shared.Next(1, pageCount + 1);
            if (number > 1)
            {
                page = new Uri(page, $"{path}/page/{number}/");
                html = await ReadPageAsync(page, token);
            }
            return (page, ReadLinks(html, page,
                @"href=""(?<url>https://(?:i[0-3]\.wp\.com/)?imgs\.screencaps\.us/[^""]+/full/[^""]+)"""));
        }

        return ReadAnimeScreens4KPreview(html, page);
    }

    private static (Uri Page, Uri[] Images) ReadAnimeScreens4KPreview(string html, Uri page)
    {
        string slug = Regex.Replace(page.AbsolutePath.Trim('/'), @"-\d+$", "");
        var previews = Matches(html,
            """<a\b[^>]*href="(?<episode>https://www\.animescreens4k\.fr/[\w-]+-\d+/)"[^>]*>(?:(?!</a>).){0,700}?(?:background-image:url\(['"]?|src=")(?<url>https://www\.animescreens4k\.fr/wp-content/uploads/[^'"()\s]+)""")
            .Where(match => new Uri(match.Groups["episode"].Value).AbsolutePath
                .StartsWith($"/{slug}-", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (previews.Length == 0) return (page, []);
        var preview = previews[Random.Shared.Next(previews.Length)];
        return (new Uri(preview.Groups["episode"].Value),
            [new Uri(WebUtility.HtmlDecode(preview.Groups["url"].Value))]);
    }

    private static IEnumerable<Match> Matches(string html, string pattern) =>
        Regex.Matches(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline,
            TimeSpan.FromSeconds(2)).Cast<Match>();

    private static Uri[] ReadLinks(string html, Uri page, string pattern) =>
        Matches(html, pattern)
            .Select(match => new Uri(page, WebUtility.HtmlDecode(match.Groups["url"].Value)))
            .Distinct().ToArray();

    private static string WorkTitle(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(html).Trim(), @"\s*\(\d{4}\)(?:\s*\[[^\]]+\])?$", "");

    private static async Task<string> ReadPageAsync(Uri page, CancellationToken token)
    {
        using var response = await GetAsync(page, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token);
    }

    private static async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken token)
    {
        if (pausedHosts.TryGetValue(uri.Host, out var pausedUntil) && pausedUntil > DateTimeOffset.UtcNow)
            throw new HttpRequestException("Image source is temporarily rate limited.", null,
                HttpStatusCode.TooManyRequests);

        var response = await client.GetAsync(uri, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter;
            pausedHosts[uri.Host] = retry?.Date ??
                DateTimeOffset.UtcNow.Add(retry?.Delta ?? TimeSpan.FromMinutes(5));
        }
        return response;
    }

    private static byte[]? ValidateImage(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes);
            using var image = Image.FromStream(input);
            if (image.Width < 600 || image.Width < image.Height * 1.25) return null;
            if (image.RawFormat.Guid != ImageFormat.Bmp.Guid) return bytes;
            using var output = new MemoryStream();
            image.Save(output, ImageFormat.Jpeg);
            return output.ToArray();
        }
        catch (ArgumentException) { return null; }
    }
}
