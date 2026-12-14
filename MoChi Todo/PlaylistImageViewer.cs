using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MoChiTodo;

internal sealed record ViewerImage(HistoryImage Item, Func<byte[]> Read);
internal sealed record ViewerImageRefresh(ViewerImage? Image, string? Error);
internal enum ViewerImageSet { Playlist, All, Unreviewed, Reviewed, Liked, Disliked, Artist }

internal sealed partial class PlaylistImageViewer : Window
{
    private readonly List<ViewerImage> playlistImages;
    private readonly Dictionary<string, bool> reviewStatesBeforeViewing = [];
    private ViewerImage[]? libraryImages;
    private List<ViewerImage> pages;
    private ViewerImageSet imageSet;
    private string? artistFolderKey;
    private ViewerImage? currentImage;
    private ViewerImage? jumpOrigin;
    private readonly MainWindow? main;
    private readonly object refreshGlyph;
    private byte[]? displayedBytes;
    private bool preferencesChanged;
    private int currentIndex = -1;
    private bool loading;
    private bool refreshing;
    private bool closed;
    private bool blockedImageHidden;
    private ViewerImage? lastDislikedImage;
    private Point? dragPosition;
    private (Point Position, int Page, bool Favorite)? viewportPress;
    private (int Page, int Direction)? delayedPageClick;
    private readonly DispatcherTimer singleClickTimer = new(DispatcherPriority.Background);
    private BitmapSource? zoomBitmap;
    private BitmapSource? sharpenedCover;

    internal static void Attach(FrameworkElement target, Window owner, IReadOnlyList<HistoryImage> items,
        int index, Func<int, byte[]> readImage, MainWindow? main, Action? refreshChoices, bool newestFirst = false,
        string? onlineSource = null)
    {
        void Open()
        {
            Func<bool, Task<ViewerImageRefresh>>? refresh = onlineSource is not null &&
                main?.CanRefreshOnlinePreview(onlineSource) == true
                ? afterDislike => main.RefreshPreviewImageAsync(onlineSource, afterDislike) : null;
            bool changed;
            if (newestFirst)
            {
                int last = items.Count - 1;
                changed = ShowImages(owner, items.Reverse().ToArray(), last - index, i => readImage(last - i), main, refresh);
            }
            else changed = ShowImages(owner, items, index, readImage, main);
            if (changed) refreshChoices?.Invoke();
        }
        Attach(target, items[index].DisplayTitle, Open);
    }

