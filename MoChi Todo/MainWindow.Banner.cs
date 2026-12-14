using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MoChiTodo;

public partial class MainWindow
{
    private static readonly string[] HorizontalPositions = ["靠左", "居中", "靠右"];
    private static readonly string[] VerticalPositions = ["靠上", "居中", "靠下"];
    private static readonly (string Key, string Label, Stretch Stretch)[] BannerModes =
    [
        ("crop", "裁剪", Stretch.UniformToFill), ("fit", "自适应", Stretch.Uniform),
        ("stretch", "拉伸", Stretch.Fill), ("original", "原尺寸", Stretch.None)
    ];
    private ImageCrop unsavedFrame = new();
    private string sessionBannerMode = "crop";

    private ImageCrop FrameFor(Guid? id) => id is { } key && imagePlaylists is not null
        ? imagePlaylists.State.CropPositions.GetValueOrDefault(key) ?? new ImageCrop()
        : unsavedFrame;

    private static int Position(int saved) => saved is 0 or 2 ? saved : 1;
    private int BannerModeIndex => Math.Max(0, Array.FindIndex(BannerModes,
        mode => mode.Key == (imagePlaylists?.State.BannerMode ?? sessionBannerMode)));

    private void SetBannerMode(int index) => UpdateFrame(() =>
    {
        string mode = BannerModes[index].Key;
        if (imagePlaylists is not null) imagePlaylists.Change(state => state.BannerMode = mode);
        else sessionBannerMode = mode;
    });

    private void ChangeFrame(Action<ImageCrop> edit) => UpdateFrame(() =>
    {
        if (currentImageHistoryId is { } id && imagePlaylists is not null)
            imagePlaylists.Change(state =>
            {
                var frame = state.CropPositions.GetValueOrDefault(id) ?? new ImageCrop();
                edit(frame);
                state.CropPositions[id] = frame;
            });
        else edit(unsavedFrame);
    });

    private void UpdateFrame(Action save)
    {
        if (currentAnime is null) return;
        try
        {
            save();
            ApplyCrop();
        }
        catch (Exception ex) { MessageBox.Show(this, $"画面设置保存失败：{ex.Message}", "MoChi Todo"); }
    }

    private void ApplyCrop()
    {
        if (AnimeImage.Fill is ImageBrush brush) ApplyCropToBrush(brush, currentImageHistoryId);
    }

    private void ApplyCropToBrush(ImageBrush brush, Guid? imageId)
    {
        var frame = FrameFor(imageId);
        brush.Stretch = BannerModes[BannerModeIndex].Stretch;
        brush.AlignmentX = (AlignmentX)Position(frame.Horizontal);
        brush.AlignmentY = (AlignmentY)Position(frame.Vertical);
        PositionSubject(brush,frame);
    }

    private void UpdateBannerSource(HistoryImage? item)
    {
        string label = currentAnime is { } anime
            ? ImageSourceName(anime.MediaId, anime.Title, anime.SourcePage, anime.CustomFeed ?? item?.CustomFeed,
                anime.ArtistKey ?? item?.ArtistKey ?? item?.Origin)
            : "图源";
        BannerSourceButton.IsEnabled = appSettings != null;
        BannerSourceName.Text = label;
        AutomationProperties.SetName(BannerSourceButton, currentAnime == null ? "选择在线图源" : $"当前图源：{label}，选择在线图源");
    }

    internal string ImageSourceName(int mediaId, string title, string page, ImageFeedCredit? feed, string? origin)
    {
        if (imagePlaylists?.Artists.FirstOrDefault(artist => artist.Key == origin) is { } artist)
            return artist.Name;
        if (origin == WbossCoverSource.Key || (mediaId < 0 && WbossCoverSource.Find(page) != null))
            return WbossCoverSource.Name;
        if (origin == "local" || (mediaId < 0 && string.IsNullOrWhiteSpace(page))) return "本地图片";
        return OnlineImageGroup.Identify(mediaId, title, page, feed, appSettings?.State.CustomImageSources ?? []).Name;
    }

    internal AppSettingsStore? ImageSourceSettings => appSettings;
    internal ImageSourceOption[] ArtistSourceOptions() => ImageSourceChoices.ArtistOptions(imagePlaylists, appSettings?.State);
    internal string? ArtistSourceName(string? key) => imagePlaylists?.Artists.FirstOrDefault(artist => artist.Key == key)?.Name;

