using System;

namespace MoChiTodo;

public sealed record ArtistImagePlaylist(string Key, string Name)
{
    internal const string Group = "high-quality-artists";
    internal const string GroupName = "高质量画师";
    internal const string Wlop = "wlop";

    internal static readonly ArtistImagePlaylist[] Builtins =
        [new(WbossCoverSource.Key, "万老板"), new(Wlop, "WLOP")];

    internal static bool IsCustomKey(string? key) => key is not null &&
        key.StartsWith("artist-", StringComparison.Ordinal) && Guid.TryParseExact(key.AsSpan(7), "N", out _);

    internal static string? Folder(string? key) => key switch
    {
        WbossCoverSource.Key => "万老板",
        Wlop => "WLOP",
        _ => IsCustomKey(key) ? key : null
    };
}
