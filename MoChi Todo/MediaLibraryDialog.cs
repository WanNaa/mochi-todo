using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MoChiTodo;

public enum MediaLibraryPage { ImageHistory, QuoteHistory, FavoriteImages, FavoriteQuotes }

public sealed class MediaLibraryDialog : Window
{
    private readonly Func<MediaPreferences> getPreferences;
    private readonly Func<Action<MediaPreferences>, bool> changePreferences;
    private readonly MediaHistoryStore? history;
    private readonly MainWindow? main;
    private readonly TabControl tabs = new();
    private readonly HashSet<TabItem> renderedPages = [];
    private readonly Dictionary<Guid, CheckBox> visibleChoices = [];
    private readonly ScrollViewer imageScroll = new();
    private readonly TabItem imageHistoryTab = new();
    private readonly TabItem quoteHistoryTab = new();
    private readonly WrapPanel imageHistoryTiles = new();
    private readonly QuoteHistoryList quoteHistoryRows;
    private readonly HashSet<Guid> selectedImageIds = [];
    private readonly TextBlock selectionText = new();
    private readonly TextBlock pageText = new();
    private readonly Button previousPageButton;
    private readonly Button nextPageButton;
    private readonly Button selectAll;
    private readonly Button clearSelection;
    private readonly Button saveSelectedButton;
    private readonly Button favoriteSelectedButton;
    private readonly Button deleteSelectedButton;
    private const int ImagePageSize = 24;
    private int imagePage;
    private readonly SemaphoreSlim thumbnailSlots = new(2);
    private readonly Dictionary<Image, (object Key, Func<byte[]> Read, ScrollViewer Scroll)> thumbnails = [];
    private readonly Dictionary<(object, int), BitmapSource> thumbnailCache = [];
    private readonly HashSet<Image> loadingThumbnails = [];
    private readonly Dictionary<AnimeFavorite, Border> favoriteRows = [];
    private CancellationTokenSource thumbnailLifetime = new();
    private bool thumbnailsQueued, libraryClosed;
    private (Guid, string, DateTimeOffset)[] displayedHistory = [];
    private readonly TabItem imageFavoritesTab = new();
    private readonly TabItem quoteFavoritesTab = new();
    private readonly TabItem blockedImagesTab = new();
    private readonly TabItem blockedQuotesTab = new();
    private readonly StackPanel imageFavorites = new();
    private readonly StackPanel quoteFavorites = new();
    private readonly StackPanel blockedImages = new();
    private readonly StackPanel blockedQuotes = new();

