using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MoChiTodo;

public sealed class ImagePlaylistDialog : Window
{
    private static readonly DependencyProperty OnlineSourcesExpandedProperty = DependencyProperty.Register(
        "OnlineSourcesExpanded", typeof(bool), typeof(ImagePlaylistDialog), new PropertyMetadata(true));
    private static readonly Geometry OnlineIcon = Geometry.Parse(
        "M 14,8 A 6,6 0 1 1 2,8 A 6,6 0 1 1 14,8 Z M 2,8 H 14 " +
        "M 8,2 C 4.6,4.8 4.6,11.2 8,14 C 11.4,11.2 11.4,4.8 8,2 Z");
    private static readonly Geometry SourceIcon = Geometry.Parse("M 4,6 V 8 Q 4,10 6,10 H 12");
    private static readonly Geometry FavoriteIcon = Geometry.Parse(
        "M 8,13.5 C 6.5,12.4 2,9 2,5.8 C 2,3.9 3.4,2.6 5.1,2.6 " +
        "C 6.3,2.6 7.3,3.2 8,4.2 C 8.7,3.2 9.7,2.6 10.9,2.6 " +
        "C 12.6,2.6 14,3.9 14,5.8 C 14,9 9.5,12.4 8,13.5 Z");
    private static readonly Geometry FolderIcon = Geometry.Parse(
        "M 3,3.5 H 6.2 L 7.7,5 H 13 Q 14,5 14,6 V 11.5 " +
        "Q 14,12.5 13,12.5 H 3 Q 2,12.5 2,11.5 V 4.5 Q 2,3.5 3,3.5 Z");

    private readonly ImagePlaylistStore store;
    private readonly MediaHistoryStore history;
    private readonly Func<MediaPreferences> getPreferences;
    private readonly MainWindow? main;
    private readonly ListBox playlistList = new();
    private readonly StackPanel imageRows = new();
    private readonly ScrollViewer scroll = new();
    private readonly WrapPanel options = new() { Margin = new Thickness(0, 0, 0, 11) };
    private readonly IReadOnlyList<CustomImageSource> sources;
    private List<OnlineImageGroup> onlineGroups = [];
    private string selectedSource = "";
    private readonly TextBlock heading = new();
    private readonly TextBlock hint = new();
    private readonly WrapPanel actions = new();
    private readonly CheckBox autoAdvance = new();
    private readonly CheckBox shuffle = new();
    private readonly ContentControl intervalHost = new();
    private readonly Button renameButton;
    private readonly Button deleteButton;
    private readonly Dictionary<Guid, BitmapSource> previewCache = [];
    private readonly SemaphoreSlim previewGate = new(2);
    private CancellationTokenSource previewCancellation = new();
    private string selectedKey;
    private bool renderingChoices;
    private bool updatingOptions;
    private int renderVersion;
    private Guid? dragImageId;
    private Point dragStart;

