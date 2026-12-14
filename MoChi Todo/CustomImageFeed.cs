using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace MoChiTodo;

public sealed record CustomImageSource(Guid Id, string Name, string Address, string ImageField = "", bool Enabled = true);
public sealed record ImageFeedCredit(Guid Id, string Name);

internal sealed record ImageSourceOption(string Key, string Name, string Detail, bool Enabled, Guid? CustomId = null,
    bool Artist = false)
{
    internal string DisplayName => Key == "AniList" ? Detail : Name;

    internal void SetEnabled(AppSettings state, bool enabled)
    {
        if (Artist)
        {
            state.EnabledArtistSources.RemoveAll(key => key == Key);
            if (enabled) state.EnabledArtistSources.Add(Key);
            return;
        }
        if (CustomId is { } id)
        {
            int index = state.CustomImageSources.FindIndex(s => s.Id == id);
            if (index >= 0) state.CustomImageSources[index] = state.CustomImageSources[index] with { Enabled = enabled };
            return;
        }
        state.DisabledSources.RemoveAll(k => k == Key);
        if (!enabled) state.DisabledSources.Add(Key);
    }

    internal bool GroupEnabled(AppSettings state) =>
        Artist ? state.EnabledArtistSources.Contains(Key) : !state.DisabledSources.Contains(Key);
}

internal static class CustomImageFeed
{
    internal static readonly (string Key, string Name, string Detail)[] Builtins =
    [
        ("AniList","AniList","动漫横幅"), ("AnimeHistory","Anime History","动画剧照"),
        ("AnimationScreencaps","Animation Screencaps","吉卜力剧照"), ("AnimeScreens4K","Anime Screens 4K","动画截帧"),
        (PixivImageSource.Key,PixivImageSource.DisplayName,"多个榜单的最新及往期静态插画")
    ];
    internal static IEnumerable<ImageSourceOption> Options(AppSettings? state)
    {
        foreach (var (key, name, detail) in Builtins)
            yield return new(key, name, detail, state?.DisabledSources.Contains(key) != true);
        foreach (var source in state?.CustomImageSources ?? [])
            yield return new(source.Id.ToString("N"), source.Name, WebAddress(source.Address)?.Host ?? source.Address,
                source.Enabled, source.Id);
    }