    internal bool SetImageSourceEnabled(Window owner, ImageSourceOption source, bool enabled)
    {
        if (appSettings is not { } settings) return source.Enabled;
        ChangeImageSourceSettings(owner, state => source.SetEnabled(state, enabled));
        return CustomImageFeed.Options(settings.State).Any(s => s.Key == source.Key && s.Enabled);
    }

    internal void ChangeImageSourceSettings(Window owner, Action<AppSettings> change)
    {
        if (appSettings is not { } settings) return;
        try
        {
            settings.Change(change);
            UpdateMediaButtons();
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, $"图源设置保存失败：{ex.Message}", "在线图源");
        }
    }

    internal bool EditImageSource(Window owner, CustomImageSource? source)
    {
        if (appSettings is not { } settings ||
            new ImageSourceDialog(source, settings) { Owner = owner }.ShowDialog() != true) return false;
        UpdateMediaButtons();
        return true;
    }

    private void BannerSource_Click(object sender, RoutedEventArgs e) => OpenBannerSources();

    private void BannerSource_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        OpenBannerSources();
    }

    private void OpenBannerSources()
    {
        if (appSettings is not { } settings) return;
        var menu = BannerSourceButton.ContextMenu!;
        menu.PlacementTarget = BannerSourceButton;
        menu.CustomPopupPlacementCallback = (popup, target, _) =>
        [
            new CustomPopupPlacement(new Point(target.Width - popup.Width, target.Height + 4), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(target.Width - popup.Width, -popup.Height - 4), PopupPrimaryAxis.Horizontal)
        ];
        menu.Items.Clear();
        ImageSourceChoices.AddOptions(settings.State, source =>
        {
            var option = new MenuItem
            {
                Style = (Style)menu.FindResource("SourceMenuChoice"),
                Header = new TextBlock { Text = source.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 235 },
                ToolTip = source.Name,
                IsCheckable = true, IsChecked = source.Enabled, StaysOpenOnClick = true
            };
            AutomationProperties.SetName(option, source.DisplayName);
            option.Click += (_, _) => option.IsChecked = SetImageSourceEnabled(this, source, option.IsChecked);
            menu.Items.Add(option);
        }, screenshots =>
        {
            var group = ImageSourceChoices.ScreenshotGroup(this, screenshots, () => settings.State,
                change => ChangeImageSourceSettings(this, change), (Style)FindResource("MoChiSourceCheck"));
            group.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => e.Handled = true));
            menu.Items.Add(new MenuItem { Header = group, StaysOpenOnClick = true,
                Style = (Style)menu.FindResource("SourceMenuGroup") });
        });
        var artists = ImageSourceChoices.ArtistGroup(this, ArtistSourceOptions(), () => settings.State,
            change => ChangeImageSourceSettings(this, change), (Style)FindResource("MoChiSourceCheck"));
        artists.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => e.Handled = true));
        menu.Items.Add(new MenuItem { Header = artists, StaysOpenOnClick = true,
            Style = (Style)menu.FindResource("SourceMenuGroup") });
        menu.Items.Add(new Separator { Style = (Style)menu.FindResource("SourceMenuDivider") });
        void Edit(CustomImageSource? source)
        {
            menu.IsOpen = false;
            EditImageSource(this, source);
        }
        var actionStyle = (Style)menu.FindResource("SourceMenuRow");
        var add = new MenuItem
        {
            Header = "添加图源", Style = actionStyle,
            Icon = new TextBlock { Text = "+", Width = 13, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left }
        };
        add.Click += (_, _) => Edit(null);
        menu.Items.Add(add);
        if (settings.State.CustomImageSources.Count > 0)
        {
            var edit = new MenuItem { Header = "编辑自定义图源", Style = actionStyle };
            foreach (var source in settings.State.CustomImageSources)
            {
                var item = new MenuItem { Header = source.Name };
                item.Click += (_, _) => Edit(source);
                edit.Items.Add(item);
            }
            menu.Items.Add(edit);
        }
        menu.IsOpen = true;
    }

    private void AnimeBanner_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = AnimeBanner.ContextMenu!;
        menu.Items.Clear();
        bool canUndo = lastDislike?.Anime is not null;
        if (canUndo) AddMenuAction(menu, "撤销上次不喜欢", async () => await UndoImageDislikeAsync());
        if (currentAnime is null)
        {
            e.Handled = !canUndo;
            return;
        }
        if (canUndo) menu.Items.Add(new Separator());
        var frame = FrameFor(currentImageHistoryId);
        int mode = BannerModeIndex;
        bool canAlign = BannerModes[mode].Stretch != Stretch.Fill;
        void AddChoices(string header, IReadOnlyList<string> labels, int selected, Action<int> choose, bool enabled = true)
        {
            var group = new MenuItem { Header = header, IsEnabled = enabled };
            for (int i = 0; i < labels.Count; i++)
            {
                int index = i;
                var option = new MenuItem { Header = labels[i], IsCheckable = true, IsChecked = i == selected };
                option.Click += (_, _) => choose(index);
                group.Items.Add(option);
            }
            menu.Items.Add(group);
        }
        AddChoices("横向画面位置", HorizontalPositions, Position(frame.Horizontal), i => ChangeFrame(f => { f.AnchorX=null; f.Horizontal = i; }), canAlign);
        AddChoices("纵向画面位置", VerticalPositions, Position(frame.Vertical), i => ChangeFrame(f => { f.AnchorY=null; f.Vertical = i; }), canAlign);
        AddChoices("画面显示模式", BannerModes.Select(m => m.Label).ToArray(), mode, i => { if(composing) ToggleComposition(); SetBannerMode(i); });
        AddMenuAction(menu, composing?"结束构图":"拖动构图（双击重置）", ToggleComposition);
        AddMenuAction(menu, "重置构图", ResetComposition);
        AddMenuAction(menu, Studio.SmartCrop?"关闭智能裁剪":"开启智能裁剪",()=>{ SaveStudio(s=>s.SmartCrop=!s.SmartCrop); if(Studio.SmartCrop)SetBannerMode(0); ApplyCrop(); });
    }

    private void AnimeBanner_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (PressComposition(e)) return;
        if (e.ClickCount != 2 || currentAnime is null ||
            (e.OriginalSource != AnimeImage && e.OriginalSource != AnimeBanner)) return;
        e.Handled = true;
        OpenBannerPreview();
    }

    private void AnimeBanner_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.IsRepeat || !AnimeBanner.IsKeyboardFocused) return;
        e.Handled = true;
        OpenBannerPreview();
    }

    private void OpenBannerPreview()
    {
        if (currentAnime is not { } shown) return;
        var items = ActiveImages();
        int index = items.FindIndex(item => item.Id == currentImageHistoryId);
        if (index < 0)
        {
            // A cached banner can still be viewed when its history entry is unavailable.
            index = imagePlaylists?.State.ActiveKey == ImagePlaylistStore.Online ? items.Count : 0;
            items.Insert(index, BannerHistoryItem(shown));
        }
        PlaylistImageViewer.ShowImages(this, items, index,
            i => i == index ? shown.ImageData : mediaHistory!.ReadImage(items[i]), this,
            afterDislike => RefreshPreviewImageAsync(afterDislike: afterDislike));
    }

    private HistoryImage BannerHistoryItem(AnimeCache shown) => new()
    {
        Id = currentImageHistoryId ?? Guid.NewGuid(), MediaId = shown.MediaId, Title = shown.Title,
        ChineseTitle = shown.CustomCaption ?? AnimeDisplayTitle(shown.MediaId, shown.Title), SourcePage = shown.SourcePage,
        CustomFeed = shown.CustomFeed, ArtistKey = shown.ArtistKey
    };

    internal bool CanRefreshOnlinePreview(string sourceKey) =>
        imagePlaylists?.State.ActiveKey is null or ImagePlaylistStore.Online &&
        (sourceKey.Length == 0 || CustomImageFeed.Options(appSettings?.State).Concat(ArtistSourceOptions())
            .Any(s => s.Key == sourceKey));

    internal async Task<ViewerImageRefresh> RefreshPreviewImageAsync(string? sourceKey = null, bool afterDislike = false)
    {
        if (sourceKey is not null && !CanRefreshOnlinePreview(sourceKey))
            return new(null, "当前播放列表无法使用该在线图源");
        if (await RefreshAnimeAsync(sourceKey, afterDislike) is { } error) return new(null, error);
        if (currentAnime is not { } shown || IsBlockedImage(shown)) return new(null, NoOtherImages);
        var item = ActiveImages().FirstOrDefault(entry => entry.Id == currentImageHistoryId);
        return new(new ViewerImage(item ?? BannerHistoryItem(shown), () => shown.ImageData), null);
    }
}
