using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MoChiTodo;

public sealed partial class MediaHistoryStore
{
    internal void MoveToArtist(HistoryImage image, string key)
    {
        if (image.ArtistKey == key) return;
        if (!Images.Contains(image) || image.Origin == WbossCoverSource.Key) throw new InvalidOperationException("仅可移动资料库中的普通图片");
        var folder = CreateArtistFolder(key);
        if (IsLinked(folder)) throw new IOException("文件夹不可用");
        var from = GetImagePath(image); var to = System.IO.Path.Combine(folder, ImageName(image));
        File.Move(from, to);
        try { Persist(() => image.ArtistKey = key); }
        catch { File.Move(to, from); throw; }
    }
}

public partial class MainWindow
{
    private static string PhotoKey(ViewerImage i) => MediaHistoryStore.ViewedImageKey(i.Item);
    private ViewerImage[] GalleryData() => ViewerLibraryImages().Concat(ViewerArtistFolders.SelectMany(f => ViewerArtistImages(f.Key)))
        .DistinctBy(v => (v.Item.MediaId, v.Item.MediaId == 0 ? v.Item.Title.ToUpperInvariant() : "")).ToArray();
    private void Browse(Window owner, ViewerImage[] items, int n)
    {
        if (n >= 0 && n < items.Length)
            PlaylistImageViewer.ShowImages(owner, items.Select(x => x.Item).ToArray(), n, i => items[i].Read(), this);
    }
    internal void GlobalSearch(Window owner)
    {
        var panel = new DockPanel { Margin = new Thickness(14) };
        var input = new TextBox { MinHeight = 34, Margin = new Thickness(0, 0, 0, 10) };
        DockTop(panel, Line("搜索待办、备注、子任务、画师和图片", 16)); DockTop(panel, input);
        var results = new ListBox(); panel.Children.Add(results);
        var win = ToolWindow("全局搜索", panel, 600); win.Owner = owner;
        var photos = GalleryData();
        var actions = new List<Action>();
        void Search()
        {
            var q = input.Text.Trim();
            results.Items.Clear(); actions.Clear();
            bool Matches(string s) => s.Contains(q, StringComparison.OrdinalIgnoreCase);
            foreach (var task in tasks.Where(t => t.TrashedAt == null && (Matches(t.Text) || Matches(t.Note) || t.Subtasks.Any(s => Matches(s.Text)))).Take(100))
            {
                results.Items.Add((task.Done ? "✓  " : "○  ") + task.Text);
                actions.Add(() => { win.Close(); if (owner != this) owner.Close(); RevealReviewedTask(task.Id); });
            }
            foreach (var pic in photos.Where(i => Matches(i.Item.DisplayTitle + " " + i.Item.Title + " " + i.Item.SourcePage)).Take(150))
            {
                results.Items.Add("▧  " + pic.Item.DisplayTitle);
                actions.Add(() => Browse(win, photos, Array.IndexOf(photos, pic)));
            }
            if (actions.Count > 0) results.SelectedIndex = 0;
        }
        void Run() { if (results.SelectedIndex >= 0) actions[results.SelectedIndex](); }
        input.TextChanged += (_, _) => Search(); results.MouseDoubleClick += (_, _) => Run();
        win.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Run(); } else if (e.Key == Key.Escape) win.Close(); else if (e.Key == Key.Down && input.IsKeyboardFocused) results.Focus(); };
        win.Loaded += (_, _) => input.Focus(); Search(); win.ShowDialog();
    }

    private readonly Dictionary<string, BitmapSource> thumbs = [];
    private readonly SemaphoreSlim thumbnailGate = new(3);
    private async Task<BitmapSource?> Thumbnail(ViewerImage picture, CancellationToken token)
    {
        var key = PhotoKey(picture);
        if (thumbs.TryGetValue(key, out var cached)) return cached;
        await thumbnailGate.WaitAsync();
        try
        {
            if (token.IsCancellationRequested) return null;
            var thumb = await Task.Run(() => DecodeBanner(picture.Read(), 340));
            if (thumbs.Count >= (GC.GetGCMemoryInfo().MemoryLoadBytes > GC.GetGCMemoryInfo().HighMemoryLoadThresholdBytes * .85 ? 40 : 160)) thumbs.Remove(thumbs.Keys.First());
            thumbs[key] = thumb; return thumb;
        }
        catch (Exception) { return null; }
        finally { thumbnailGate.Release(); }
    }

    private void Gallery(Window owner)
    {
        var data = GalleryData();
        var dock = new DockPanel { Margin = new Thickness(14) };
        var win = ToolWindow("照片墙", dock, 1120); win.Owner = owner;
        win.Width = Math.Min(win.Width, SystemParameters.WorkArea.Width * .92); win.Height = Math.Min(820, SystemParameters.WorkArea.Height * .88);
        var search = new TextBox { Width = 190, MinHeight = 30 };
        var sets = Options("全部图片", "未审阅", "已审阅", "喜欢", "不喜欢", "图片书签"); sets.Width = 120;
        var sort = Options("最新在前", "最早在前", "按标题", "浏览最多"); sort.Width = 116;
        var size = new Slider { Minimum = 110, Maximum = 330, Value = 190, Width = 140, VerticalAlignment = VerticalAlignment.Center };
        var folders = ViewerArtistFolders.ToArray();
        var folder = Options(folders.Select(f => f.Name).ToArray()); folder.Width = 125;
        var label = Line(""); var selection = new HashSet<string>();
        var sourceNames = data.ToDictionary(PhotoKey, v => ImageSourceName(v.Item.MediaId, v.Item.Title, v.Item.SourcePage, v.Item.CustomFeed, v.Item.ArtistKey ?? v.Item.Origin));
        var feed = Options(sourceNames.Values.Distinct().Order().Prepend("全部图源").ToArray()); feed.Width = 130;
        var view = new Canvas { Background = Brushes.Transparent };
        var scroll = Scroll(view); scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        ViewerImage[] visible = [];
        var boxes = new List<Rect>();
        var rendered = new Dictionary<int, Border>();
        var loads = new CancellationTokenSource();
        var relayout = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        var outline = new Rectangle { Stroke = Pink, Fill = Pink, Opacity = .3, IsHitTestVisible = false };
        Point? anchor = null; HashSet<string> initial = [];
        void Highlight()
        {
            label.Text = $"{visible.Length} 张    已选 {selection.Count}";
            foreach (var (i, card) in rendered) card.BorderBrush = selection.Contains(PhotoKey(visible[i])) ? Pink : Brushes.Transparent;
        }
        async void Mount(int index)
        {
            var entry = visible[index]; var rect = boxes[index];
            var image = new Image { Stretch = Stretch.UniformToFill };
            var title = Line(entry.Item.DisplayTitle, 13); title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis;
            var child = new DockPanel(); DockPanel.SetDock(title, Dock.Bottom); child.Children.Add(title); child.Children.Add(image);
            var tile = new Border { Child = child, CornerRadius = new CornerRadius(9), Background = Brush("#FFFFFF"), BorderThickness = new Thickness(3), Width = rect.Width, Height = rect.Height, ToolTip = entry.Item.DisplayTitle };
            Canvas.SetLeft(tile, rect.X); Canvas.SetTop(tile, rect.Y); view.Children.Add(tile); rendered[index] = tile;
            var token = loads.Token;
            image.Source = await Thumbnail(entry, token);
            if (!token.IsCancellationRequested && image.Source != null) relayout.Start();
        }
        void Draw()
        {
            var zone = new Rect(0, Math.Max(0, scroll.VerticalOffset - 250), Math.Max(1, scroll.ActualWidth), scroll.ViewportHeight + 510);
            foreach (var i in rendered.Keys.Where(i => !boxes[i].IntersectsWith(zone)).ToList()) { view.Children.Remove(rendered[i]); rendered.Remove(i); }
            for (int i = 0; i < boxes.Count; i++) if (boxes[i].IntersectsWith(zone) && !rendered.ContainsKey(i)) Mount(i);
            Highlight();
        }
        var ratios = new Dictionary<string, double>();
        void Layout()
        {
            if (scroll.ViewportWidth <= 0) return;
            double w = scroll.ViewportWidth;
            int columns = Math.Max(1, (int)(w / size.Value)); var heights = new double[columns];
            double width = w / columns - 8;
            boxes.Clear();
            foreach (var v in visible)
            {
                int col = Array.IndexOf(heights, heights.Min());
                double h = width * ratios.GetValueOrDefault(PhotoKey(v), .86) + 36;
                boxes.Add(new Rect(col * (width + 8) + 4, heights[col], Math.Max(1, width), h)); heights[col] += h + 8;
            }
            view.Height = heights.Max();
            foreach (var (i, tile) in rendered)
            {
                var r = boxes[i]; tile.Width = r.Width; tile.Height = r.Height; Canvas.SetLeft(tile, r.X); Canvas.SetTop(tile, r.Y);
            }
            Draw();
        }
        relayout.Tick += (_, _) =>
        {
            relayout.Stop(); if (anchor != null) { relayout.Start(); return; }
            bool changed = false;
            foreach (var (key, img) in thumbs) changed |= ratios.TryAdd(key, Math.Clamp(img.Height / img.Width, .52, 1.65));
            if (changed) Layout();
        };
        bool Match(ViewerImage v)
        {
            var i = v.Item;
            if (!(i.Title + " " + i.DisplayTitle + " " + sourceNames[PhotoKey(v)]).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) ||
                feed.SelectedIndex > 0 && sourceNames[PhotoKey(v)] != (string)feed.SelectedItem) return false;
            var liked = IsFavoriteAnime(i.MediaId, i.Title);
            var blocked = IsBlockedAnime(i.MediaId, i.Title);
            bool reviewed = liked || blocked || HasViewedImage(i);
            return sets.SelectedIndex switch { 1 => !reviewed, 2 => reviewed, 3 => liked, 4 => blocked, 5 => Studio.Marks.Contains(PhotoKey(v)), _ => true };
        }
        void Filter(bool reset = true)
        {
            loads.Cancel(); loads.Dispose(); loads = new();
            rendered.Clear(); view.Children.Clear(); selection.Clear();
            var query = data.Where(Match);
            visible = (sort.SelectedIndex switch
            {
                1 => query.OrderBy(v => v.Item.LastShownAt),
                2 => query.OrderBy(v => v.Item.DisplayTitle),
                3 => query.OrderByDescending(v => v.Item.ShownCount),
                _ => query.OrderByDescending(v => v.Item.LastShownAt)
            }).ToArray();
            if (reset) scroll.ScrollToTop(); Layout(); Highlight();
        }
        async void Batch(int mode)
        {
            var chosen = visible.Where(i => selection.Contains(PhotoKey(i))).ToArray();
            if (chosen.Length == 0 || ImageFeedbackSaving) return;
            if (mode == 1 && MessageBox.Show(win, $"将 {chosen.Length} 张图片标为不喜欢？", "批量屏蔽", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            dock.IsEnabled = false;
            try
            {
                if (mode == 2)
                {
                    if (folder.SelectedIndex < 0 || mediaHistory == null) return;
                    var key = folders[folder.SelectedIndex].Key;
                    foreach (var v in chosen)
                    {
                        if (v.Item.Origin == WbossCoverSource.Key || !mediaHistory.Images.Contains(v.Item))
                            mediaHistory.ImportArtistImage(key, v.Item.DisplayTitle, v.Read(), v.Item.SourcePage);
                        else mediaHistory.MoveToArtist(v.Item, key);
                        sourceNames[PhotoKey(v)] = folders[folder.SelectedIndex].Name;
                    }
                    mediaHistory.ReconcileImageFolders(mediaPreferences.FavoriteAnime.ToArray());
                    UpdateCatalog();
                }
                else
                {
                    if (!CanToggleImageFavorite) return;
                    var edits = await Task.Run(() => chosen.Select(v => (v.Item, Bytes: v.Read())).ToArray());
                    await SaveImageBlockAsync(new PendingBlock(chosen[0].Item.MediaId, chosen[0].Item.Title), prefs =>
                    {
                        foreach (var (i, bytes) in edits)
                        {
                            prefs.FavoriteAnime.RemoveAll(x => SameAnime(i.MediaId, i.Title, x.MediaId, x.Title));
                            prefs.BlockedAnime.RemoveAll(x => SameAnime(i.MediaId, i.Title, x.MediaId, x.Title));
                            if (mode == 0) prefs.FavoriteAnime.Insert(0, new AnimeFavorite { MediaId = i.MediaId, Title = i.Title, ImageData = bytes, SourcePage = i.SourcePage, SavedAt = DateTimeOffset.Now });
                            else prefs.BlockedAnime.Insert(0, new BlockedAnime { MediaId = i.MediaId, Title = i.Title, ImageHash = MediaHistoryStore.ImageHash(bytes) });
                        }
                    });
                }
                Filter(false);
            }
            catch (Exception ex) { MessageBox.Show(win, ex.Message, "批量操作未全部完成"); }
            finally { dock.IsEnabled = true; }
        }
        DockTop(dock, Bar(Line("搜索"), search, sets, feed, sort, Line("尺寸"), size));
        DockTop(dock, Bar(ToolButton("全选", () => { selection.UnionWith(visible.Select(PhotoKey)); Highlight(); }),
            ToolButton("清空选择", () => { selection.Clear(); Highlight(); }), ToolButton("喜欢", () => Batch(0)), ToolButton("不喜欢", () => Batch(1)), folder, ToolButton("移入文件夹", () => Batch(2)), label));
        dock.Children.Add(scroll);
        view.MouseLeftButtonDown += (_, e) =>
        {
            var p = e.GetPosition(view); int index = boxes.FindIndex(r => r.Contains(p));
            if (e.ClickCount == 2 && index >= 0) { Browse(win, visible, index); Filter(false); return; }
            anchor = p; initial = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? [.. selection] : [];
            if (index >= 0) { var id = PhotoKey(visible[index]); if (!selection.Add(id)) selection.Remove(id); } else selection.Clear();
            view.CaptureMouse(); Highlight();
        };
        view.MouseMove += (_, e) =>
        {
            if (anchor is not { } a || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(view); if ((p - a).Length < 5) return;
            var box = new Rect(a, p);
            if (!view.Children.Contains(outline)) { Panel.SetZIndex(outline, 99); view.Children.Add(outline); }
            Canvas.SetLeft(outline, box.X); Canvas.SetTop(outline, box.Y); outline.Width = box.Width; outline.Height = box.Height;
            selection = [.. initial]; for (int i = 0; i < boxes.Count; i++) if (box.IntersectsWith(boxes[i])) selection.Add(PhotoKey(visible[i]));
            Highlight();
        };
        view.MouseLeftButtonUp += (_, _) => view.ReleaseMouseCapture();
        view.LostMouseCapture += (_, _) => { anchor = null; view.Children.Remove(outline); };
        scroll.ScrollChanged += (_, e) => { if (e.ViewportWidthChange != 0) Layout(); else Draw(); };
        size.ValueChanged += (_, _) => Layout(); search.TextChanged += (_, _) => Filter();
        foreach (var picker in new[] { sets, feed, sort }) picker.SelectionChanged += (_, _) => Filter();
        win.Closing += (_, e) => { if (!dock.IsEnabled && !exitRequested) e.Cancel = true; };
        win.Closed += (_, _) => { loads.Cancel(); relayout.Stop(); }; win.Loaded += (_, _) => Filter(); win.ShowDialog();
    }
}
