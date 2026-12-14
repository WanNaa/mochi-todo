using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MoChiTodo;

internal sealed partial class PlaylistImageViewer
{
    internal static Uri? ImageSourceUri(HistoryImage item)
    {
        if (Uri.TryCreate(item.SourcePage, UriKind.Absolute, out var source) && source.Scheme is "https" or "http")
            return source;
        return item.MediaId > 0 ? new Uri($"https://anilist.co/anime/{item.MediaId}") : null;
    }

    private void Image_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (currentImage is not { } entry || displayedBytes is not { Length: > 0 } || zoomBitmap is null)
        {
            e.Handled = true;
            return;
        }
        CancelDelayedPageClick();
        var sourceVisibility = ImageSourceUri(entry.Item) is null ? Visibility.Collapsed : Visibility.Visible;
        openImageSource.Visibility = copyImageSource.Visibility = imageSourceSeparator.Visibility = sourceVisibility;
        var artist = main?.PictureArtist(entry.Item);
        artistAction.Visibility = string.IsNullOrWhiteSpace(artist) ? Visibility.Collapsed : Visibility.Visible;
        artistAction.Header = (main?.Studio.Followed.Contains(artist!) == true ? "取消关注 " : "关注 ") + artist;
        main?.CustomizeMenu(image.ContextMenu!);
        menuZoomFit.IsEnabled = zoomFit.IsEnabled;
        menuZoomActual.IsEnabled = zoomTools.IsEnabled;
    }

    internal static SaveFileDialog CreateImageSaveDialog(HistoryImage item, byte[] bytes)
    {
        var extension = MediaHistoryStore.DetectExtension(bytes);
        return new SaveFileDialog
        {
            Title = "图片另存为",
            FileName = MediaHistoryStore.SafeFileName(item.DisplayTitle) + extension,
            DefaultExt = extension,
            Filter = $"原格式 (*{extension})|*{extension}|所有文件|*.*",
            OverwritePrompt = true
        };
    }

    private async void SaveImage_Click(object sender, RoutedEventArgs e)
    {
        if (currentImage is not { } entry || displayedBytes is not { Length: > 0 } bytes) return;
        var save = CreateImageSaveDialog(entry.Item, bytes);
        if (save.ShowDialog(this) != true) return;
        try { await WriteImageFileAsync(save.FileName, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"保存图片失败：{ex.Message}", Title);
        }
    }

    internal static async Task WriteImageFileAsync(string path, byte[] bytes)
    {
        bool overwrite = File.Exists(path);
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".mochi-image-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
            File.Move(temp, path, overwrite);
        }
        finally { MediaPreferencesFile.Discard(temp); }
    }

    private void CopyImage_Click(object sender, RoutedEventArgs e)
    {
        if (zoomBitmap is { } bitmap) CopyToClipboard(() => Clipboard.SetImage(bitmap));
    }

    private void OpenImageSource_Click(object sender, RoutedEventArgs e)
    {
        if (currentImage is { } entry && ImageSourceUri(entry.Item) is { } source) OpenImageSource(source);
    }

    private void OpenImageSource(Uri source)
    {
        try { Process.Start(new ProcessStartInfo(source.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception) { MessageBox.Show(this, "无法打开图片出处。", Title); }
    }

    private void CopyImageSource_Click(object sender, RoutedEventArgs e)
    {
        if (currentImage is { } entry && ImageSourceUri(entry.Item) is { } source)
            CopyToClipboard(() => Clipboard.SetText(source.AbsoluteUri));
    }

    private void CopyToClipboard(Action copy)
    {
        try { copy(); }
        catch (ExternalException) { MessageBox.Show(this, "剪贴板正在使用，请稍后重试。", Title); }
    }

    private void MenuZoomFit_Click(object sender, RoutedEventArgs e) => ResetImageZoom();

    private void MenuZoomActual_Click(object sender, RoutedEventArgs e) => SetImageZoom(ActualSizeScale, ImageCenterAnchor());
}
