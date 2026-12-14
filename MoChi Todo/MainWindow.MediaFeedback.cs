using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace MoChiTodo;

public partial class MainWindow
{
    private sealed record PendingBlock(int MediaId, string Title)
    {
        internal bool Matches(int mediaId, string title) => SameAnime(MediaId, Title, mediaId, title);
    }

    private sealed record FavoriteEdit(AnimeFavorite Image, bool Favorite)
    {
        internal bool Matches(int mediaId, string title) => SameAnime(Image.MediaId, Image.Title, mediaId, title);

        internal void Apply(MediaPreferences preferences)
        {
            preferences.FavoriteAnime.RemoveAll(item => Matches(item.MediaId, item.Title));
            if (Favorite) preferences.FavoriteAnime.Insert(0, Image);
        }
    }

    private PendingBlock? pendingImageBlock;
    private List<FavoriteEdit>? pendingFavorites;
    private bool closeAfterImageFeedback;
    private bool feedbackLibraryPending, feedbackFoldersPending;
    internal string ViewerListKey => imagePlaylists?.State.ActiveKey ?? "local";
    internal bool ImageFeedbackSaving => pendingImageBlock is not null || pendingFavorites is not null;
    internal bool CanToggleImageFavorite => mediaPreferencesAvailable && pendingImageBlock is null &&
        !closeAfterImageFeedback && CanSaveImageFeedback();
    internal event Action? ImageFeedbackChanged;

    internal bool ShownImageFavorite(int mediaId, string title) =>
        pendingFavorites?.FindLast(edit => edit.Matches(mediaId, title))?.Favorite ?? IsFavoriteAnime(mediaId, title);

    internal bool PendingImageBlock(int mediaId, string title) =>
        pendingImageBlock?.Matches(mediaId, title) == true;

    internal bool HasViewedImage(HistoryImage item) => mediaHistory?.HasViewedImage(item) == true;

    internal void MarkImagesViewed(IEnumerable<string> keys) { mediaHistory?.MarkImagesViewed(keys); UpdateCatalog(); }

    internal IEnumerable<ViewerImage> ViewerLibraryImages()
    {
        if (mediaHistory is { } history)
            foreach (var item in history.PlaylistImages().Reverse())
                if (history.HasImageFile(item)) yield return new ViewerImage(item, () => history.ReadImage(item));

        foreach (var favorite in mediaPreferences.FavoriteAnime.Where(item => item.ImageData is { Length: > 0 }))
        {
            var item = new HistoryImage
            {
                MediaId = favorite.MediaId, Title = favorite.Title, SourcePage = favorite.SourcePage
            };
            yield return new ViewerImage(item, () => favorite.ImageData);
        }
    }

    internal IEnumerable<ArtistImagePlaylist> ViewerArtistFolders =>
        mediaHistory is not null && imagePlaylists is { } playlists ? playlists.Artists : [];

    internal IEnumerable<ViewerImage> ViewerArtistImages(string key) => mediaHistory is { } history
        ? history.ArtistImages(key).Select(item => new ViewerImage(item, () => history.ReadImage(item))) : [];

    internal ArtistImagePlaylist AddViewerArtistFolder(string name) =>
        imagePlaylists is { } playlists && mediaHistory is { } history
            ? playlists.AddArtist(name, history) : throw new InvalidOperationException("暂时无法读取图片文件夹。");

    internal bool DeleteViewerArtistFolder(Window owner, string key)
    {
        if (imagePlaylists is not { } playlists || mediaHistory is not { } history) return false;
        string before = playlists.State.ActiveKey;
        bool autoBefore = playlists.State.AutoAdvance;
        int intervalBefore = playlists.ActiveIntervalMinutes;
        if (!playlists.DeleteArtist(key, history)) return false;
        if (appSettings?.State.EnabledArtistSources.Contains(key) == true)
            ChangeImageSourceSettings(owner, state => state.EnabledArtistSources.RemoveAll(source => source == key));
        if (before != playlists.State.ActiveKey)
            _ = ReconcilePlaylistChangesAsync(before, autoBefore, intervalBefore);
        return true;
    }

    internal List<ViewerImage> ViewerFeedbackPages(IEnumerable<ViewerImage> available, bool liked)
    {
        // Both local reaction lists prepend new entries. Favorites also record a timestamp.
        var marks = liked
            ? mediaPreferences.FavoriteAnime.AsEnumerable().Reverse().OrderBy(mark => mark.SavedAt)
                .Select(mark => (mark.MediaId, mark.Title))
            : mediaPreferences.BlockedAnime.AsEnumerable().Reverse().Select(mark => (mark.MediaId, mark.Title));
        var images = available.ToArray();
        return marks.SelectMany(mark => images.Where(image =>
                SameAnime(image.Item.MediaId, image.Item.Title, mark.MediaId, mark.Title)))
            .Distinct().ToList();
    }

    private bool CanSaveImageFeedback() => !exitRequested && !importing && !previewingImport;

    internal Task ToggleImageFavoriteAsync(int mediaId, string title, byte[] bytes, string sourcePage)
    {
        if (!CanToggleImageFavorite) return Task.CompletedTask;
        bool favorite = !ShownImageFavorite(mediaId, title);
        bool startSaving = pendingFavorites is null;
        var edits = pendingFavorites ??= [];
        edits.RemoveAll(edit => edit.Matches(mediaId, title));
        edits.Add(new FavoriteEdit(new AnimeFavorite
        {
            MediaId = mediaId, Title = title, ImageData = bytes, SourcePage = sourcePage, SavedAt = DateTimeOffset.Now
        }, favorite));
        RefreshImageFeedback();
        return startSaving ? SaveFavoritesAsync(edits) : Task.CompletedTask;
    }