    public MediaLibraryDialog(Func<MediaPreferences> getPreferences,
        Func<Action<MediaPreferences>, bool> changePreferences,
        MediaHistoryStore? history, MediaLibraryPage page = MediaLibraryPage.ImageHistory, MainWindow? main = null)
    {
        this.getPreferences = getPreferences;
        this.changePreferences = changePreferences;
        this.history = history;
        this.main = main;
        quoteHistoryRows = new QuoteHistoryList(QuoteHistoryRow);
        Title = "历史、收藏与屏蔽";
        Width = 810;
        Height = 630;
        MinWidth = 670;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Paint("#FFF9FC");

        var layout = new Grid { Margin = new Thickness(20) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heading = new TextBlock
        {
            Text = "看过的都在这里 ♡",
            FontSize = UiTypography.FromPoints(16.25),
            FontWeight = FontWeights.SemiBold,
            Foreground = Paint("#51465F"),
            Margin = new Thickness(0, 0, 0, 14)
        };
        layout.Children.Add(heading);

        tabs.Background = Paint("#FFFFFF");
        tabs.BorderBrush = Paint("#EAE4F0");
        tabs.SetResourceReference(StyleProperty, "MoChiLibraryTabs");
        tabs.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "MoChiLibraryTab");
        var imageHistoryLayout = new Grid();
        imageHistoryLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        imageHistoryLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        imageHistoryLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toolbar = new WrapPanel { Margin = new Thickness(12, 10, 12, 5) };
        selectAll = MakeButton("全选本页", "#F6F0FB", Paint("#725D80"));
        selectAll.Width = 78;
        selectAll.Click += (_, _) => SelectAllImages();
        toolbar.Children.Add(selectAll);
        clearSelection = MakeButton("取消选择", "#F6F0FB", Paint("#725D80"));
        clearSelection.Width = 72;
        clearSelection.Margin = new Thickness(6, 0, 0, 0);
        clearSelection.Click += (_, _) => ClearImageSelection();
        toolbar.Children.Add(clearSelection);
        saveSelectedButton = MakeButton("保存到文件夹", "#E7A8C8", ThemeManager.OnAccent());
        saveSelectedButton.Width = 106;
        saveSelectedButton.Margin = new Thickness(12, 0, 0, 0);
        saveSelectedButton.Click += (_, _) => SaveSelectedImages();
        toolbar.Children.Add(saveSelectedButton);
        favoriteSelectedButton = MakeButton("收藏所选", "#F6F0FB", Paint("#725D80"));
        favoriteSelectedButton.Width = 78;
        favoriteSelectedButton.Margin = new Thickness(6, 0, 0, 0);
        favoriteSelectedButton.Click += (_, _) => FavoriteSelectedImages();
        toolbar.Children.Add(favoriteSelectedButton);
        deleteSelectedButton = MakeButton("删除所选", "#FFF0F4", Paint("#B6658B"));
        deleteSelectedButton.Width = 78;
        deleteSelectedButton.Margin = new Thickness(6, 0, 0, 0);
        deleteSelectedButton.Click += (_, _) => DeleteSelectedImages();
        toolbar.Children.Add(deleteSelectedButton);
        selectionText.Margin = new Thickness(10, 0, 0, 0);
        selectionText.VerticalAlignment = VerticalAlignment.Center;
        selectionText.Foreground = Paint("#9C8EA4");
        toolbar.Children.Add(selectionText);
        var paging = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 4, 8, 8) };
        previousPageButton = MakeButton("上一页", "#F6F0FB", Paint("#725D80"));
        previousPageButton.Width = 62;
        previousPageButton.Click += (_, _) => { imagePage--; RenderImageHistory(); imageScroll.ScrollToTop(); };
        paging.Children.Add(previousPageButton);
        nextPageButton = MakeButton("下一页", "#F6F0FB", Paint("#725D80"));
        nextPageButton.Width = 62;
        nextPageButton.Margin = new Thickness(6, 0, 0, 0);
        nextPageButton.Click += (_, _) => { imagePage++; RenderImageHistory(); imageScroll.ScrollToTop(); };
        pageText.Margin = new Thickness(8, 0, 2, 0);
        pageText.VerticalAlignment = VerticalAlignment.Center;
        pageText.Foreground = Paint("#9C8EA4");
        paging.Children.Add(pageText);
        paging.Children.Add(nextPageButton);
        Grid.SetRow(paging, 2);
        imageHistoryLayout.Children.Add(paging);
        imageHistoryLayout.Children.Add(toolbar);
        imageScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        imageScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        imageScroll.Padding = new Thickness(10);
        imageScroll.Content = imageHistoryTiles;
        Grid.SetRow(imageScroll, 1);
        imageHistoryLayout.Children.Add(imageScroll);
        imageHistoryTab.Content = imageHistoryLayout;
        tabs.Items.Add(imageHistoryTab);
        tabs.Items.Add(quoteHistoryTab);
        AddTab(tabs, imageFavoritesTab, imageFavorites);
        ((ScrollViewer)imageFavoritesTab.Content).ScrollChanged += (_, _) => QueueThumbnails();
        imageScroll.ScrollChanged += (_, _) => QueueThumbnails();
        AddTab(tabs, quoteFavoritesTab, quoteFavorites);
        AddTab(tabs, blockedImagesTab, blockedImages);
        AddTab(tabs, blockedQuotesTab, blockedQuotes);
        tabs.SelectedItem = page switch
        {
            MediaLibraryPage.QuoteHistory => quoteHistoryTab,
            MediaLibraryPage.FavoriteImages => imageFavoritesTab,
            MediaLibraryPage.FavoriteQuotes => quoteFavoritesTab,
            _ => imageHistoryTab
        };
        Grid.SetRow(tabs, 1);
        layout.Children.Add(tabs);

        var close = MakeButton("关闭", "#E7A8C8", ThemeManager.OnAccent());
        close.IsCancel = true;
        close.Width = 78;
        close.Margin = new Thickness(0, 14, 0, 0);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => Close();
        Grid.SetRow(close, 2);
        layout.Children.Add(close);
        Content = layout;
        Loaded += (_, _) => QueueThumbnails();
        Closed += (_, _) =>
        {
            libraryClosed = true;
            thumbnailLifetime.Cancel();
            thumbnailLifetime.Dispose();
        };
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, tabs)) return;
            thumbnailLifetime.Cancel();
            thumbnailLifetime.Dispose();
            thumbnailLifetime = new();
            RenderSelectedPage();
            QueueThumbnails();
        };
        Render();
    }

    private static void AddTab(TabControl tabs, TabItem tab, StackPanel panel)
    {
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(10)
        };
        scroll.Content = panel;
        tab.Content = scroll;
        tabs.Items.Add(tab);
    }

    private void Render()
    {
        var data = getPreferences();
        imageHistoryTab.Header = $"图片历史 {history?.Images.Count ?? 0}";
        quoteHistoryTab.Header = $"一言历史 {history?.Quotes.Count ?? 0}";
        imageFavoritesTab.Header = $"图片收藏 {data.FavoriteAnime.Count}";
        quoteFavoritesTab.Header = $"一言收藏 {data.FavoriteQuotes.Count}";
        blockedImagesTab.Header = $"屏蔽图片 {data.BlockedAnime.Count}";
        blockedQuotesTab.Header = $"屏蔽一言 {data.BlockedQuotes.Count}";
        renderedPages.Clear();
        RenderSelectedPage();
    }

    private void RenderSelectedPage()
    {
        if (tabs.SelectedItem is not TabItem tab || !renderedPages.Add(tab)) return;
        if (tab == imageHistoryTab) { RenderImageHistory(); return; }
        if (tab == quoteHistoryTab)
        {
            quoteHistoryRows.ItemsSource = history?.Quotes.ToArray();
            quoteHistoryTab.Content = quoteHistoryRows.Items.Count > 0 ? quoteHistoryRows
                : HistoryHint(history is null ? "历史记录暂时无法读取" : "还没有一言历史，下一句一言会留在这里");
            return;
        }
        var data = getPreferences();
        if (tab == imageFavoritesTab)
        {
            AddFavoriteImages(data);
            EmptyIfNeeded(imageFavorites, "还没有收藏图片");
            return;
        }
        if (tab == quoteFavoritesTab)
        {
            quoteFavorites.Children.Clear();
            foreach (var item in data.FavoriteQuotes)
                quoteFavorites.Children.Add(Row(item.Text + "\n" +
                    (string.IsNullOrWhiteSpace(item.Source) ? "出处未记录" : item.Source),
                    "取消收藏", () =>
                    Change(p => p.FavoriteQuotes.RemoveAll(saved => saved.Text == item.Text))));
            EmptyIfNeeded(quoteFavorites, "还没有收藏一言");
            return;
        }
        if (tab == blockedImagesTab)
        {
            blockedImages.Children.Clear();
            foreach (var item in data.BlockedAnime)
                blockedImages.Children.Add(Row(history?.Images.FirstOrDefault(saved =>
                        SameAnime(saved.MediaId, saved.Title, item.MediaId, item.Title))?.DisplayTitle ?? item.Title,
                    "恢复显示", () =>
                    Change(p => p.BlockedAnime.RemoveAll(saved =>
                        SameAnime(saved.MediaId, saved.Title, item.MediaId, item.Title)))));
            EmptyIfNeeded(blockedImages, "没有屏蔽图片");
            return;
        }
        blockedQuotes.Children.Clear();
        foreach (string item in data.BlockedQuotes)
            blockedQuotes.Children.Add(Row(item, "恢复显示", () =>
                Change(p => p.BlockedQuotes.Remove(item))));

        EmptyIfNeeded(blockedQuotes, "没有屏蔽一言");
    }

    private void AddFavoriteImages(MediaPreferences data)
    {
        var present = data.FavoriteAnime.ToHashSet();
        foreach (var favorite in favoriteRows.Keys.Where(f => !present.Contains(f)).ToArray())
        {
            var oldRow = favoriteRows[favorite];
            foreach (var host in thumbnails.Keys.Where(oldRow.IsAncestorOf).ToArray()) thumbnails.Remove(host);
            imageFavorites.Children.Remove(oldRow);
            favoriteRows.Remove(favorite);
        }
        if (data.FavoriteAnime.Count > 0 && imageFavorites.Children.Count == 1 && imageFavorites.Children[0] is TextBlock)
            imageFavorites.Children.Clear();
        for (int i = 0; i < data.FavoriteAnime.Count; i++)
        {
            var item = data.FavoriteAnime[i];
            if (favoriteRows.TryGetValue(item, out var row))
            {
                if (imageFavorites.Children.IndexOf(row) != i)
                {
                    imageFavorites.Children.Remove(row);
                    imageFavorites.Children.Insert(i, row);
                }
                continue;
            }
            var image = FavoriteHistory(item);
            string label = $"《{image.DisplayTitle}》" + (image.Origin == "local" && image.ArtistKey is null ? "\n本地图片" : "");
            var thumbnail = Thumbnail(item, () => ReadFavorite(item, image), 106, 62, (ScrollViewer)imageFavoritesTab.Content);
            row = Row(label, "取消收藏", () =>
                Change(p => p.FavoriteAnime.RemoveAll(saved =>
                    SameAnime(saved.MediaId, saved.Title, item.MediaId, item.Title))), thumbnail,
                target => PlaylistImageViewer.Attach(target, image.DisplayTitle, () => OpenFavorite(item)));
            favoriteRows.Add(item, row);
            imageFavorites.Children.Insert(i, row);
        }
        QueueThumbnails();
    }

    private HistoryImage FavoriteHistory(AnimeFavorite favorite) =>
        history?.Images.FirstOrDefault(saved => SameAnime(saved.MediaId, saved.Title, favorite.MediaId, favorite.Title))
        ?? new HistoryImage { MediaId = favorite.MediaId, Title = favorite.Title, SourcePage = favorite.SourcePage };

    private byte[] ReadFavorite(AnimeFavorite favorite, HistoryImage item) =>
        favorite.ImageData is { Length: > 0 } bytes ? bytes : history?.ReadImage(item) ?? throw new FileNotFoundException();

    private void OpenFavorite(AnimeFavorite expected)
    {
        var favorites = getPreferences().FavoriteAnime.ToArray();
        int index = Array.FindIndex(favorites, f => SameAnime(f.MediaId, f.Title, expected.MediaId, expected.Title));
        if (index < 0) return;
        var images = favorites.Select(FavoriteHistory).ToArray();
        if (PlaylistImageViewer.ShowImages(this, images, index, i => ReadFavorite(favorites[i], images[i]), main))
            Render();
    }

    private void RenderImageHistory()
    {
        if (history is null)
        {
            imageHistoryTiles.Children.Clear();
            visibleChoices.Clear();
            imageHistoryTiles.Children.Add(HistoryHint("历史记录暂时无法读取"));
            selectedImageIds.Clear();
            pageText.Text = "";
            previousPageButton.IsEnabled = false;
            nextPageButton.IsEnabled = false;
            UpdateSelectionButtons();
            return;
        }
        selectedImageIds.IntersectWith(history.Images.Select(item => item.Id));
        int pageCount = Math.Max(1, (history.Images.Count + ImagePageSize - 1) / ImagePageSize);
        imagePage = Math.Clamp(imagePage, 0, pageCount - 1);
        pageText.Text = $"{imagePage + 1}/{pageCount} 页";
        previousPageButton.IsEnabled = imagePage > 0;
        nextPageButton.IsEnabled = imagePage + 1 < pageCount;
        var images = history.Images.ToArray();
        int first = imagePage * ImagePageSize;
        var pageItems = images.Skip(first).Take(ImagePageSize)
            .Select(image => (image.Id, image.DisplayTitle, image.LastShownAt)).ToArray();
        if (imageHistoryTiles.Children.Count > 0 && displayedHistory.SequenceEqual(pageItems))
        {
            UpdateSelectionButtons();
            QueueThumbnails();
            return;
        }
        displayedHistory = pageItems;
        foreach (var entry in thumbnails.Where(entry => entry.Value.Scroll == imageScroll).ToArray())
            thumbnails.Remove(entry.Key);
        imageHistoryTiles.Children.Clear();
        visibleChoices.Clear();
        for (int i = first; i < Math.Min(first + ImagePageSize, images.Length); i++)
            imageHistoryTiles.Children.Add(ImageHistoryTile(images, i));
        if (history.Images.Count == 0)
            imageHistoryTiles.Children.Add(HistoryHint("还没有图片历史，下一张图片会留在这里"));
        UpdateSelectionButtons();
        QueueThumbnails();
    }

    private Border ImageHistoryTile(IReadOnlyList<HistoryImage> images, int index)
    {
        var item = images[index];
        var tile = new Border
        {
            Width = 173,
            Background = Paint("#FFFFFF"),
            BorderBrush = Paint("#F0E4EF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 10, 10)
        };
        var content = new StackPanel();
        var choose = new CheckBox
        {
            Content = "选择",
            IsChecked = selectedImageIds.Contains(item.Id),
            Foreground = Paint("#8E719F"),
            Margin = new Thickness(0, 0, 0, 5)
        };
        choose.Checked += (_, _) =>
        {
            selectedImageIds.Add(item.Id);
            tile.BorderBrush = Paint("#E7A8C8");
            tile.Background = Paint("#FFF8FC");
            UpdateSelectionButtons();
        };
        choose.Unchecked += (_, _) =>
        {
            selectedImageIds.Remove(item.Id);
            tile.BorderBrush = Paint("#F0E4EF");
            tile.Background = Paint("#FFFFFF");
            UpdateSelectionButtons();
        };
        if (choose.IsChecked == true)
        {
            tile.BorderBrush = Paint("#E7A8C8");
            tile.Background = Paint("#FFF8FC");
        }
        content.Children.Add(choose);
        visibleChoices[item.Id] = choose;
        var preview = Thumbnail(item.Id, () => history!.ReadImage(item), 155, 90, imageScroll);
        PlaylistImageViewer.Attach(preview, this, images, index, i => history!.ReadImage(images[i]), main, Render,
            newestFirst: true, onlineSource: "");
        content.Children.Add(preview);
        content.Children.Add(new TextBlock
        {
            Text = item.DisplayTitle,
            ToolTip = item.DisplayTitle,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Paint("#51465F"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(1, 7, 0, 2)
        });
        content.Children.Add(new TextBlock
        {
            Text = $"记录 {item.LastShownAt.ToLocalTime():MM-dd HH:mm}",
            Foreground = Paint("#9C8EA4"), FontSize = UiTypography.FromPoints(10.25)
        });
        if (Uri.TryCreate(item.SourcePage, UriKind.Absolute, out var source) &&
            source.Scheme == Uri.UriSchemeHttps &&
            source.Host is "animehistory.org" or "animationscreencaps.com" or "www.animescreens4k.fr")
        {
            var link = new Hyperlink(new Run("查看出处"))
            {
                Foreground = Paint("#8E719F"), ToolTip = source.Host
            };
            link.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(source.AbsoluteUri) { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception) { MessageBox.Show(this, "无法打开图片出处。", "MoChi Todo"); }
            };
            content.Children.Add(new TextBlock(link) { FontSize = UiTypography.FromPoints(10.25), Margin = new Thickness(0, 3, 0, 0) });
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        var save = MakeButton("保存", "#F6F0FB", Paint("#725D80"));
        save.Width = 70;
        save.Click += (_, _) => SaveImages([item.Id]);
        actions.Children.Add(save);
        var delete = MakeButton("删除", "#FFF0F4", Paint("#B6658B"));
        delete.Width = 70;
        delete.Margin = new Thickness(7, 0, 0, 0);
        delete.Click += (_, _) => DeleteImages([item.Id]);
        actions.Children.Add(delete);
        content.Children.Add(actions);
        tile.Child = content;
        return tile;
    }

    private Border QuoteHistoryRow(HistoryQuote item)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var content = new StackPanel { Margin = new Thickness(4, 0, 12, 0) };
        content.Children.Add(new TextBlock
        {
            Text = item.Text + "  —— " + (string.IsNullOrWhiteSpace(item.Source)
                ? "出处未记录" : item.Source),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Paint("#51465F"), FontSize = UiTypography.FromPoints(11.75)
        });
        content.Children.Add(new TextBlock
        {
            Text = $"记录 {item.LastShownAt.ToLocalTime():yyyy-MM-dd HH:mm}",
            Foreground = Paint("#9C8EA4"), FontSize = UiTypography.FromPoints(10.25),
            Margin = new Thickness(0, 4, 0, 0)
        });
        grid.Children.Add(content);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var copy = MakeButton("复制", "#F6F0FB", Paint("#725D80"));
        copy.Width = 55;
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(item.Text + "  —— " + item.Source); }
            catch (Exception ex) { MessageBox.Show(this, $"复制失败：{ex.Message}", "MoChi Todo"); }
        };
        actions.Children.Add(copy);
        var delete = MakeButton("删除", "#FFF0F4", Paint("#B6658B"));
        delete.Width = 55;
        delete.Margin = new Thickness(6, 0, 0, 0);
        delete.Click += (_, _) => DeleteQuote(item);
        actions.Children.Add(delete);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        return new Border
        {
            Child = grid, Background = Paint("#FFFFFF"), BorderBrush = Paint("#F1E7F0"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10)
        };
    }

    private sealed class QuoteHistoryList : ListBox
    {
        private readonly Func<HistoryQuote, Border> row;

        internal QuoteHistoryList(Func<HistoryQuote, Border> row)
        {
            this.row = row;
            SetResourceReference(StyleProperty, typeof(ListBox));
            BorderThickness = new Thickness(0);
            Padding = new Thickness(10);
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        }

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is ListBoxItem container && item is HistoryQuote quote)
            {
                container.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                container.Padding = new Thickness(0);
                container.Content = row(quote);
                AutomationProperties.SetName(container, quote.Text);
            }
        }
    }

    private static TextBlock HistoryHint(string message) => new()
    {
        Text = message, Foreground = Paint("#9C8EA4"),
        Margin = new Thickness(16, 35, 0, 0)
    };

    private void UpdateSelectionButtons()
    {
        selectAll.IsEnabled = history?.Images.Skip(imagePage * ImagePageSize).Take(ImagePageSize)
            .Any(image => !selectedImageIds.Contains(image.Id)) == true;
        clearSelection.IsEnabled = selectedImageIds.Count > 0;
        selectionText.Text = $"已选 {selectedImageIds.Count} 张";
        saveSelectedButton.IsEnabled = selectedImageIds.Count > 0;
        favoriteSelectedButton.IsEnabled = selectedImageIds.Count > 0;
        deleteSelectedButton.IsEnabled = selectedImageIds.Count > 0;
    }

    private void SelectAllImages()
    {
        foreach (var choice in visibleChoices.Values) choice.IsChecked = true;
    }

    private void ClearImageSelection()
    {
        selectedImageIds.Clear();
        foreach (var choice in visibleChoices.Values) choice.IsChecked = false;
        UpdateSelectionButtons();
    }

    private void SaveSelectedImages() => SaveImages(selectedImageIds.ToArray());

    private void SaveImages(IEnumerable<Guid> ids)
    {
        if (history is null) return;
        var picker = new OpenFolderDialog { Title = "选择保存动漫图片的文件夹" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var result = history.ExportImages(ids, picker.FolderName);
            MessageBox.Show(this, $"已保存 {result.Saved} 张图片" +
                (result.Failed > 0 ? $"，{result.Failed} 张失败" : "") +
                $"。\n\n{picker.FolderName}", "MoChi Todo");
        }
        catch (Exception ex) { MessageBox.Show(this, $"保存图片失败：{ex.Message}", "MoChi Todo"); }
    }

    private void FavoriteSelectedImages()
    {
        if (history is null) return;
        try
        {
            var selected = history.Images.Where(item => selectedImageIds.Contains(item.Id)).ToArray();
            var favorites = getPreferences().FavoriteAnime;
            var pending = selected.Where(item => !favorites.Any(saved =>
                SameAnime(saved.MediaId, saved.Title, item.MediaId, item.Title))).ToArray();
            if (pending.Length == 0)
            {
                MessageBox.Show(this, "所选图片已全部收藏。", "图片收藏");
                return;
            }
            var images = pending.Select(item => (Item: item, Bytes: history.ReadImage(item))).ToList();
            int added = 0;
            if (changePreferences(prefs =>
            {
                foreach (var image in images)
                    if (!prefs.FavoriteAnime.Any(saved => SameAnime(saved.MediaId, saved.Title,
                        image.Item.MediaId, image.Item.Title)))
                    {
                        prefs.FavoriteAnime.Insert(0, new AnimeFavorite
                        {
                            MediaId = image.Item.MediaId, Title = image.Item.Title,
                            ImageData = image.Bytes, SourcePage = image.Item.SourcePage,
                            SavedAt = DateTimeOffset.Now
                        });
                        added++;
                    }
            }))
            {
                Render();
                string skipped = added == selected.Length ? "" : $"，已有 {selected.Length - added} 张收藏";
                MessageBox.Show(this, $"新增收藏 {added} 张{skipped}。", "图片收藏");
            }
        }
        catch (Exception ex) { MessageBox.Show(this, $"收藏图片失败：{ex.Message}", "MoChi Todo"); }
    }

    private void DeleteSelectedImages() => DeleteImages(selectedImageIds.ToArray());

    private void DeleteImages(IEnumerable<Guid> ids)
    {
        if (history is null) return;
        var selected = ids.ToArray();
        if (selected.Length == 0) return;
        if (MessageBox.Show(this, $"从历史中删除 {selected.Length} 张图片？\n收藏和屏蔽记录不会改变。",
            "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            history.DeleteImages(selected);
            selectedImageIds.ExceptWith(selected);
            Render();
        }
        catch (Exception ex)
        {
            Render();
            MessageBox.Show(this, $"删除图片时发生错误：{ex.Message}", "MoChi Todo");
        }
    }

    private void DeleteQuote(HistoryQuote item)
    {
        if (history is null) return;
        if (MessageBox.Show(this, "从一言历史中删除这条记录？收藏和屏蔽记录不会改变。",
            "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            int index = quoteHistoryRows.Items.IndexOf(item);
            history.DeleteQuote(item.Id);
            Render();
            if (index >= 0 && quoteHistoryRows.Items.Count > 0)
            {
                quoteHistoryRows.SelectedIndex = Math.Min(index, quoteHistoryRows.Items.Count - 1);
                quoteHistoryRows.ScrollIntoView(quoteHistoryRows.SelectedItem);
            }
        }
        catch (Exception ex) { MessageBox.Show(this, $"删除一言失败：{ex.Message}", "MoChi Todo"); }
    }

    private void Change(Action<MediaPreferences> action)
    {
        if (changePreferences(action)) Render();
    }

    private static bool SameAnime(int firstId, string firstTitle, int secondId, string secondTitle) =>
        firstId != 0 && secondId != 0
            ? firstId == secondId
            : string.Equals(firstTitle, secondTitle, StringComparison.OrdinalIgnoreCase);

    private static void EmptyIfNeeded(StackPanel panel, string message)
    {
        if (panel.Children.Count == 0)
            panel.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = Paint("#9C8EA4"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 55, 0, 0)
            });
    }

    private static Border Row(string text, string actionName, Action action, UIElement? preview = null,
        Action<FrameworkElement>? enableViewer = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var body = new DockPanel { Background = Brushes.Transparent };
        if (preview is not null)
            body.Children.Add(new Border { Width = 114, Child = preview });
        var label = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Paint("#51465F"),
            FontSize = UiTypography.FromPoints(11.75),
            Margin = new Thickness(4, 0, 12, 0)
        };
        body.Children.Add(label);
        enableViewer?.Invoke(body);
        grid.Children.Add(body);
        var button = MakeButton(actionName, "#F6F0FB", Paint("#725D80"));
        button.Width = 82;
        button.Click += (_, _) => action();
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return new Border
        {
            Child = grid,
            Background = Paint("#FFFFFF"),
            BorderBrush = Paint("#F1E7F0"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(9)
        };
    }

    private FrameworkElement Thumbnail(object key, Func<byte[]> read, double width, double height, ScrollViewer scroll)
    {
        var image = new Image { Width = width, Height = height, Stretch = Stretch.UniformToFill };
        var cacheKey = (key, (int)Math.Ceiling(width * 2));
        if (thumbnailCache.TryGetValue(cacheKey, out var cached)) image.Source = cached;
        else
        {
            thumbnails[image] = (key, read, scroll);
            image.Loaded += (_, _) => QueueThumbnails();
        }
        return new Border { Background = Paint("#F6F0FB"), Child = image, ClipToBounds = true };
    }

    private void QueueThumbnails()
    {
        if (!IsLoaded || libraryClosed || thumbnailsQueued) return;
        thumbnailsQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            thumbnailsQueued = false;
            if (libraryClosed) return;
            foreach (var (host, request) in thumbnails.ToArray())
            {
                if (!host.IsVisible || !request.Scroll.IsAncestorOf(host)) continue;
                double top = host.TranslatePoint(new Point(), request.Scroll).Y;
                if (top > request.Scroll.ViewportHeight + 150 || top + host.Height < -150 ||
                    !loadingThumbnails.Add(host)) continue;
                _ = LoadThumbnailAsync(host, request.Key, request.Read, thumbnailLifetime.Token);
            }
        }, DispatcherPriority.Background);
    }

    private async Task LoadThumbnailAsync(Image host, object id, Func<byte[]> read, CancellationToken token)
    {
        var key = (id, (int)Math.Ceiling(host.Width * 2));
        try
        {
            if (!thumbnailCache.TryGetValue(key, out var bitmap))
            {
                await thumbnailSlots.WaitAsync(token);
                try
                {
                    if (!thumbnails.ContainsKey(host)) return;
                    bitmap = await Task.Run(() =>
                    {
                        using var stream = new MemoryStream(read());
                        var decoded = new BitmapImage();
                        decoded.BeginInit();
                        decoded.CacheOption = BitmapCacheOption.OnLoad;
                        decoded.DecodePixelWidth = key.Item2;
                        decoded.StreamSource = stream;
                        decoded.EndInit();
                        decoded.Freeze();
                        return decoded;
                    }, token);
                }
                finally { thumbnailSlots.Release(); }
            }
            if (token.IsCancellationRequested || !thumbnails.Remove(host)) return;
            if (thumbnailCache.Count >= 96) thumbnailCache.Remove(thumbnailCache.Keys.First());
            thumbnailCache[key] = bitmap;
            host.Source = bitmap;
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!token.IsCancellationRequested && thumbnails.Remove(host))
                host.ToolTip = "图片无法预览，仍可尝试打开原图";
        }
        finally
        {
            loadingThumbnails.Remove(host);
            if (token.IsCancellationRequested) QueueThumbnails();
        }
    }

    private static Button MakeButton(string title, string background, Brush foreground)
    {
        var button = new Button
        {
            Content = title,
            Height = 30,
            Background = Paint(background),
            Foreground = foreground,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        button.SetResourceReference(StyleProperty, "MoChiDialogButton");
        button.Padding = new Thickness(0);
        return button;
    }

    private static SolidColorBrush Paint(string hex) =>
        ThemeManager.Brush(hex);
}