    internal static void Attach(FrameworkElement target, string title, Action open)
    {
        target.Cursor = Cursors.Hand;
        target.Focusable = true;
        AutomationProperties.SetName(target, title);
        AutomationProperties.SetHelpText(target, "双击或按回车查看大图");
        target.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            e.Handled = true;
            open();
        };
        target.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.IsRepeat) return;
            e.Handled = true;
            open();
        };
    }

    internal static bool ShowImages(Window owner, IReadOnlyList<HistoryImage> items, int index,
        Func<int, byte[]> readImage, MainWindow? main, Func<bool, Task<ViewerImageRefresh>>? refresh = null)
    {
        if (index < 0 || index >= items.Count) return false;
        var viewer = new PlaylistImageViewer(owner, items, index, readImage, main, refresh);
        viewer.ShowWithTaskbar(owner);
        return viewer.preferencesChanged;
    }

    private void ShowWithTaskbar(Window owner)
    {
        var owners = new List<Window>();
        for (Window? window = owner; window != null; window = window.Owner)
            owners.Add(window);
        owners.Reverse();

        // Let the taskbar target the viewer while the modal dialog disables its owners.
        var taskbarOwners = owners.Where(window => window.ShowInTaskbar).ToArray();
        var hiddenOwners = new List<Window>();
        void RestoreOwners()
        {
            foreach (var window in hiddenOwners) SetNativeVisibility(window, true);
            hiddenOwners.Clear();
        }
        void UpdateOwners(object? sender, EventArgs e)
        {
            if (WindowState != WindowState.Minimized)
            {
                RestoreOwners();
                return;
            }
            foreach (var window in owners)
            {
                if (IsWindowVisible(new WindowInteropHelper(window).Handle))
                {
                    hiddenOwners.Add(window);
                    SetNativeVisibility(window, false);
                }
            }
        }

        StateChanged += UpdateOwners;
        try
        {
            foreach (var window in taskbarOwners) window.ShowInTaskbar = false;
            ShowDialog();
        }
        finally
        {
            StateChanged -= UpdateOwners;
            RestoreOwners();
            foreach (var window in taskbarOwners)
                if (new WindowInteropHelper(window).Handle != IntPtr.Zero) window.ShowInTaskbar = true;
        }
    }

    private static void SetNativeVisibility(Window window, bool visible)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        const uint keepPositionSizeOrderAndActivation = 0x0017; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE
        const uint showWindow = 0x0040, hideWindow = 0x0080;
        // Window.Hide() would end the modal loop of a parent dialog.
        SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, keepPositionSizeOrderAndActivation | (visible ? showWindow : hideWindow));
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    private PlaylistImageViewer(Window owner, IReadOnlyList<HistoryImage> items, int index,
        Func<int, byte[]> readImage, MainWindow? main, Func<bool, Task<ViewerImageRefresh>>? refresh)
    {
        playlistImages = items.Select((item, i) => new ViewerImage(item, () => readImage(i))).ToList();
        pages = [.. playlistImages];
        this.main = main;
        InitializeComponent();
        singleClickTimer.Tick += (_, _) => CompleteDelayedPageClick();
        refreshGlyph = refreshButton.Content;
        Owner = owner;
        Width = Math.Min(960, SystemParameters.WorkArea.Width);
        Height = Math.Min(640, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(440, Width);
        MinHeight = Math.Min(400, Height);
        zoomIn.Click += (_, _) => ZoomImage(120, ImageCenterAnchor());
        zoomOut.Click += (_, _) => ZoomImage(-120, ImageCenterAnchor());
        zoomFit.Click += (_, _) => ResetImageZoom();
        zoomActual.Click += (_, _) => SetImageZoom(ActualSizeScale, ImageCenterAnchor());
        firstPage.Click += (_, _) => JumpToImage(0);
        lastPage.Click += (_, _) => JumpToImage(pages.Count - 1);
        previous.Click += (_, _) => ShowImage(currentIndex - 1);
        next.Click += (_, _) => ShowImage(currentIndex + 1);
        for (int i = 0; i < 5; i++)
        {
            var button = new Button { Style = (Style)FindResource("PagerNumberButton") };
            button.Click += (_, _) => ShowImage((int)button.Tag);
            numbers.Children.Add(button);
        }
        confirm.Click += (_, _) => JumpToPage();
        returnFromJump.Click += (_, _) => ReturnToJumpOrigin();
        pageInput.GotKeyboardFocus += (_, _) => pageInput.SelectAll();
        pageInput.TextChanged += (_, _) => validation.Visibility = Visibility.Collapsed;
        if (refresh != null)
        {
            refreshButton.Visibility = Visibility.Visible;
            refreshButton.Click += async (_, _) => await RefreshImageAsync(refresh);
        }
        if (main is not null)
        {
            imageSetPanel.Visibility = main.ImageFeedbackAvailable ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (button, set) in new[]
            {
                (playlistSet, ViewerImageSet.Playlist), (allSet, ViewerImageSet.All),
                (unreviewedSet, ViewerImageSet.Unreviewed), (reviewedSet, ViewerImageSet.Reviewed),
                (likedSet, ViewerImageSet.Liked), (dislikedSet, ViewerImageSet.Disliked)
            })
                button.Checked += (_, _) => SelectImageSet(set);
            journey.Visibility = Visibility.Visible;
            journey.Click += (_,_) => OpenJourney();
            RenderArtistFolders();
            addArtistFolder.Click += (_, _) => CreateArtistFolder();
            if (main.ImageSourceSettings != null)
            {
                RenderSourceChoices();
                addSource.Click += (_, _) => EditSource(null);
                sourceConfig.Visibility = Visibility.Visible;
            }
            main.MediaPreferencesChanged += OnPreferencesChanged;
            main.ImageFeedbackChanged += UpdateFeedback;
            Closed += (_, _) =>
            {
                main.MediaPreferencesChanged -= OnPreferencesChanged;
                main.ImageFeedbackChanged -= UpdateFeedback;
            };
            like.Click += async (_, _) =>
            {
                if (displayedBytes is null || currentImage?.Item is not { } item) return;
                await main.ToggleImageFavoriteAsync(item.MediaId, item.Title, displayedBytes, item.SourcePage);
            };
            dislike.Click += async (_, _) => await DislikeImageAsync(refresh);
            undoDislike.Click += async (_, _) => await UndoViewerDislikeAsync();
        }
        Loaded += (_, _) => ShowImage(index);
        StateChanged += (_, _) => RecordDisplayedImage();
        Closed += (_, _) =>
        {
            closed = true;
            CancelDelayedPageClick();
            image.BeginAnimation(Image.SourceProperty, null);
            if (reviewStatesBeforeViewing.Count > 0) main?.MarkImagesViewed(reviewStatesBeforeViewing.Keys);
            SaveJourney();
        };
        imageViewport.SizeChanged += (_, _) => ApplyImageZoom(imageZoom.Matrix);
        image.SizeChanged += (_, _) => ApplyImageZoom(imageZoom.Matrix);
        DpiChanged += (_, _) => UpdateZoomTools();
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            bool hasFolders = artistFolderPanel.Visibility == Visibility.Visible;
            bool beside = e.NewSize.Width >= (hasFolders ? 936 : 740);
            jumpLabel.Visibility = jumpUnit.Visibility = e.NewSize.Width < 540 ? Visibility.Collapsed : Visibility.Visible;
            viewerControlsColumn.Width = new GridLength(e.NewSize.Width < 540 ? 384 : 488);
            Grid.SetColumn(imageCollections, beside ? 1 : 0);
            Grid.SetRow(imageCollections, beside ? 0 : 2);
            imageCollections.Margin = beside ? new Thickness(18, 8, 0, 0) : new Thickness(0, 8, 0, 0);
            imageSetChoices.Columns = beside || hasFolders ? 2 : 3;
            if (currentIndex >= 0) UpdatePager(currentIndex);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (pageInput.IsKeyboardFocusWithin && e.Key != Key.Escape)
            {
                if (e.Key == Key.Enter)
                {
                    JumpToPage();
                    e.Handled = true;
                }
                return;
            }
            if (HandleStudioKey(e)) { e.Handled = true; return; }
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 &&
                e.Key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus or Key.D0 or Key.NumPad0 or Key.D1 or Key.NumPad1)
            {
                if (zoomTools.IsEnabled)
                {
                    switch (e.Key)
                    {
                        case Key.Add: case Key.OemPlus: ZoomImage(120, ImageCenterAnchor()); break;
                        case Key.Subtract: case Key.OemMinus: ZoomImage(-120, ImageCenterAnchor()); break;
                        case Key.D0: case Key.NumPad0: ResetImageZoom(); break;
                        default: SetImageZoom(ActualSizeScale, ImageCenterAnchor()); break;
                    }
                }
                e.Handled = true;
                return;
            }
            switch (e.Key)
            {
                case Key.Home: JumpToImage(0); break;
                case Key.End: JumpToImage(pages.Count - 1); break;
                case Key.Left: ShowImage(currentIndex - 1); break;
                case Key.Right: ShowImage(currentIndex + 1); break;
                case Key.Escape: Close(); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    private void ImageViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || !zoomTools.IsEnabled) return;

        e.Handled = true;
        ZoomImage(e.Delta, e.GetPosition(image));
    }

    private double ActualSizeScale => zoomBitmap != null && image.ActualWidth > 0
        ? zoomBitmap.PixelWidth / (image.ActualWidth * VisualTreeHelper.GetDpi(image).DpiScaleX) : 1;

    private double MinZoom => Math.Min(0.5, ActualSizeScale);
    private double MaxZoom => Math.Max(5, ActualSizeScale);

    private Point ImageCenterAnchor() => imageViewport.TranslatePoint(
        new Point(imageViewport.ActualWidth / 2, imageViewport.ActualHeight / 2), image);

    private void ZoomImage(int wheelDelta, Point anchor) =>
        SetImageZoom(imageZoom.Matrix.M11 * Math.Pow(1.2, wheelDelta / 120d), anchor);

    private void SetImageZoom(double requested, Point anchor)
    {
        var matrix = imageZoom.Matrix;
        double scale = Math.Clamp(requested, MinZoom, MaxZoom);
        if (scale == matrix.M11) return;

        // Keep the image point under the mouse stationary before applying the viewport bounds.
        double difference = matrix.M11 - scale;
        ApplyImageZoom(new Matrix(scale, 0, 0, scale,
            matrix.OffsetX + anchor.X * difference, matrix.OffsetY + anchor.Y * difference));
    }

    private void ResetImageZoom()
    {
        if (imageViewport.IsMouseCaptured) imageViewport.ReleaseMouseCapture();
        ApplyImageZoom(Matrix.Identity);
    }

    private void ApplyImageZoom(Matrix matrix)
    {
        double KeepInView(double offset, double size, double viewportSize)
        {
            double center = (size - size * matrix.M11) / 2;
            double range = Math.Abs(viewportSize - size * matrix.M11) / 2;
            return Math.Clamp(offset, center - range, center + range);
        }

        if (!matrix.IsIdentity && image.ActualWidth > 0 && image.ActualHeight > 0)
        {
            matrix.OffsetX = KeepInView(matrix.OffsetX, image.ActualWidth, imageViewport.ActualWidth);
            matrix.OffsetY = KeepInView(matrix.OffsetY, image.ActualHeight, imageViewport.ActualHeight);
        }
        imageZoom.Matrix = matrix;
        UpdateZoomTools();
    }

    private bool CanPan => zoomTools.IsEnabled &&
        (image.ActualWidth * imageZoom.Matrix.M11 > imageViewport.ActualWidth + 0.5 ||
         image.ActualHeight * imageZoom.Matrix.M11 > imageViewport.ActualHeight + 0.5);

    private void UpdateZoomTools()
    {
        zoomTools.IsEnabled = zoomBitmap != null && image.ActualWidth > 0 && image.ActualHeight > 0;
        double scale = imageZoom.Matrix.M11;
        double pixelScale = scale / ActualSizeScale;
        zoomPercent.Text = zoomTools.IsEnabled ? pixelScale.ToString("0%", CultureInfo.InvariantCulture) : "—";
        if (sharpenedCover != null && zoomTools.IsEnabled)
            image.Source = pixelScale > 1.001 ? sharpenedCover : zoomBitmap;
        zoomOut.IsEnabled = scale > MinZoom;
        zoomIn.IsEnabled = scale < MaxZoom;
        zoomFit.IsEnabled = !imageZoom.Matrix.IsIdentity;
        image.Cursor = CanPan ? Cursors.Hand : null;
    }

    private void ImageViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (currentIndex < 0) return;
        var position = e.GetPosition(imageViewport);
        bool favorite = e.ClickCount % 2 == 0 && delayedPageClick is { } pending && pending.Page == currentIndex &&
            IsFavoriteClick(new Rect(imageViewport.RenderSize), position, position);
        if (favorite) CancelDelayedPageClick();
        else CompleteDelayedPageClick();
        viewportPress = (position, currentIndex, favorite);
        if (ReferenceEquals(e.OriginalSource, image) && CanPan && imageViewport.CaptureMouse())
            e.Handled = true;
    }

    private void ImageViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (viewportPress is null && dragPosition is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            viewportPress = null;
            if (imageViewport.IsMouseCaptured) imageViewport.ReleaseMouseCapture();
            return;
        }

        var position = e.GetPosition(imageViewport);
        if (viewportPress is { } press && !IsClickTravel(position - press.Position))
        {
            viewportPress = null;
            if (imageViewport.IsMouseCaptured && press.Page == currentIndex)
            {
                dragPosition = press.Position;
                imageViewport.Cursor = Cursors.SizeAll;
            }
        }
        if (dragPosition is not { } previousPosition) return;
        PanImage(position - previousPosition);
        dragPosition = position;
        e.Handled = true;
    }

    private void PanImage(Vector distance)
    {
        var matrix = imageZoom.Matrix;
        if (image.ActualWidth * matrix.M11 > imageViewport.ActualWidth) matrix.OffsetX += distance.X;
        if (image.ActualHeight * matrix.M11 > imageViewport.ActualHeight) matrix.OffsetY += distance.Y;
        ApplyImageZoom(matrix);
    }

    private void ImageViewport_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!imageViewport.IsMouseCaptured) viewportPress = null;
    }

    private async void ImageViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var press = viewportPress;
        viewportPress = null;
        bool dragged = dragPosition is not null;
        if (imageViewport.IsMouseCaptured) imageViewport.ReleaseMouseCapture();
        if (dragged)
        {
            e.Handled = true;
            return;
        }
        if (press is not { } click || click.Page != currentIndex) return;
        var viewport = new Rect(imageViewport.RenderSize);
        var position = e.GetPosition(imageViewport);
        bool favoriteArea = IsFavoriteClick(viewport, click.Position, position);
        if (click.Favorite)
        {
            e.Handled = true;
            if (favoriteArea && main is not null && displayedBytes is { } bytes && zoomBitmap is not null &&
                currentImage?.Item is { } item)
            {
                await main.ToggleImageFavoriteAsync(item.MediaId, item.Title, bytes, item.SourcePage);
            }
            return;
        }
        int direction = ClickPageDirection(viewport, click.Position, position);
        if (favoriteArea && main?.ImageFeedbackAvailable == true && zoomBitmap is not null)
        {
            delayedPageClick = (currentIndex, direction);
            singleClickTimer.Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
            singleClickTimer.Start();
            e.Handled = true;
            return;
        }
        if (direction == 0) return;
        ShowImage(currentIndex + direction);
        e.Handled = true;
    }

    private static bool IsClickTravel(Vector travel) =>
        Math.Abs(travel.X) < SystemParameters.MinimumHorizontalDragDistance &&
        Math.Abs(travel.Y) < SystemParameters.MinimumVerticalDragDistance;

    internal static bool IsFavoriteClick(Rect viewport, Point pressed, Point released) =>
        viewport.Contains(pressed) && viewport.Contains(released) && IsClickTravel(released - pressed) &&
        Math.Max(pressed.Y, released.Y) < viewport.Top + viewport.Height / 4;

    private void CompleteDelayedPageClick()
    {
        var pending = delayedPageClick;
        CancelDelayedPageClick();
        if (!closed && pending is { } click && click.Page == currentIndex && click.Direction != 0)
            ShowImage(click.Page + click.Direction);
    }

    private void CancelDelayedPageClick()
    {
        singleClickTimer.Stop();
        delayedPageClick = null;
    }

    internal static int ClickPageDirection(Rect viewport, Point pressed, Point released)
    {
        if (!viewport.Contains(pressed) || !viewport.Contains(released) || !IsClickTravel(released - pressed)) return 0;
        double middle = viewport.Left + viewport.Width / 2;
        bool left = pressed.X < middle;
        if (left != (released.X < middle)) return 0;
        return left ? -1 : 1;
    }

    private void ImageViewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        viewportPress = null;
        dragPosition = null;
        imageViewport.Cursor = null;
    }

    private void RenderSourceChoices()
    {
        if (main?.ImageSourceSettings is not { } settings) return;
        sourceChoices.Children.Clear();
        var checkStyle = (Style)FindResource("MoChiSourceCheck");
        ImageSourceChoices.AddOptions(settings.State, source =>
        {
            var choice = new CheckBox
            {
                Style = checkStyle,
                Content = new TextBlock { Text = source.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 },
                ToolTip = source.Name, IsChecked = source.Enabled, MinHeight = 27
            };
            AutomationProperties.SetName(choice, source.DisplayName);
            choice.Click += (_, _) => choice.IsChecked = main.SetImageSourceEnabled(this, source, choice.IsChecked == true);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0) };
            row.Children.Add(choice);
            if (source.CustomId is { } id)
            {
                var edit = new Button
                {
                    Content = "编辑", Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(4, 0, 0, 0),
                    Style = (Style)FindResource("MoChiDialogButton")
                };
                edit.SetResourceReference(BackgroundProperty, "Theme_F6F0FB");
                edit.SetResourceReference(ForegroundProperty, "Theme_725D80");
                AutomationProperties.SetName(edit, $"编辑图源 {source.Name}");
                edit.Click += (_, _) => EditSource(id);
                row.Children.Add(edit);
            }
            sourceChoices.Children.Add(row);
        }, screenshots =>
        {
            var group = ImageSourceChoices.ScreenshotGroup(this, screenshots, () => settings.State,
                change => main.ChangeImageSourceSettings(this, change), checkStyle);
            group.Margin = new Thickness(0, 0, 12, 0);
            sourceChoices.Children.Add(group);
        });
        var artists = ImageSourceChoices.ArtistGroup(this, main.ArtistSourceOptions(), () => settings.State,
            change => main.ChangeImageSourceSettings(this, change), checkStyle);
        artists.Margin = new Thickness(0, 0, 12, 0);
        sourceChoices.Children.Add(artists);
    }

    private void EditSource(Guid? id)
    {
        if (main?.ImageSourceSettings is not { } settings) return;
        var source = settings.State.CustomImageSources.FirstOrDefault(s => s.Id == id);
        if (id != null && source == null || !main.EditImageSource(this, source)) return;
        RenderSourceChoices();
    }

    private void RenderArtistFolders(string? selectedKey = null)
    {
        if (main is null) return;
        artistFolderChoices.Children.Clear();
        RadioButton? selected = null;
        var style = (Style)FindResource("ImageSetRadio");
        foreach (var folder in main.ViewerArtistFolders)
        {
            var choice = new RadioButton
            {
                GroupName = "ViewerImageSets", Style = style, ToolTip = folder.Name,
                Content = new TextBlock { Text = folder.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 88 }
            };
            AutomationProperties.SetName(choice, folder.Name);
            choice.Checked += (_, _) => SelectImageSet(ViewerImageSet.Artist, folder.Key);
            if (ArtistImagePlaylist.IsCustomKey(folder.Key))
            {
                var delete = new MenuItem { Header = "删除文件夹…" };
                delete.Click += (_, _) => DeleteArtistFolder(folder);
                choice.ContextMenu = new ContextMenu();
                choice.ContextMenu.Items.Add(delete);
            }
            artistFolderChoices.Children.Add(choice);
            if (folder.Key == selectedKey) selected = choice;
        }
        artistFolderPanel.Visibility = artistFolderChoices.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        imageCollections.Visibility = imageSetPanel.Visibility == Visibility.Visible || artistFolderPanel.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        if (selected is not null)
        {
            selected.IsChecked = true;
            selected.BringIntoView();
        }
    }

    private void CreateArtistFolder()
    {
        if (main is null || NameDialog.Ask(this, "新建文件夹", "", "文件夹名称") is not { } name) return;
        ArtistImagePlaylist folder;
        try { folder = main.AddViewerArtistFolder(name); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "新建文件夹");
            return;
        }
        preferencesChanged = true;
        RenderArtistFolders(folder.Key);
        RenderSourceChoices();
    }

    private void DeleteArtistFolder(ArtistImagePlaylist folder)
    {
        if (main is null || MessageBox.Show(this,
            $"删除「{folder.Name}」文件夹？其中的图片会保留在图片库中。", "删除文件夹",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            if (!main.DeleteViewerArtistFolder(this, folder.Key)) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"删除文件夹失败：{ex.Message}", "删除文件夹");
            return;
        }
        preferencesChanged = true;
        if (artistFolderKey == folder.Key) allSet.IsChecked = true;
        RenderArtistFolders(artistFolderKey);
        RenderSourceChoices();
    }

    private void SelectImageSet(ViewerImageSet set, string? folderKey = null)
    {
        CancelDelayedPageClick();
        jumpOrigin = null;
        imageSet = set;
        artistFolderKey = folderKey;
        RebuildPages(enteringSet: true);
        UpdateRefreshAvailability();
    }

    private void RebuildPages(ViewerImage? preferred = null, bool enteringSet = false)
    {
        bool feedbackSet = imageSet is ViewerImageSet.Liked or ViewerImageSet.Disliked;
        if (imageSet == ViewerImageSet.Artist && main is not null && artistFolderKey is { } key)
        {
            if (enteringSet)
            {
                pages = main.ViewerArtistImages(key).ToList();
                if (currentImage is { } current)
                    preferred = pages.Find(entry => ImageKey(entry) == ImageKey(current));
            }
        }
        else if (imageSet == ViewerImageSet.Playlist || main is null)
            pages = [.. playlistImages];
        else
        {
            libraryImages ??= main.ViewerLibraryImages().ToArray();
            var available = playlistImages.Concat(libraryImages).DistinctBy(ImageKey);
            pages = feedbackSet ? main.ViewerFeedbackPages(available, imageSet == ViewerImageSet.Liked) :
                available.Where(entry => imageSet == ViewerImageSet.All ||
                    WasReviewedBeforeViewing(entry) == (imageSet == ViewerImageSet.Reviewed)).ToList();
        }

        if (pages.Count == 0)
        {
            currentIndex = -1;
            currentImage = null;
            UpdatePager(-1);
            HideBlockedImage(imageSet == ViewerImageSet.Artist ? "这个文件夹暂时没有图片" : "这个分类暂时没有图片");
            return;
        }

        if (enteringSet && !feedbackSet && ResumeIndex() is >=0 and var resume)
        {
            ShowImage(resume);
            return;
        }
        if (enteringSet && feedbackSet)
        {
            ShowImage(pages.Count - 1);
            return;
        }
        int index = pages.IndexOf(preferred ?? currentImage!);
        if (index < 0) index = pages.IndexOf(currentImage!);
        ShowImage(index >= 0 ? index : Math.Clamp(enteringSet ? 0 : currentIndex, 0, pages.Count - 1));
    }

    private static (int MediaId, string Title) ImageKey(ViewerImage entry) =>
        (entry.Item.MediaId, entry.Item.MediaId == 0 ? entry.Item.Title.ToUpperInvariant() : "");

    private bool WasReviewedBeforeViewing(ViewerImage entry)
    {
        return reviewStatesBeforeViewing.TryGetValue(MediaHistoryStore.ViewedImageKey(entry.Item), out bool wasReviewed)
            ? wasReviewed : IsReviewed(entry);
    }

    private bool IsReviewed(ViewerImage entry)
    {
        var item = entry.Item;
        return main?.HasViewedImage(item) == true || main?.IsFavoriteAnime(item.MediaId, item.Title) == true || IsBlocked(entry);
    }

    private bool CanRefreshSet => imageSet is ViewerImageSet.Playlist or ViewerImageSet.All or ViewerImageSet.Unreviewed;

    private void UpdateRefreshAvailability() => refreshButton.IsEnabled = !refreshing && CanRefreshSet;

    private async Task DislikeImageAsync(Func<bool, Task<ViewerImageRefresh>>? refresh)
    {
        if (main is null || displayedBytes is not { } bytes || currentImage is not { } selected) return;
        var item = selected.Item;
        if (!await main.TryBlockImageAsync(item.MediaId, item.Title, bytes)) return;
        if (!closed) lastDislikedImage = selected;
        if (!closed && imageSet == ViewerImageSet.Unreviewed && pages.Count == 0 && refresh is not null)
        {
            await RefreshImageAsync(refresh, selected);
            return;
        }
        if (closed || !ReferenceEquals(currentImage, selected) || !CanRefreshSet)
        {
            await main.RefreshBannerAfterDislikeAsync(item.MediaId, item.Title);
            return;
        }
        if (refresh is not null)
        {
            await RefreshImageAsync(refresh, selected);
            return;
        }

        int next = currentIndex;
        for (int offset = 1; offset < pages.Count; offset++)
        {
            int candidate = (currentIndex + offset) % pages.Count;
            if (IsBlocked(pages[candidate])) continue;
            next = candidate;
            break;
        }
        if (next == currentIndex) HideBlockedImage(MainWindow.NoOtherImages);
        else ShowImage(next);
        await main.RefreshBannerAfterDislikeAsync(item.MediaId, item.Title);
    }

    private bool IsBlocked(ViewerImage? entry, byte[]? bytes = null) => entry is not null &&
        main?.IsBlockedImage(entry.Item.MediaId, entry.Item.Title, bytes) == true;

    private async Task UndoViewerDislikeAsync()
    {
        if (main is null) return;
        var selected = lastDislikedImage;
        bool wasBlocked = IsBlocked(selected);
        await main.UndoImageDislikeAsync();
        if (!closed && wasBlocked && !IsBlocked(selected))
        {
            lastDislikedImage = null;
            refreshNotice.Visibility = Visibility.Collapsed;
            RebuildPages(selected);
        }
    }

    private async Task RefreshImageAsync(Func<bool, Task<ViewerImageRefresh>> refresh, ViewerImage? disliked = null)
    {
        if (!CanRefreshSet) return;
        if (disliked is not null)
        {
            refreshNotice.Text = "已屏蔽，正在换图…";
            refreshNotice.Visibility = Visibility.Visible;
        }
        if (refreshing) return;
        refreshing = true;
        UpdateRefreshAvailability();
        refreshButton.ToolTip = "正在刷新动漫图片";
        if (disliked is null) refreshNotice.Visibility = Visibility.Collapsed;
        refreshButton.ContentTemplate = (DataTemplate)FindResource("AnimeRefreshDots");
        try
        {
            var result = await refresh(disliked is not null);
            if (closed) return;
            if (disliked is not null && !IsBlocked(disliked) && !IsBlocked(currentImage, displayedBytes))
            {
                RestoreRefreshGlyph();
                return;
            }
            if (result.Image is not { } replacement ||
                main?.IsBlockedAnime(replacement.Item.MediaId, replacement.Item.Title) == true)
            {
                if (CanRefreshSet) ShowRefreshError(result.Error ?? MainWindow.NoOtherImages);
                else RestoreRefreshGlyph();
                return;
            }
            var entry = playlistImages.Find(image => image.Item.Id == replacement.Item.Id);
            if (entry is null)
            {
                entry = replacement;
                playlistImages.Add(entry);
                preferencesChanged = true;
            }
            RestoreRefreshGlyph();
            RebuildPages(CanRefreshSet ? entry : null);
        }
        catch (Exception)
        {
            if (!closed && CanRefreshSet) ShowRefreshError(MainWindow.ImageRefreshFailed);
            else RestoreRefreshGlyph();
        }
        finally
        {
            refreshing = false;
            UpdateRefreshAvailability();
            refreshButton.ContentTemplate = null;
        }
    }

    private void RestoreRefreshGlyph()
    {
        refreshButton.Content = refreshGlyph;
        refreshButton.ToolTip = "刷新图片";
    }

    private void ShowRefreshError(string message)
    {
        refreshButton.Content = "!";
        refreshButton.ToolTip = message;
        if (IsBlocked(currentImage, displayedBytes)) HideBlockedImage(message);
        else
        {
            refreshNotice.Text = message;
            refreshNotice.Visibility = Visibility.Visible;
        }
    }

    private void OnPreferencesChanged()
    {
        preferencesChanged = true;
        if (imageSet is not (ViewerImageSet.Playlist or ViewerImageSet.All or ViewerImageSet.Artist)) RebuildPages();
        UpdateFeedback();
    }

    private void UpdateFeedback()
    {
        bool feedbackAvailable = main?.ImageFeedbackAvailable == true;
        var item = currentImage?.Item;
        bool canReact = displayedBytes != null && feedbackAvailable && item is not null;
        like.Visibility = dislike.Visibility = undoDislike.Visibility = feedbackAvailable
            ? Visibility.Visible : Visibility.Hidden;
        bool blocked = canReact && IsBlocked(currentImage, displayedBytes);
        bool pendingBlock = canReact && main!.PendingImageBlock(item!.MediaId, item.Title);
        bool saving = main?.ImageFeedbackSaving == true;
        like.IsEnabled = canReact && main?.CanToggleImageFavorite == true;
        dislike.IsEnabled = canReact && !blocked && !saving;
        dislike.Content = blocked || pendingBlock;
        string dislikeAction = pendingBlock ? "正在保存屏蔽…" : blocked ? "已屏蔽这张图片" : "以后不再自动显示这张图片";
        dislike.ToolTip = dislikeAction;
        AutomationProperties.SetName(dislike, dislikeAction);
        undoDislike.IsEnabled = main?.CanUndoImageDislike == true && !saving;
        feedback.Visibility = feedbackAvailable || refreshButton.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Hidden;
        if (!canReact || main is null || item is null)
        {
            return;
        }
        bool liked = main.ShownImageFavorite(item.MediaId, item.Title);
        like.Content = liked;
        string likeAction = liked ? "取消收藏这张图片" : "喜欢并收藏这张图片";
        like.ToolTip = likeAction;
        AutomationProperties.SetName(like, likeAction);
    }

    private void JumpToPage()
    {
        if (int.TryParse(pageInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int page)
            && page >= 1 && page <= pages.Count)
        {
            JumpToImage(page - 1);
            return;
        }
        validation.Visibility = Visibility.Visible;
        pageInput.Focus();
        pageInput.SelectAll();
    }

    private void JumpToImage(int index)
    {
        if (index < 0 || index >= pages.Count) return;
        if (index != currentIndex) jumpOrigin = currentImage;
        ShowImage(index);
    }

    private void ReturnToJumpOrigin()
    {
        int index = JumpOriginIndex();
        if (index < 0 || index == currentIndex) return;
        jumpOrigin = null;
        ShowImage(index);
    }

    private int JumpOriginIndex() => jumpOrigin is { } origin ? pages.IndexOf(origin) : -1;

    private void UpdatePager(int index)
    {
        pagination.Visibility = pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        total.Text = $"共 {pages.Count} 页";
        validation.Text = $"请输入 1 至 {pages.Count} 之间的页码";
        int slots = ActualWidth < 540 ? 3 : 5;
        int count = Math.Min(pages.Count, slots);
        int first = Math.Clamp(index - count / 2, 0, pages.Count - count);
        before.Visibility = first > 0 ? Visibility.Visible : Visibility.Hidden;
        after.Visibility = first + count < pages.Count ? Visibility.Visible : Visibility.Hidden;
        firstPage.IsEnabled = previous.IsEnabled = index > 0;
        lastPage.IsEnabled = next.IsEnabled = index + 1 < pages.Count;
        int origin = JumpOriginIndex();
        returnFromJump.IsEnabled = origin >= 0 && origin != index;
        returnFromJump.ToolTip = returnFromJump.IsEnabled ? $"返回跳转前的第 {origin + 1} 页" : "跳转后可以返回原图";
        for (int slot = 0; slot < numbers.Children.Count; slot++)
        {
            var button = (Button)numbers.Children[slot];
            button.Visibility = slot < count ? Visibility.Visible : slot < slots ? Visibility.Hidden : Visibility.Collapsed;
            if (slot >= count) continue;
            int position = first + slot;
            bool selected = position == index;
            button.Tag = position;
            button.Content = (position + 1).ToString(CultureInfo.InvariantCulture);
            button.SetResourceReference(BackgroundProperty, selected ? "Theme_D987AE" : "Theme_FFFFFF");
            button.SetResourceReference(ForegroundProperty, selected ? "MoChiOnAccent" : "Theme_51465F");
            button.SetResourceReference(BorderBrushProperty, selected ? "Theme_D987AE" : "Theme_E9DDEB");
            AutomationProperties.SetName(button, $"第 {position + 1} 页" + (selected ? "，当前页" : ""));
        }
    }

    private void UpdateCaption(HistoryImage item)
    {
        caption.Inlines.Clear();
        string title = item.DisplayTitle.Trim();
        string? artist = main?.ArtistSourceName(item.ArtistKey)
            ?? ArtistImagePlaylist.Builtins.FirstOrDefault(source => source.Key == item.ArtistKey)?.Name;
        bool local = artist is null && (item.Origin == "local" ||
            (item.MediaId < 0 && string.IsNullOrEmpty(item.SourcePage)));
        var source = ImageSourceUri(item);

        string site = artist ?? (local ? "本地图片" : source?.IdnHost switch
        {
            null or "anilist.co" => "",
            "wboss.huotan.net" => "万老板的货摊",
            "www.pixiv.net" or "pixiv.net" => PixivImageSource.DisplayName,
            "animehistory.org" => "Anime History",
            "animationscreencaps.com" => "Animation Screencaps",
            "www.animescreens4k.fr" or "animescreens4k.fr" => "Anime Screens 4K",
            var host => host
        });
        string work = title.Length == 0 || local ? title : $"《{title}》";
        if (source is null)
            caption.Text = work.Length > 0 && site.Length > 0 ? $"{work} · {site}" : work + site;
        else
        {
            var (prefix, linkText) = !local && PixivImageSource.IsWorkPage(source)
                ? PixivImageSource.SplitCredit(title)
                : (site.Length > 0 && work.Length > 0 ? work + " · " : "",
                    site.Length > 0 ? site : work.Length > 0 ? work : source.IdnHost);
            if (prefix.Length > 0) caption.Inlines.Add(new Run(prefix));
            var link = new Hyperlink(new Run(linkText))
            {
                NavigateUri = source, TextDecorations = null
            };
            link.SetResourceReference(TextElement.ForegroundProperty, "Theme_725D80");
            link.Click += (_, _) => OpenImageSource(source);
            caption.Inlines.Add(link);
        }
        caption.Visibility = caption.Inlines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowImage(int index)
    {
        if (index < 0 || index >= pages.Count) return;
        var entry = pages[index];
        pageInput.Text = (index + 1).ToString(CultureInfo.InvariantCulture);
        validation.Visibility = Visibility.Collapsed;
        UpdatePager(index);
        bool alreadyDisplayed = ReferenceEquals(currentImage, entry) && !blockedImageHidden;
        currentIndex = index;
        if (alreadyDisplayed) { RecordDisplayedImage(); return; }
        currentImage = entry;
        blockedImageHidden = false;
        ClearDisplayedImage();
        UpdateCaption(entry.Item);
        refreshNotice.Visibility = Visibility.Collapsed;
        status.Text = "正在载入图片…";
        status.Visibility = Visibility.Visible;
        if (!loading) _ = LoadCurrentAsync();
    }

    private void HideBlockedImage(string message)
    {
        blockedImageHidden = true;
        ClearDisplayedImage();
        caption.Visibility = Visibility.Collapsed;
        refreshNotice.Visibility = Visibility.Collapsed;
        status.Text = message;
        status.Visibility = Visibility.Visible;
    }

    private void ClearDisplayedImage()
    {
        CancelDelayedPageClick();
        sharpenedCover = null;
        zoomBitmap = null;
        ResetImageZoom();
        image.BeginAnimation(Image.SourceProperty, null);
        image.Source = null;
        displayedBytes = null;
        UpdateFeedback();
    }

    private async Task LoadCurrentAsync()
    {
        loading = true;
        try
        {
            while (!closed && !blockedImageHidden && currentImage is { } requested)
            {
                BitmapSource? bitmap = null;
                BitmapSource? enhanced = null;
                ObjectAnimationUsingKeyFrames? motion = null;
                byte[]? bytes = null;
                try
                {
                    (bytes, bitmap, enhanced, motion) = await Task.Run(() =>
                    {
                        var original = requested.Read();
                        using var input = new MemoryStream(original, writable: false);
                        var decoded = AttachmentPictures.Read(input, 4096);
                        return (original, decoded, CreateSharpenedCover(requested.Item, decoded), GifPlayback.Create(original));
                    });
                }
                catch (Exception)
                {
                    // A missing or damaged file must still allow navigation to its neighbours.
                }
                if (closed || blockedImageHidden) return;
                if (!ReferenceEquals(requested, currentImage)) continue;
                zoomBitmap = bitmap;
                sharpenedCover = enhanced;
                image.Source = bitmap;
                if (motion != null) image.BeginAnimation(Image.SourceProperty, motion);
                UpdateZoomTools();
                displayedBytes = bytes;
                UpdateFeedback();
                if (bitmap is null) status.Text = "无法打开这张图片，文件可能已被移动或损坏。";
                else
                {
                    status.Visibility = Visibility.Collapsed;
                    RecordDisplayedImage();
                }
                return;
            }
        }
        finally { loading = false; }
    }

    private void RecordDisplayedImage()
    {
        if (main is null || zoomBitmap is null || !IsVisible || WindowState == WindowState.Minimized || currentImage is not { } entry)
            return;

        // Feedback can still change while the viewer is open. Keep review membership stable until it closes.
        var key = MediaHistoryStore.ViewedImageKey(entry.Item);
        TrackImage(key);
        if (!reviewStatesBeforeViewing.ContainsKey(key)) reviewStatesBeforeViewing.Add(key, IsReviewed(entry));
    }

    internal static BitmapSource? CreateSharpenedCover(HistoryImage item, BitmapSource source)
    {
        if (item.SourcePage is not ("https://wboss.huotan.net/p/FX4UNh" or "https://wboss.huotan.net/p/ZvdVP6") ||
            source.PixelWidth != 1000 || source.PixelHeight != 422) return null;

        const int scale = 2;
        var enlarged = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var rgb = new FormatConvertedBitmap(enlarged, PixelFormats.Bgr24, null, 0);
        int width = rgb.PixelWidth, height = rgb.PixelHeight, stride = width * 3;
        var pixels = new byte[stride * height];
        rgb.CopyPixels(pixels, stride, 0);

        // Sharpen brightness at the enlarged size and limit the correction to reduce halos.
        var brightness = new byte[width * height];
        for (int i = 0, pixel = 0; i < brightness.Length; i++, pixel += 3)
            brightness[i] = (byte)((pixels[pixel] + 2 * pixels[pixel + 1] + pixels[pixel + 2]) / 4);

        const int radius = 2;
        for (int y = radius; y < height - radius; y++)
        for (int x = radius; x < width - radius; x++)
        {
            int i = y * width + x;
            int neighbours = brightness[i - radius] + brightness[i + radius] +
                             brightness[i - radius * width] + brightness[i + radius * width];
            int detail = brightness[i] - neighbours / 4;
            if (Math.Abs(detail) < 2) continue;
            int correction = Math.Clamp(detail * 3 / 4, -14, 14);
            for (int channel = 0; channel < 3; channel++)
                pixels[i * 3 + channel] = (byte)Math.Clamp(pixels[i * 3 + channel] + correction, 0, 255);
        }

        // Keep the enlarged bitmap's layout size identical to the 1x source.
        var result = BitmapSource.Create(width, height, source.DpiX * scale, source.DpiY * scale,
            PixelFormats.Bgr24, null, pixels, stride);
        result.Freeze();
        return result;
    }
}