    private async Task SaveFavoritesAsync(List<FavoriteEdit> edits)
    {
        bool saved = false;
        try
        {
            while (edits.Count > 0)
            {
                // Render the new state and collect nearby clicks before taking the next snapshot.
                await Dispatcher.Yield(DispatcherPriority.Background);
                var batch = edits.ToArray();
                var next = await MediaPreferencesFile.SaveAsync(mediaPreferencesPath, () => mediaPreferences,
                    preferences =>
                    {
                        foreach (var edit in batch) edit.Apply(preferences);
                    }, CanSaveImageFeedback);
                if (next is null) break;

                // A later click on any of these images may have replaced its pending edit.
                foreach (var edit in batch) edits.Remove(edit);
                ReplaceMediaPreferences(next);
                saved = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            edits.Clear();
            RefreshImageFeedback();
            ShowMediaSaveError(ex);
        }
        finally
        {
            pendingFavorites = null;
            if (saved) PublishMediaPreferencesChanged(deferLibrary: true);
            FinishImageFeedback();
        }
    }

    private async Task<bool> SaveImageBlockAsync(PendingBlock feedback,
        Action<MediaPreferences> change, Action? onSaved = null)
    {
        if (!mediaPreferencesAvailable || ImageFeedbackSaving || !CanSaveImageFeedback()) return false;
        pendingImageBlock = feedback;
        try
        {
            RefreshImageFeedback();
            var next = await MediaPreferencesFile.SaveAsync(mediaPreferencesPath, () => mediaPreferences, change,
                CanSaveImageFeedback);
            if (next is null) return false;
            ApplySavedMediaPreferences(next, onSaved, deferLibrary: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            pendingImageBlock = null;
            RefreshImageFeedback();
            ShowMediaSaveError(ex);
            return false;
        }
        finally
        {
            pendingImageBlock = null;
            FinishImageFeedback();
        }
    }

    private void FinishImageFeedback()
    {
        RefreshImageFeedback();
        if (!closeAfterImageFeedback) return;
        closeAfterImageFeedback = false;
        _ = Dispatcher.BeginInvoke(ExitFromTray);
    }

    private void RefreshImageFeedback()
    {
        UpdateFeedbackButtons();
        ImageFeedbackChanged?.Invoke();
    }

    private void ApplySavedMediaPreferences(MediaPreferences next, Action? onSaved, bool deferLibrary)
    {
        ReplaceMediaPreferences(next);
        onSaved?.Invoke();
        PublishMediaPreferencesChanged(deferLibrary);
    }

    private void ReplaceMediaPreferences(MediaPreferences next)
    {
        feedbackFoldersPending |= !mediaPreferences.FavoriteAnime.SequenceEqual(next.FavoriteAnime);
        if (mediaPreferences.FavoriteAnime.Count>0 && appSettings!=null)
        {
            var removed=mediaPreferences.FavoriteAnime.Except(next.FavoriteAnime).Select(i=>i.Asset).OfType<string>().ToArray();
            if(removed.Length>0)RetireAssets(removed);
        }
        mediaPreferences = next;
        UpdateCatalog();
    }

    private void PublishMediaPreferencesChanged(bool deferLibrary)
    {
        if (deferLibrary)
        {
            if (!feedbackLibraryPending)
                Dispatcher.BeginInvoke(FlushFeedbackLibrary, DispatcherPriority.Background);
            feedbackLibraryPending = true;
        }
        else
        {
            feedbackLibraryPending = true;
            FlushFeedbackLibrary();
        }
        UpdateMediaButtons();
        MediaPreferencesChanged?.Invoke();
    }

    private void FlushFeedbackLibrary()
    {
        if (!feedbackLibraryPending || importing || exitRequested) return;
        feedbackLibraryPending = false;
        CaptureLibrary();
        if (!feedbackFoldersPending) return;
        feedbackFoldersPending = false;
        mediaHistory?.ReconcileImageFolders(mediaPreferences.FavoriteAnime.ToArray());
    }

    private static void ShowMediaSaveError(Exception error) =>
        MessageBox.Show($"收藏与屏蔽数据保存失败：{error.Message}", "MoChi Todo",
            MessageBoxButton.OK, MessageBoxImage.Error);
}

internal static class MediaPreferencesFile
{
    internal static MediaPreferences Copy(MediaPreferences source) => new()
    {
        FavoriteAnime = [.. source.FavoriteAnime],
        FavoriteQuotes = [.. source.FavoriteQuotes],
        BlockedAnime = [.. source.BlockedAnime],
        BlockedQuotes = [.. source.BlockedQuotes]
    };

    // The caller owns preferences and invokes this from the dispatcher. Drafts are
    // written off-thread, then rebased if another save completed on the dispatcher.
    internal static async Task<MediaPreferences?> SaveAsync(string path, Func<MediaPreferences> read,
        Action<MediaPreferences> change, Func<bool> canPublish)
    {
        while (canPublish())
        {
            var previous = read();
            var next = Copy(previous);
            change(next);
            string draft = await Task.Run(() => Stage(path, next));
            try
            {
                if (!canPublish()) return null;
                if (!ReferenceEquals(read(), previous)) continue;
                File.Move(draft, path, overwrite: true);
                return next;
            }
            finally { Discard(draft); }
        }
        return null;
    }

    internal static string Stage(string path, MediaPreferences value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string draft = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using var stream = new FileStream(draft, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (Path.GetFileName(path) == "media-preferences.json")
                PictureCatalog.Write(stream, Path.GetDirectoryName(path)!, value);
            else JsonSerializer.Serialize(stream, value);
            return draft;
        }
        catch
        {
            Discard(draft);
            throw;
        }
    }

    internal static void Discard(string draft)
    {
        try { File.Delete(draft); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }
}