    public ImagePlaylistDialog(ImagePlaylistStore store, MediaHistoryStore history,
        Func<MediaPreferences> getPreferences, MainWindow? main = null, IReadOnlyList<CustomImageSource>? sources = null)
    {
        this.store = store;
        this.history = history;
        this.getPreferences = getPreferences;
        this.main = main;
        this.sources = sources ?? [];
        selectedKey = store.State.ActiveKey;
        Title = "图片播放列表";
        Width = 860;
        Height = 645;
        MinWidth = 720;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Paint("#FFF9FC");

        var root = new Grid { Margin = new Thickness(19) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TextBlock
        {
            Text = "图片播放列表 ✦", FontSize = UiTypography.FromPoints(17.75), FontWeight = FontWeights.SemiBold,
            Foreground = Paint("#51465F"), Margin = new Thickness(0, 0, 0, 14)
        });

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(244) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(13) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var left = new Grid { Background = Paint("#FFFFFF") };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.Children.Add(new TextBlock
        {
            Text = "我的列表", Margin = new Thickness(12, 14, 0, 9),
            Foreground = Paint("#51465F"), FontWeight = FontWeights.SemiBold
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(playlistList, ScrollBarVisibility.Disabled);
        playlistList.BorderThickness = new Thickness(0);
        playlistList.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "MoChiPlaylistItem");
        SetValue(OnlineSourcesExpandedProperty, !store.State.OnlineSourcesCollapsed);
        playlistList.ItemTemplate = CreatePlaylistChoiceTemplate();
        playlistList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right) ||
                Keyboard.Modifiers != ModifierKeys.None) return;
            if (selectedKey == ImagePlaylistStore.Online) SetOnlineSourcesExpanded(e.Key == Key.Right);
            else if (selectedKey == ArtistImagePlaylist.Group || store.IsArtist(selectedKey))
                SetArtistsExpanded(e.Key == Key.Right);
            else return;
            e.Handled = true;
        };
        playlistList.SelectionChanged += (_, _) =>
        {
            if (!renderingChoices && playlistList.SelectedItem is PlaylistChoice choice)
            {
                selectedKey = choice.Key;
                selectedSource = choice.SourceKey;
                RenderRight();
            }
        };
        Grid.SetRow(playlistList, 1);
        left.Children.Add(playlistList);
        var listButtons = new StackPanel { Margin = new Thickness(10, 8, 10, 11) };
        var create = Button("＋ 新建列表", "#E7A8C8", ThemeManager.OnAccent());
        create.Click += (_, _) => CreateList();
        listButtons.Children.Add(create);
        var editButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        renameButton = Button("重命名", "#F6F0FB", Paint("#725D80"));
        renameButton.Width = 88;
        renameButton.Click += (_, _) => RenameList();
        editButtons.Children.Add(renameButton);
        deleteButton = Button("删除列表", "#FFF0F4", Paint("#B6658B"));
        deleteButton.Width = 88;
        deleteButton.Margin = new Thickness(6, 0, 0, 0);
        deleteButton.Click += (_, _) => DeleteList();
        editButtons.Children.Add(deleteButton);
        listButtons.Children.Add(editButtons);
        Grid.SetRow(listButtons, 2);
        left.Children.Add(listButtons);
        var leftCard = Card(left);
        body.Children.Add(leftCard);

        var right = new Grid { Margin = new Thickness(13) };
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = heading });
        heading.FontSize = UiTypography.FromPoints(15.5);
        heading.FontWeight = FontWeights.SemiBold;
        heading.Foreground = Paint("#51465F");
        right.Children.Add(heading);
        hint.Foreground = Paint("#9C8EA4");
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 5, 0, 12);
        Grid.SetRow(hint, 1);
        right.Children.Add(hint);
        autoAdvance.Content = "自动切换";
        autoAdvance.Foreground = Paint("#725D80");
        autoAdvance.VerticalAlignment = VerticalAlignment.Center;
        autoAdvance.VerticalContentAlignment = VerticalAlignment.Center;
        autoAdvance.IsChecked = store.State.AutoAdvance;
        autoAdvance.Checked += (_, _) => SaveOptions();
        autoAdvance.Unchecked += (_, _) => SaveOptions();
        options.Children.Add(autoAdvance);
        shuffle.Content = "随机播放";
        shuffle.Foreground = Paint("#725D80");
        shuffle.VerticalAlignment = VerticalAlignment.Center;
        shuffle.VerticalContentAlignment = VerticalAlignment.Center;
        shuffle.Margin = new Thickness(17, 0, 0, 0);
        shuffle.IsChecked = store.State.Shuffle;
        shuffle.Checked += (_, _) => SaveOptions();
        shuffle.Unchecked += (_, _) => SaveOptions();
        options.Children.Add(shuffle);
        var timing = new StackPanel { Orientation = Orientation.Horizontal };
        timing.Children.Add(new TextBlock { Text = "间隔", Foreground = Paint("#725D80"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(17, 0, 6, 0) });
        timing.Children.Add(intervalHost);
        options.Children.Add(timing);
        Grid.SetRow(options, 2);
        right.Children.Add(options);
        actions.Margin = new Thickness(0, 0, 0, 5);
        Grid.SetRow(actions, 3);
        right.Children.Add(actions);
        scroll.Content = imageRows;
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Grid.SetRow(scroll, 4);
        right.Children.Add(scroll);
        var rightCard = Card(right);
        Grid.SetColumn(rightCard, 2);
        body.Children.Add(rightCard);

        var close = Button("完成", "#E7A8C8", ThemeManager.OnAccent());
        close.IsCancel = true;
        close.Width = 90;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 13, 0, 0);
        close.Click += (_, _) => Close();
        Grid.SetRow(close, 2);
        root.Children.Add(close);
        Content = root;
        Closed += (_, _) => previewCancellation.Cancel();
        RenderChoices();
    }

    private void RenderChoices()
    {
        onlineGroups = OnlineImageGroup.Build(history.Images, sources, store.Artists);
        RenderSidebar();
        RenderRight();
    }

    private void RenderSidebar()
    {
        renderingChoices = true;
        try
        {
            playlistList.Items.Clear();
            if (selectedKey != ImagePlaylistStore.Online || store.State.OnlineSourcesCollapsed ||
                !onlineGroups.Any(g => g.Key == selectedSource))
                selectedSource = "";
            foreach (var group in onlineGroups)
            {
                if (group.Key.Length > 0 && store.State.OnlineSourcesCollapsed) continue;
                playlistList.Items.Add(new PlaylistChoice(ImagePlaylistStore.Online, group.Name,
                    group.Key.Length == 0 ? OnlineIcon : SourceIcon, group.Key, group.Images.Count,
                    group.Key.Length == 0 ? !store.State.OnlineSourcesCollapsed : null));
            }
            playlistList.Items.Add(new PlaylistChoice(ArtistImagePlaylist.Group, ArtistImagePlaylist.GroupName,
                FolderIcon, Expanded: !store.State.ArtistsCollapsed));
            if (!store.State.ArtistsCollapsed)
                foreach (var artist in store.Artists)
                    playlistList.Items.Add(new PlaylistChoice(artist.Key, artist.Name, FolderIcon, Indented: true));
            else if (store.IsArtist(selectedKey))
                selectedKey = ArtistImagePlaylist.Group;
            playlistList.Items.Add(new PlaylistChoice(ImagePlaylistStore.Favorites, "收藏精选", FavoriteIcon));
            foreach (var list in store.State.CustomLists)
                playlistList.Items.Add(new PlaylistChoice(list.Id.ToString("N"), list.Name, FolderIcon));
            var selection = playlistList.Items.Cast<PlaylistChoice>()
                .FirstOrDefault(choice => choice.Key == selectedKey && choice.SourceKey == selectedSource)
                ?? (PlaylistChoice)playlistList.Items[0];
            selectedKey = selection.Key;
            selectedSource = selection.SourceKey;
            playlistList.SelectedItem = selection;
        }
        finally { renderingChoices = false; }
    }

    private void SetArtistsExpanded(bool expanded)
    {
        if (expanded == !store.State.ArtistsCollapsed) return;
        bool restoreFocus = playlistList.IsKeyboardFocusWithin;
        try { store.Change(state => state.ArtistsCollapsed = !expanded); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"画师文件夹状态保存失败：{ex.Message}", "图片播放列表");
            return;
        }
        RenderSidebar();
        RenderRight();
        if (restoreFocus && playlistList.SelectedItem is { } selection)
        {
            playlistList.ScrollIntoView(selection);
            (playlistList.ItemContainerGenerator.ContainerFromItem(selection) as ListBoxItem)?.Focus();
        }
    }

    private void SetOnlineSourcesExpanded(bool expanded)
    {
        if (expanded == (bool)GetValue(OnlineSourcesExpandedProperty)) return;
        try { store.Change(state => state.OnlineSourcesCollapsed = !expanded); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"图源折叠状态保存失败：{ex.Message}", "图片播放列表");
            return;
        }
        bool returnToParent = !expanded && selectedSource.Length > 0;
        bool restoreFocus = playlistList.IsKeyboardFocusWithin;
        SetValue(OnlineSourcesExpandedProperty, expanded);
        RenderSidebar();
        if (returnToParent) RenderRight();
        if (restoreFocus && playlistList.SelectedItem is { } selection)
        {
            playlistList.ScrollIntoView(selection);
            (playlistList.ItemContainerGenerator.ContainerFromItem(selection) as ListBoxItem)?.Focus();
        }
    }

    private void RenderRight()
    {
        if (renameButton is null || deleteButton is null) return;
        previewCancellation.Cancel();
        previewCancellation = new CancellationTokenSource();
        renderVersion++;
        bool wboss = selectedKey == WbossCoverSource.Key;
        var artist = store.Artists.FirstOrDefault(item => item.Key == selectedKey);
        bool artistGroup = selectedKey == ArtistImagePlaylist.Group;
        bool browsingSource = selectedKey == ImagePlaylistStore.Online && selectedSource.Length > 0;
        options.Visibility = browsingSource || artistGroup ? Visibility.Collapsed : Visibility.Visible;
        actions.Visibility = browsingSource ? Visibility.Collapsed : Visibility.Visible;
        hint.Visibility = artistGroup || artist is not null ? Visibility.Collapsed : Visibility.Visible;
        bool custom = selectedKey is not (ImagePlaylistStore.Online or ImagePlaylistStore.Favorites or
            ArtistImagePlaylist.Group) && artist is null;
        renameButton.IsEnabled = custom;
        deleteButton.IsEnabled = custom;
        shuffle.IsEnabled = selectedKey != ImagePlaylistStore.Online && !wboss;
        updatingOptions = true;
        shuffle.IsChecked = wboss || store.State.Shuffle;
        intervalHost.Content = artistGroup ? null : ImageIntervalPicker.Create(this, store, selectedKey);
        updatingOptions = false;
        actions.Children.Clear();
        if (!artistGroup)
        {
            AddAction(selectedKey == store.State.ActiveKey ? "当前播放中" : "设为当前播放", ActivateSelected);
            if (actions.Children[0] is Button activateButton)
                activateButton.IsEnabled = selectedKey != store.State.ActiveKey;
        }
        imageRows.Children.Clear();
        scroll.ScrollToTop();
        var preferences = getPreferences();
        IReadOnlyList<HistoryImage> items;
        string emptyMessage;
        if (artistGroup)
        {
            heading.Text = ArtistImagePlaylist.GroupName;
            hint.Text = "";
            AddAction("＋ 新增画师", CreateArtist);
            foreach (var folder in store.Artists)
            {
                var open = Button($"{folder.Name}  ·  {history.ArtistImages(folder.Key).Count()} 张",
                    "#F6F0FB", Paint("#725D80"));
                open.HorizontalAlignment = HorizontalAlignment.Left;
                open.Margin = new Thickness(0, 0, 0, 8);
                open.Click += (_, _) => OpenArtist(folder.Key);
                imageRows.Children.Add(open);
            }
            return;
        }
        if (selectedKey == ImagePlaylistStore.Online)
        {
            var group = onlineGroups.First(g => g.Key == selectedSource);
            heading.Text = group.Name;
            hint.Text = browsingSource ? "双击图片，可在当前图源内翻页。" : "选择左侧图源可筛选已看过的在线图片。";
            ShowOnlineRows(group.Images);
            EmptyIfNeeded(browsingSource ? "还没有看过这个图源的图片" : "还没有在线图片记录");
            return;
        }
        else if (artist is not null)
        {
            heading.Text = artist.Name;
            hint.Text = "";
            AddAction("导入图片", ImportLocalImages);
            AddAction("＋ 新增画师", CreateArtist);
            ShowOnlineRows(history.ArtistImages(artist.Key).ToList());
            EmptyIfNeeded(wboss ? "设为当前播放后会下载封面，也可以导入图片。" : "还没有作品，点击「导入图片」添加。");
            return;
        }
        else if (selectedKey == ImagePlaylistStore.Favorites)
        {
            heading.Text = "收藏精选";
            hint.Text = "勾选要进入播放列表的收藏图片；取消收藏后，该图会自动从播放中跳过。";
            items = history.PlaylistImages().Where(item => preferences.FavoriteAnime.Any(f =>
                SameAnime(f.MediaId, f.Title, item.MediaId, item.Title))).ToList();
            emptyMessage = "还没有收藏的图片";
        }
        else
        {
            var list = CurrentCustom();
            if (list is null) return;
            heading.Text = list.Name;
            hint.Text = "从历史、收藏或本地添加；按住图片行拖动调整播放顺序。";
            AddAction("从历史添加", () => PickImages(false));
            AddAction("从收藏添加", () => PickImages(true));
            AddAction("导入本地", ImportLocalImages);
            var byId = history.PlaylistImages(list.ImageIds).ToDictionary(item => item.Id);
            items = list.ImageIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            emptyMessage = "列表还是空的，添加几张图片吧";
        }
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            imageRows.Children.Add(selectedKey == ImagePlaylistStore.Favorites
                ? ImageRow(items, i, store.State.FavoriteImageIds.Contains(item.Id),
                    selected => ToggleFavoriteSelection(item.Id, selected))
                : ImageRow(items, i, removable: custom, draggable: custom));
        }
        EmptyIfNeeded(emptyMessage);
    }

    private void ShowOnlineRows(IReadOnlyList<HistoryImage> items)
    {
        const int batchSize = 40;
        int shown = 0;
        var more = new Button { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 6) };
        void Append()
        {
            imageRows.Children.Remove(more);
            int end = Math.Min(shown + batchSize, items.Count);
            while (shown < end)
            {
                imageRows.Children.Add(ImageRow(items, shown));
                shown++;
            }
            if (shown < items.Count)
            {
                more.Content = $"再显示 {Math.Min(batchSize, items.Count - shown)} 张";
                imageRows.Children.Add(more);
            }
        }
        more.Click += (_, _) => Append();
        Append();
    }

    private void EmptyIfNeeded(string message)
    {
        if (imageRows.Children.Count == 0)
            imageRows.Children.Add(new TextBlock
            {
                Text = message, Foreground = Paint("#9C8EA4"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 70, 0, 0)
            });
    }

    private Border ImageRow(IReadOnlyList<HistoryImage> items, int index, bool? chosen = null,
        Action<bool>? select = null, bool removable = false, bool draggable = false)
    {
        var item = items[index];
        var row = new Border
        {
            Background = Paint("#FFFFFF"), BorderBrush = Paint("#F1E7F0"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 8),
            AllowDrop = draggable, Tag = item.Id
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (chosen is not null)
        {
            var check = new CheckBox { IsChecked = chosen.Value, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0) };
            check.Checked += (_, _) => select?.Invoke(true);
            check.Unchecked += (_, _) => select?.Invoke(false);
            grid.Children.Add(check);
        }
        else if (draggable)
            grid.Children.Add(new TextBlock { Text = "⋮⋮", Foreground = Paint("#AA9BB2"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 8, 0),
                Cursor = Cursors.SizeAll });
        var preview = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent };
        PlaylistImageViewer.Attach(preview, this, items, index, i => history.ReadImage(items[i]), main, RenderChoices,
            newestFirst: selectedKey == ImagePlaylistStore.Online,
            onlineSource: selectedKey == ImagePlaylistStore.Online ? selectedSource : null);
        var previewHost = new Border
        {
            Width = 78, Height = 48, CornerRadius = new CornerRadius(8),
            Background = Paint("#F6F0FB"), ClipToBounds = true
        };
        preview.Children.Add(previewHost);
        _ = LoadPreviewAsync(item, previewHost, renderVersion, previewCancellation.Token);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0) };
        labels.Children.Add(new TextBlock { Text = item.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Paint("#51465F"), MaxWidth = 290 });
        if (item.Origin == "local" && item.ArtistKey is null)
            labels.Children.Add(new TextBlock { Text = "本地图片",
                Foreground = Paint("#A99DAF"), FontSize = UiTypography.FromPoints(10.25) });
        preview.Children.Add(labels);
        Grid.SetColumn(preview, 1);
        grid.Children.Add(preview);
        if (removable)
        {
            var remove = Button("移出", "#FFF0F4", Paint("#B6658B"));
            remove.Width = 55;
            remove.Click += (_, _) => Change(() => store.Change(state =>
                CurrentCustom(state)?.ImageIds.Remove(item.Id)), true);
            Grid.SetColumn(remove, 2);
            grid.Children.Add(remove);
        }
        row.Child = grid;
        if (draggable) WireDrag(row, item.Id);
        return row;
    }

    private void WireDrag(Border row, Guid id)
    {
        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            dragImageId = e.ClickCount == 1 ? id : null;
            dragStart = e.GetPosition(row);
        };
        row.PreviewMouseMove += (_, e) =>
        {
            if (dragImageId != id || e.LeftButton != MouseButtonState.Pressed) return;
            Point here = e.GetPosition(row);
            if (Math.Abs(here.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(here.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragImageId = null;
            DragDrop.DoDragDrop(row, new DataObject(typeof(Guid), id), DragDropEffects.Move);
        };
        row.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(typeof(Guid)) ? DragDropEffects.Move : DragDropEffects.None;
            row.BorderBrush = Paint("#E7A8C8");
            e.Handled = true;
        };
        row.DragLeave += (_, _) => row.BorderBrush = Paint("#F1E7F0");
        row.Drop += (_, e) =>
        {
            row.BorderBrush = Paint("#F1E7F0");
            if (e.Data.GetDataPresent(typeof(Guid)) && e.Data.GetData(typeof(Guid)) is Guid from && from != id)
                Change(() => store.Change(state =>
                {
                    var ids = CurrentCustom(state)?.ImageIds;
                    if (ids is null || !ids.Remove(from)) return;
                    int at = ids.IndexOf(id);
                    ids.Insert(at < 0 ? ids.Count : at, from);
                }), true);
            e.Handled = true;
        };
    }

    private void AddAction(string title, Action action)
    {
        var button = Button(title, "#F6F0FB", Paint("#725D80"));
        button.Margin = new Thickness(0, 0, 7, 5);
        button.Click += (_, _) => action();
        actions.Children.Add(button);
    }

    private void ActivateSelected()
    {
        Change(() =>
        {
            store.Select(selectedKey);
            if (store.State.Shuffle && selectedKey is not (ImagePlaylistStore.Online or WbossCoverSource.Key))
                store.RebuildShuffleOrder(store.Items(history, getPreferences()).Select(item => item.Id));
        }, true);
    }

    private void SaveOptions()
    {
        if (updatingOptions) return;
        bool wboss = selectedKey == WbossCoverSource.Key;
        Change(() =>
        {
            store.Change(state =>
            {
                state.AutoAdvance = autoAdvance.IsChecked == true;
                if (wboss) return;
                if (state.Shuffle != (shuffle.IsChecked == true))
                    state.PlayedImageIds.Clear();
                state.Shuffle = shuffle.IsChecked == true;
                state.LastImageChangedAt = DateTimeOffset.UtcNow;
            });
            if (!wboss && shuffle.IsChecked == true)
                store.RebuildShuffleOrder(store.Items(history, getPreferences()).Select(item => item.Id));
        }, false);
    }

    private void ToggleFavoriteSelection(Guid id, bool selected)
    {
        Change(() => store.Change(state =>
        {
            state.FavoriteImageIds.Remove(id);
            if (selected) state.FavoriteImageIds.Add(id);
        }), false);
    }

    private void CreateList()
    {
        var name = NameDialog.Ask(this, "新建播放列表", "我的列表");
        if (name is null) return;
        var created = new CustomImagePlaylist { Name = name };
        Change(() => store.Change(state => state.CustomLists.Add(created)), false);
        selectedKey = created.Id.ToString("N");
        RenderChoices();
    }

    private void CreateArtist()
    {
        var name = NameDialog.Ask(this, "新增画师", "");
        if (name is null) return;
        Change(() =>
        {
            var artist = store.AddArtist(name, history);
            OpenArtist(artist.Key);
        }, false);
    }

    private void OpenArtist(string key)
    {
        selectedKey = key;
        if (store.State.ArtistsCollapsed) SetArtistsExpanded(true);
        else RenderChoices();
    }

    private void RenameList()
    {
        var list = CurrentCustom();
        if (list is null) return;
        var name = NameDialog.Ask(this, "重命名播放列表", list.Name);
        if (name is null) return;
        Change(() => store.Change(state => CurrentCustom(state)!.Name = name), false);
        RenderChoices();
    }

    private void DeleteList()
    {
        var list = CurrentCustom();
        if (list is null) return;
        if (MessageBox.Show($"删除播放列表“{list.Name}”？\n图片历史和收藏不会删除。",
            "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Change(() => store.Change(state =>
        {
            state.CustomLists.RemoveAll(item => item.Id == list.Id);
            if (state.ActiveKey == selectedKey) state.ActiveKey = ImagePlaylistStore.Online;
        }), false);
        selectedKey = ImagePlaylistStore.Online;
        RenderChoices();
    }

    private void PickImages(bool favoritesOnly)
    {
        bool Eligible(HistoryImage item) => !getPreferences().BlockedAnime.Any(blocked =>
            SameAnime(blocked.MediaId, blocked.Title, item.MediaId, item.Title)) &&
            (!favoritesOnly || getPreferences().FavoriteAnime.Any(favorite =>
                SameAnime(favorite.MediaId, favorite.Title, item.MediaId, item.Title)));
        var candidates = (favoritesOnly ? history.PlaylistImages() : history.Images).Where(Eligible).ToList();
        var picker = new PlaylistImagePicker(candidates, history, main, Eligible) { Owner = this };
        if (picker.ShowDialog() != true) return;
        Change(() => store.Change(state =>
        {
            var ids = CurrentCustom(state)?.ImageIds;
            if (ids is null) return;
            foreach (var id in picker.SelectedIds)
                if (!ids.Contains(id)) ids.Add(id);
        }), true);
    }

    private void ImportLocalImages()
    {
        bool artist = store.IsArtist(selectedKey);
        var picker = new OpenFileDialog
        {
            Title = artist ? $"导入 {store.Artists.First(item => item.Key == selectedKey).Name} 的作品" : "导入本地图片",
            Filter = "图片文件|*.jpg;*.jpeg;*.png;*.gif;*.webp|所有文件|*.*",
            Multiselect = true
        };
        if (picker.ShowDialog(this) != true) return;
        int added = 0, failed = 0;
        foreach (string path in picker.FileNames)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length > 20_000_000) throw new InvalidDataException("图片大于 20 MB");
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
                    throw new InvalidDataException("不是有效的图片");
                string title = Path.GetFileNameWithoutExtension(path);
                if (artist) history.ImportArtistImage(selectedKey, title, bytes);
                else
                {
                    var item = history.ImportLocalImage(title, bytes);
                    store.Change(state => CurrentCustom(state)?.ImageIds.Add(item.Id));
                }
                added++;
            }
            catch { failed++; }
        }
        RenderRight();
        MessageBox.Show($"已导入 {added} 张图片" + (failed > 0 ? $"，{failed} 张失败" : "") + "。",
            "MoChi Todo");
    }

    private CustomImagePlaylist? CurrentCustom() => CurrentCustom(store.State);
    private CustomImagePlaylist? CurrentCustom(ImagePlaylistState state) =>
        state.CustomLists.FirstOrDefault(list => list.Id.ToString("N") == selectedKey);

    private void Change(Action action, bool rerender)
    {
        try
        {
            action();
            if (rerender) RenderRight();
        }
        catch (Exception ex) { MessageBox.Show($"播放列表保存失败：{ex.Message}", "MoChi Todo"); }
    }

    private async Task LoadPreviewAsync(HistoryImage item, Border host, int version,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!previewCache.TryGetValue(item.Id, out var bitmap))
            {
                await previewGate.WaitAsync(cancellationToken);
                try
                {
                    if (!previewCache.TryGetValue(item.Id, out bitmap))
                    {
                        bitmap = await Task.Run(() => PreviewSource(history.ReadImage(item)),
                            cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        previewCache[item.Id] = bitmap;
                    }
                }
                finally { previewGate.Release(); }
            }
            if (cancellationToken.IsCancellationRequested || version != renderVersion) return;
            host.Background = Brushes.Transparent;
            host.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
        }
        catch (OperationCanceledException) { }
        catch { /* Keep the placeholder if a history image cannot be read. */ }
    }

    private static BitmapSource PreviewSource(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 180;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static Border Card(UIElement content) => new()
    {
        Child = content, Background = Paint("#FFFFFF"),
        BorderBrush = Paint("#EEE3EF"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16)
    };

    private static Button Button(string title, string background, Brush foreground)
    {
        var button = new Button
        {
            Content = title, Height = 32, Padding = new Thickness(11, 0, 11, 0),
            Background = Paint(background), Foreground = foreground,
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand
        };
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty,
            new TemplateBindingExtension(System.Windows.Controls.Button.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.PaddingProperty,
            new TemplateBindingExtension(System.Windows.Controls.Button.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty,
            HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty,
            VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        var disabled = new Trigger { Property = System.Windows.Controls.Button.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.75));
        template.Triggers.Add(disabled);
        var hovered = new Trigger { Property = System.Windows.Controls.Button.IsMouseOverProperty, Value = true };
        hovered.Setters.Add(new Setter(UIElement.OpacityProperty, 0.82));
        template.Triggers.Add(hovered);
        var pressed = new Trigger { Property = System.Windows.Controls.Button.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.68));
        template.Triggers.Add(pressed);
        button.Template = template;
        return button;
    }

    private static SolidColorBrush Paint(string hex) =>
        ThemeManager.Brush(hex);

    private static bool SameAnime(int firstId, string firstTitle, int secondId, string secondTitle) =>
        firstId != 0 && secondId != 0
            ? firstId == secondId
            : string.Equals(firstTitle, secondTitle, StringComparison.OrdinalIgnoreCase);

    private DataTemplate CreatePlaylistChoiceTemplate()
    {
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetBinding(FrameworkElement.MarginProperty, new Binding(nameof(PlaylistChoice.Indent)));
        var disclosure = new FrameworkElementFactory(typeof(ToggleButton));
        disclosure.SetValue(DockPanel.DockProperty, Dock.Right);
        disclosure.SetResourceReference(StyleProperty, "MoChiPlaylistDisclosure");
        disclosure.SetBinding(VisibilityProperty, new Binding(nameof(PlaylistChoice.DisclosureVisibility)));
        disclosure.SetBinding(ToolTipProperty, new Binding(nameof(PlaylistChoice.DisclosureLabel)));
        disclosure.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,
            new Binding(nameof(PlaylistChoice.DisclosureLabel)));
        disclosure.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(PlaylistChoice.Expanded))
            { Mode = BindingMode.OneWay });
        RoutedEventHandler onToggle = (sender, _) =>
        {
            var toggle = (ToggleButton)sender;
            if (toggle.DataContext is not PlaylistChoice { Expanded: { } expanded } choice ||
                toggle.IsChecked == expanded) return;
            if (choice.Key == ArtistImagePlaylist.Group) SetArtistsExpanded(toggle.IsChecked == true);
            else SetOnlineSourcesExpanded(toggle.IsChecked == true);
        };
        disclosure.AddHandler(ToggleButton.CheckedEvent, onToggle);
        disclosure.AddHandler(ToggleButton.UncheckedEvent, onToggle);
        row.AppendChild(disclosure);
        var count = new FrameworkElementFactory(typeof(TextBlock));
        count.SetValue(DockPanel.DockProperty, Dock.Right);
        count.SetBinding(TextBlock.TextProperty, new Binding(nameof(PlaylistChoice.Count)));
        count.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        count.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 0, 0));
        row.AppendChild(count);
        var icon = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        icon.SetBinding(System.Windows.Shapes.Path.DataProperty, new Binding(nameof(PlaylistChoice.Icon)));
        icon.SetValue(FrameworkElement.WidthProperty, 16.0);
        icon.SetValue(FrameworkElement.HeightProperty, 16.0);
        icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 7, 0));
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Theme_8E719F");
        icon.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.35);
        icon.SetValue(System.Windows.Shapes.Shape.StrokeLineJoinProperty, PenLineJoin.Round);
        row.AppendChild(icon);

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new Binding(nameof(PlaylistChoice.Label)));
        label.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(PlaylistChoice.Label)));
        label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(label);
        return new DataTemplate { VisualTree = row };
    }

    private sealed record PlaylistChoice(string Key, string Label, Geometry Icon, string SourceKey = "", int? Count = null,
        bool? Expanded = null, bool Indented = false)
    {
        public Visibility DisclosureVisibility => Expanded.HasValue ? Visibility.Visible : Visibility.Collapsed;
        public string DisclosureLabel => (Expanded == true ? "收起" : "展开") + Label;
        public Thickness Indent => new(Indented || SourceKey.Length > 0 ? 9 : 0, 0, 0, 0);
        public override string ToString() => Label;
    }
}

