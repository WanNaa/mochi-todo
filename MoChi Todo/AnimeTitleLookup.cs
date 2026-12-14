using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace MoChiTodo;

public static class AnimeTitleLookup
{
    private static readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<string?> FindChineseTitleAsync(int mediaId, string original)
    {
        if (mediaId <= 0 && string.IsNullOrWhiteSpace(original)) return null;
        string? native;
        string? synonym;
        try
        {
            const string byId = "query ($id: Int) { Media(id: $id, type: ANIME) { title { native } synonyms } }";
            const string byName = "query ($search: String!) { Media(search: $search, type: ANIME, isAdult: false) { title { english romaji native } synonyms } }";
            string body = mediaId > 0
                ? JsonSerializer.Serialize(new { query = byId, variables = new { id = mediaId } })
                : JsonSerializer.Serialize(new { query = byName, variables = new { search = original } });
            using var response = await client.PostAsync("https://graphql.anilist.co",
                new StringContent(body, Encoding.UTF8, "application/json"));
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var media = document.RootElement.GetProperty("data").GetProperty("Media");
            var titles = media.GetProperty("title");
            native = GetText(titles, "native");
            var aliases = media.GetProperty("synonyms").EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!)
                .ToArray();
            if (mediaId <= 0)
            {
                string expected = Normalize(original);
                var names = new[] { native, GetText(titles, "english"), GetText(titles, "romaji") };
                if (expected.Length == 0 || !names.Concat(aliases)
                        .Any(name => name is not null && Normalize(name) == expected))
                    return null;
            }
            synonym = aliases.Where(IsChineseTitle)
                .OrderBy(title => title.Length)
                .FirstOrDefault();
        }
        catch { return null; }

        if (!string.IsNullOrWhiteSpace(native))
        {
            try
            {
                string body = JsonSerializer.Serialize(new
                {
                    keyword = native,
                    filter = new { type = new[] { 2 } }
                });
                using var request = new HttpRequestMessage(HttpMethod.Post,
                    "https://api.bgm.tv/v0/search/subjects?limit=5");
                request.Headers.UserAgent.ParseAdd("MoChiTodo/1.0 (Windows)");
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request);
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                string expected = Normalize(native);
                foreach (var item in document.RootElement.GetProperty("data").EnumerateArray())
                {
                    string? japanese = GetText(item, "name");
                    string? chinese = GetText(item, "name_cn");
                    if (japanese is not null && Normalize(japanese) == expected &&
                        chinese is not null && IsChineseTitle(chinese))
                        return chinese.Trim();
                }
            }
            catch { /* A verified AniList alias can still be used below. */ }
        }
        return synonym?.Trim();
    }

    private static string? GetText(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static string Normalize(string title) => new string(title
        .Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static bool IsChineseTitle(string title) =>
        title.Length is > 0 and <= 60 &&
        title.Any(ch => ch is >= '\u3400' and <= '\u9FFF') &&
        !title.Any(ch => ch is >= '\u3040' and <= '\u30FF' or >= '\uAC00' and <= '\uD7AF');
}
