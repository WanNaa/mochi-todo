using System;
using System.Collections.Generic;
using System.Linq;

namespace MoChiTodo;

internal sealed record OnlineImageGroup(string Key, string Name, List<HistoryImage> Images)
{
    internal static List<OnlineImageGroup> Build(IEnumerable<HistoryImage> history, IReadOnlyList<CustomImageSource> custom,
        IEnumerable<ArtistImagePlaylist>? artists = null)
    {
        var all = new OnlineImageGroup("", "在线更新", []);
        var groups = new List<OnlineImageGroup> { all };
        var byKey = new Dictionary<string, OnlineImageGroup>();
        OnlineImageGroup Group(string key, string name)
        {
            if (byKey.TryGetValue(key, out var existing)) return existing;
            var group = new OnlineImageGroup(key, name, []);
            groups.Add(group);
            byKey.Add(key, group);
            return group;
        }

        foreach (var source in CustomImageFeed.Builtins) Group(source.Key, source.Name);
        foreach (var source in custom) Group(source.Id.ToString("N"), source.Name);
        var byArtist = (artists ?? ArtistImagePlaylist.Builtins).ToDictionary(artist => artist.Key);
        foreach (var item in history.Where(i => i.Origin == ImagePlaylistStore.Online || i.ShownInOnline))
        {
            all.Images.Add(item);
            var source = byArtist.TryGetValue(item.ArtistKey ?? item.Origin, out var artist)
                ? (Key: artist.Key, Name: artist.Name)
                : Identify(item.MediaId, item.Title, item.SourcePage, item.CustomFeed, custom);
            Group(source.Key, source.Name).Images.Add(item);
        }
        return groups;
    }

    internal static (string Key, string Name) Identify(int mediaId, string title, string sourcePage,
        ImageFeedCredit? feed, IReadOnlyList<CustomImageSource> custom)
    {
        if (feed is { } && feed.Id != Guid.Empty)
            return (feed.Id.ToString("N"), custom.FirstOrDefault(s => s.Id == feed.Id)?.Name ?? feed.Name);

        var page = CustomImageFeed.WebAddress(sourcePage);
        string? host = page?.IdnHost;
        if (host?.StartsWith("www.", StringComparison.Ordinal) == true) host = host[4..];
        string? builtin = host switch
        {
            "anilist.co" => "AniList",
            "animehistory.org" => "AnimeHistory",
            "animationscreencaps.com" => "AnimationScreencaps",
            "animescreens4k.fr" => "AnimeScreens4K",
            "pixiv.net" => PixivImageSource.Key,
            null when mediaId > 0 => "AniList",
            _ => null
        };
        // Legacy custom images included a content hash in their identity, even on a built-in host.
        int suffix = title.LastIndexOf(" · ", StringComparison.Ordinal);
        bool customIdentity = suffix >= 0 && title.Length - suffix == 19 &&
            title.AsSpan(suffix + 3).IndexOfAnyExcept("0123456789ABCDEF") < 0;
        if (builtin != null && !customIdentity)
            return (builtin, CustomImageFeed.Builtins.First(s => s.Key == builtin).Name);

        // Redirects and feeds sharing one endpoint cannot always be attributed retrospectively.
        var matches = page == null ? [] : custom.Where(s => CustomImageFeed.WebAddress(s.Address)
            ?.GetLeftPart(UriPartial.Path) == page.GetLeftPart(UriPartial.Path)).Take(2).ToArray();
        if (matches.Length == 1) return (matches[0].Id.ToString("N"), matches[0].Name);
        return host != null ? ("host:" + host, host) : ("unknown", "未标明来源");
    }
}