internal sealed class PlaylistImagePicker : Window
{
    public List<Guid> SelectedIds { get; } = [];

    public PlaylistImagePicker(List<HistoryImage> images, MediaHistoryStore history, MainWindow? main,
        Func<HistoryImage, bool> eligible)
    {
        Title = "选择图片";
        Width = 620; Height = 560; MinWidth = 500; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeManager.Brush("#FFF9FC");
        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var rows = new StackPanel();
        var choices = new List<(HistoryImage Item, CheckBox Check)>();
        void RefreshChoices()
        {
            foreach (var (item, check) in choices)
            {
                check.IsEnabled = eligible(item);
                if (!check.IsEnabled) check.IsChecked = false;
            }
        }
        for (int index = 0; index < images.Count; index++)
        {
            var item = images[index];
            var check = new CheckBox { Content = item.DisplayTitle, VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeManager.Brush("#51465F"), Margin = new Thickness(10, 0, 0, 0) };
            check.Checked += (_, _) => SelectedIds.Add(item.Id);
            check.Unchecked += (_, _) => SelectedIds.Remove(item.Id);
            choices.Add((item, check));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            FrameworkElement thumbnail;
            try { thumbnail = ImagePlaylistDialogPreview(history.ReadImage(item)); }
            catch { thumbnail = new Border { Width = 85, Height = 50, Background = Brushes.Transparent }; }
            PlaylistImageViewer.Attach(thumbnail, this, images, index, i => history.ReadImage(images[i]), main, RefreshChoices);
            row.Children.Add(thumbnail);
            row.Children.Add(check);
            rows.Children.Add(new Border { Child = row, Background = ThemeManager.Brush("#FFFFFF"),
                Padding = new Thickness(8), CornerRadius = new CornerRadius(10) });
        }
        if (images.Count == 0)
            rows.Children.Add(new TextBlock { Text = "没有可添加的图片", Margin = new Thickness(20, 30, 0, 0) });
        root.Children.Add(new ScrollViewer { Content = rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "取消", Width = 75, Height = 31, Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(cancel);
        var add = new Button { Content = "添加所选", Width = 90, Height = 31,
            Background = ThemeManager.Brush("#E7A8C8"), Foreground = ThemeManager.OnAccent() };
        add.Click += (_, _) => { RefreshChoices(); DialogResult = true; Close(); };
        buttons.Children.Add(add);
        Grid.SetRow(buttons, 1);
        root.Children.Add(buttons);
        Content = root;
    }

    private static Image ImagePlaylistDialogPreview(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 180; bitmap.StreamSource = stream;
        bitmap.EndInit(); bitmap.Freeze();
        return new Image { Source = bitmap, Width = 85, Height = 50, Stretch = Stretch.UniformToFill };
    }
}

internal sealed class NameDialog : Window
{
    private readonly TextBox input = new();
    private NameDialog(string title, string initial, string label, int maxLength, Predicate<string>? validate)
    {
        Title = title; Width = 360; Height = 190; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeManager.Brush("#FFF9FC");
        FontSize = UiTypography.FromPoints(11.75);
        var panel = new StackPanel { Margin = new Thickness(17) };
        panel.Children.Add(new TextBlock { Text = label, Foreground = ThemeManager.Brush("#725D80"),
            Margin = new Thickness(0, 0, 0, 7) });
        input.Text = initial; input.MaxLength = maxLength; input.Height = 36;
        input.Padding = new Thickness(11, 0, 11, 0);
        input.VerticalContentAlignment = VerticalAlignment.Center;
        panel.Children.Add(input);
        var save = new Button { Content = "确定", Width = 74, Height = 30,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0),
            Background = ThemeManager.Brush("#E7A8C8"), Foreground = ThemeManager.OnAccent(),
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            FontWeight = FontWeights.SemiBold, IsDefault = true };
        var body = new FrameworkElementFactory(typeof(Border));
        body.Name = "Body";
        body.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        body.SetValue(Border.BackgroundProperty,
            new TemplateBindingExtension(Button.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        body.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = body };
        var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88, "Body"));
        template.Triggers.Add(hover);
        save.Template = template;
        if (validate is not null)
        {
            void Validate()
            {
                save.IsEnabled = validate(input.Text.Trim());
                save.Opacity = save.IsEnabled ? 1 : 0.55;
            }
            Validate();
            input.TextChanged += (_, _) => Validate();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; }
            };
        }
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            DialogResult = true; Close();
        };
        panel.Children.Add(save);
        Content = panel;
        Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
    }

    public static string? Ask(Window owner, string title, string initial,
        string label = "列表名称", int maxLength = 40, Predicate<string>? validate = null)
    {
        var dialog = new NameDialog(title, initial, label, maxLength, validate) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.input.Text.Trim() : null;
    }
}
