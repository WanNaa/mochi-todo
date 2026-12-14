using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace MoChiTodo;

public sealed partial class MediaHistoryStore
{
    internal const string ViewedImagesFileName = "viewed-images.json";
    private HashSet<string>? viewedImages;
    private bool viewedImagesAvailable = true;
    private bool viewedImagesDirty;

    private HashSet<string> ViewedImages => viewedImages ??= ReadViewedImages();

    internal bool HasViewedImage(HistoryImage item) => ViewedImages.Contains(ViewedImageKey(item));

    internal void MarkImagesViewed(IEnumerable<string> keys)
    {
        var images = ViewedImages;
        foreach (var key in keys) viewedImagesDirty |= images.Add(key);
        if (!viewedImagesDirty || !viewedImagesAvailable) return;

        var path = Path.Combine(root, ViewedImagesFileName);
        var draft = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(draft, JsonSerializer.Serialize(images));
            File.Move(draft, path, overwrite: true);
            viewedImagesDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
        finally { MediaPreferencesFile.Discard(draft); }
    }

    private HashSet<string> ReadViewedImages()
    {
        try
        {
            var path = Path.Combine(root, ViewedImagesFileName);
            if (!File.Exists(path)) return [];
            return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(path))
                ?? throw new JsonException("图片审阅记录为空");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine(ex);
            viewedImagesAvailable = false;
            return [];
        }
    }

    internal static string ViewedImageKey(HistoryImage item)
    {
        if (item.Origin == "local" && item.Id != Guid.Empty) return "local:" + item.Id.ToString("N");
        if (item.MediaId != 0) return "media:" + item.MediaId.ToString(CultureInfo.InvariantCulture);
        return "title:" + item.Title.ToUpperInvariant();
    }
}