    private const int ImageLimit = 12_000_000, PageLimit = 1_500_000;
    private static readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All });
    private static readonly Regex imageTags = new(@"<img\b[^>]{1,12000}>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex attributes = new("""\s(?<key>[\w:-]+)\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)'|(?<v>[^\s>]+))""",
        RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private sealed record Candidate(Uri Url, string Title);
    private sealed record Payload(Uri Url, string Type, byte[] Bytes);

    internal static Uri? WebAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? uri : null;

    internal static CustomImageSource Make(Guid id, string name, string address, string field, bool enabled,
        IEnumerable<CustomImageSource> existing)
    {
        name = name.Trim(); field = field.Trim();
        if (address.Length > 4096) throw new ArgumentException("图源网址不能超过 4096 个字符。");
        if (name.Length is 0 or > 64) throw new ArgumentException("请输入 1–64 个字的图源名称。");
        var uri = WebAddress(address.Trim()) ?? throw new ArgumentException("请输入完整的 http 或 https 网址。");
        if (field.Length > 160 || field.Length > 0 && field.Split('.').Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("JSON 字段可写为 data.url，层级之间用小数点隔开。");
        if (existing.Any(s => s.Id != id && WebAddress(s.Address) == uri && s.ImageField == field))
            throw new ArgumentException("这个地址和图片字段已经添加过了。");
        return new(id, name, uri.AbsoluteUri, field, enabled);
    }

    private static Uri? Resolve(Uri origin, string? link) =>
        !string.IsNullOrWhiteSpace(link) && Uri.TryCreate(origin, link.Trim(), out var uri) ? WebAddress(uri.AbsoluteUri) : null;

    private static async Task<Payload> ReadAsync(HttpClient client, Uri uri, CancellationToken token)
    {
        for (int redirect = 0; redirect <= 5; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("MoChiTodo/1.6");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                uri = Resolve(uri, response.Headers.Location?.OriginalString) ?? throw new InvalidDataException("重定向地址无效。");
                continue;
            }
            response.EnsureSuccessStatusCode();
            string type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            int limit = type.StartsWith("text/") || type.Contains("json") ? PageLimit : ImageLimit;
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("图源返回的数据过大。");
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output = new MemoryStream();
            byte[] buffer = new byte[32768];
            int count;
            while ((count = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > limit) throw new InvalidDataException("图源返回的数据过大。");
                output.Write(buffer, 0, count);
            }
            return new(uri, type, output.ToArray());
        }
        throw new InvalidDataException("图源重定向次数过多。");
    }

    private static List<Candidate> Candidates(Payload payload, string text, string field, bool html)
    {
        var found = new List<Candidate>();
        void Add(string? link, string name)
        {
            if (found.Count < 1000 && Resolve(payload.Url, link) is {} uri) found.Add(new(uri,name));
        }
        if (html)
        {
            foreach (Match tag in imageTags.Matches(text))
            {
                var attrs = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in attributes.Matches(tag.Value))
                    attrs[m.Groups["key"].Value] = WebUtility.HtmlDecode(m.Groups["v"].Value);
                Add(attrs.GetValueOrDefault("data-original") ?? attrs.GetValueOrDefault("data-src") ??
                    attrs.GetValueOrDefault("src"), attrs.GetValueOrDefault("alt") ?? "");
                if (found.Count >= 1000) break;
            }
        }
        else
        {
            using var doc = JsonDocument.Parse(text);
            string[] path = field.Length == 0 ? [] : field.Split('.');
            void Walk(JsonElement node, string name, int depth, bool allowString)
            {
                if (found.Count >= 1000) return;
                if (node.ValueKind == JsonValueKind.Array)
                    foreach (var item in node.EnumerateArray()) Walk(item,name,depth,allowString);
                else if (node.ValueKind == JsonValueKind.String && allowString && depth >= path.Length)
                    Add(node.GetString(), name);
                else if (node.ValueKind == JsonValueKind.Object)
                {
                    foreach (var key in new[] { "title","name","caption" })
                        if (node.TryGetProperty(key,out var label) && label.ValueKind == JsonValueKind.String)
                        { name = label.GetString() ?? name; break; }
                    if (depth < path.Length)
                    {
                        if (node.TryGetProperty(path[depth],out var child)) Walk(child,name,depth+1,true);
                        return;
                    }
                    foreach (var prop in node.EnumerateObject())
                    {
                        bool imageKey = prop.Name.ToLowerInvariant() is "url" or "src" or "img" or "image" or "images" or
                            "pic" or "imgurl" or "img_url" or "image_url" or "imageurl" or "file_url" or "original" or "data";
                        if (imageKey || prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                            Walk(prop.Value,name,depth,imageKey);
                    }
                }
            }
            Walk(doc.RootElement,"",0,true);
        }
        return found.DistinctBy(c=>c.Url).OrderBy(_=>Random.Shared.Next()).Take(10).ToList();
    }

    private static AnimeCache? Decode(Payload payload, string title, CustomImageSource source, Uri page, bool gallery)
    {
        try
        {
            using var stream = new MemoryStream(payload.Bytes);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand).Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > 32_000_000 || gallery && (frame.PixelWidth < 300 || frame.PixelHeight < 120)) return null;
            string caption = Regex.Replace(title.Trim(), @"\s+", " ");
            if (caption.Length > 90) caption = caption[..90];
            if (caption.Length == 0) caption = source.Name;
            string fingerprint = Convert.ToHexString(SHA256.HashData(payload.Bytes));
            return new AnimeCache { Title = $"{caption} · {fingerprint[..16]}", CustomCaption = caption,
                SourcePage = page.GetLeftPart(UriPartial.Path), ImageData = payload.Bytes,
                CustomFeed = new ImageFeedCredit(source.Id, source.Name) };
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or FormatException) { return null; }
    }

    internal static async IAsyncEnumerable<AnimeCache> ReadImages(CustomImageSource source,
        [EnumeratorCancellation] CancellationToken cancellation = default, HttpClient? client = null)
    {
        var uri = WebAddress(source.Address) ?? throw new InvalidDataException("图源网址无效。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(14));
        var token = deadline.Token;
        var first = await ReadAsync(client ?? http, uri, token).ConfigureAwait(false);
        string text = first.Bytes.Length <= PageLimit && !first.Type.StartsWith("image/") ?
            Encoding.UTF8.GetString(first.Bytes).TrimStart('\uFEFF',' ','\r','\n','\t') : "";
        bool html = first.Type.Contains("html") || text.StartsWith('<');
        bool json = first.Type.Contains("json") || text.StartsWith('{') || text.StartsWith('[') || text.StartsWith('"');
        if (!html && !json)
        {
            if (WebAddress(text.Trim()) is {} imageUri)
                first = await ReadAsync(client ?? http,imageUri,token).ConfigureAwait(false);
            var image = await Task.Run(() => Decode(first,"",source,first.Url,false),token).ConfigureAwait(false);
            if (image != null) yield return image;
            yield break;
        }
        var options = await Task.Run(() => Candidates(first,text,source.ImageField,html),token).ConfigureAwait(false);
        foreach (var option in options)
        {
            AnimeCache? image;
            try
            {
                var file = await ReadAsync(client ?? http, option.Url,token).ConfigureAwait(false);
                image = await Task.Run(() => Decode(file,option.Title,source,first.Url,html),token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException) { continue; }
            if (image != null) yield return image;
        }
    }
}
