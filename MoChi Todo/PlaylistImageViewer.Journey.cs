using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MoChiTodo;

internal sealed partial class PlaylistImageViewer
{
    private readonly Dictionary<string, string> positions = [];
    private readonly List<string> recent = [];
    private readonly List<string> trail = [];
    private int cursor = -1;
    private bool immersive;
    private WindowStyle savedStyle;
    private WindowState savedState;
    private string GroupKey => imageSet switch
    {
        ViewerImageSet.Artist => "artist/" + artistFolderKey,
        ViewerImageSet.Playlist => "list/" + (main?.ViewerListKey ?? "local"),
        _ => imageSet.ToString()
    };
    private static string Identity(ViewerImage i) => MediaHistoryStore.ViewedImageKey(i.Item);
    private int ResumeIndex()
    {
        var id = positions.GetValueOrDefault(GroupKey) ?? main?.Studio.Positions.GetValueOrDefault(GroupKey);
        int index = pages.FindIndex(i => Identity(i) == id);
        if (index < 0 && imageSet == ViewerImageSet.Unreviewed && main != null)
        {
            string? next = main.Studio.Positions.GetValueOrDefault("Unreviewed.next");
            index = pages.FindIndex(i => Identity(i) == next);
        }
        return index;
    }
    private void TrackImage(string key)
    {
        positions[GroupKey] = key;
        if (imageSet == ViewerImageSet.Unreviewed)
        {
            var neighbor = pages.Skip(currentIndex + 1).Concat(pages.Take(currentIndex).Reverse())
                .FirstOrDefault(p => !reviewStatesBeforeViewing.ContainsKey(Identity(p)) && !IsReviewed(p));
            if (neighbor != null) positions["Unreviewed.next"] = Identity(neighbor);
        }
        journey.Content = main?.Studio.Marks.Contains(key) == true ? "★" : "记录";
        recent.Remove(key); recent.Insert(0, key); if (recent.Count > 50) recent.RemoveAt(50);
        if (cursor >= 0 && trail[cursor] == key) return;
        trail.RemoveRange(cursor + 1, trail.Count - 1 - cursor);
        trail.Add(key); if (trail.Count > 150) trail.RemoveAt(0); cursor = trail.Count - 1;
    }
    private void SaveJourney()
    {
        if (recent.Count == 0 || main?.ImageSourceSettings == null) return;
        main.SaveStudio(s =>
        {
            foreach (var p in positions) s.Positions[p.Key] = p.Value;
            s.Recent = recent.Concat(s.Recent).Distinct().Take(50).ToList();
        });
    }
    private void Go(string id)
    {
        int i = pages.FindIndex(x => Identity(x) == id);
        if (i < 0)
        {
            if (main == null) return;
            libraryImages = main.ViewerLibraryImages().ToArray();
            if (!libraryImages.Concat(playlistImages).Any(x => Identity(x) == id))
            { MessageBox.Show(this, "本地文件已清理或不可用。", "浏览记录"); return; }
            if (allSet.IsChecked == true) RebuildPages(); else allSet.IsChecked = true;
            i = pages.FindIndex(x => Identity(x) == id);
        }
        if (i >= 0) JumpToImage(i);
    }
    private void MoveTrail(int delta)
    {
        if (cursor + delta < 0 || cursor + delta >= trail.Count) return;
        int candidate = cursor + delta;
        if (!pages.Any(p => Identity(p) == trail[candidate]) && main != null && !playlistImages.Concat(main.ViewerLibraryImages()).Any(p => Identity(p) == trail[candidate]))
        { MessageBox.Show(this, "本地文件已清理或不可用。", "浏览记录"); return; }
        cursor = candidate; Go(trail[cursor]);
    }
    private void Bookmark()
    {
        if (currentImage == null || main == null) return;
        var key = Identity(currentImage);
        main.SaveStudio(s => { if (!s.Marks.Remove(key)) s.Marks.Insert(0, key); });
        journey.Content = main.Studio.Marks.Contains(key) ? "★" : "记录";
    }
    private void OpenJourney()
    {
        if (main == null) return;
        var menu = new ContextMenu { PlacementTarget = journey };
        void Entry(ItemsControl host, string text, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => action(); host.Items.Add(item);
        }
        string? last = main.Studio.Positions.GetValueOrDefault(GroupKey);
        int prior = pages.FindIndex(p => Identity(p) == last);
        Entry(menu, prior >= 0 ? $"继续上次的第 {prior + 1} 页" : "继续上次浏览", () => JumpToImage(prior), prior >= 0);
        Entry(menu, "后退", () => MoveTrail(-1), cursor > 0);
        Entry(menu, "前进", () => MoveTrail(1), cursor < trail.Count - 1);
        Entry(menu, currentImage != null && main.Studio.Marks.Contains(Identity(currentImage)) ? "移除书签" : "添加书签", Bookmark, currentImage != null);
        var lookup = pages.Concat(playlistImages).Concat(main.ViewerLibraryImages()).DistinctBy(Identity).ToDictionary(Identity);
        void Group(string title, IEnumerable<string> keys)
        {
            var group = new MenuItem { Header = title };
            foreach (string key in keys)
                if (lookup.TryGetValue(key, out var record))
                    Entry(group, record.Item.DisplayTitle, () => Go(key));
            group.IsEnabled = group.Items.Count > 0; menu.Items.Add(group);
        }
        Group("图片书签", main.Studio.Marks);
        Group("最近浏览", recent.Concat(main.Studio.Recent).Distinct().Take(50));
        Entry(menu, "快捷键设置…", () => main.EditViewerKeys(this));
        menu.IsOpen = true;
    }
    private bool HandleStudioKey(KeyEventArgs e)
    {
        if (main == null) return false;
        string label = StudioKeys.Read(e);
        var id = StudioKeys.Actions.FirstOrDefault(x => main.Studio.Keys.GetValueOrDefault(x.Id, x.Default) == label).Id;
        if (id == null) return false;
        if (e.IsRepeat && id is not ("back" or "forward")) return true;
        void Click(Button button)
        {
            if (button.IsEnabled && button.Visibility == Visibility.Visible)
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        switch (id)
        {
            case "like": Click(like); break;
            case "block": Click(dislike); break;
            case "undo": Click(undoDislike); break;
            case "refresh": Click(refreshButton); break;
            case "mark": if (displayedBytes != null) Bookmark(); break;
            case "back": MoveTrail(-1); break;
            case "forward": MoveTrail(1); break;
            case "save": if (displayedBytes != null) SaveImage_Click(this, new RoutedEventArgs()); break;
            case "search": main.GlobalSearch(this); break;
            case "full":
                if (!immersive)
                {
                    savedStyle = WindowStyle; savedState = WindowState; WindowState = WindowState.Normal;
                    WindowStyle = WindowStyle.None; WindowState = WindowState.Maximized;
                }
                else { WindowState = WindowState.Normal; WindowStyle = savedStyle; WindowState = savedState; }
                immersive = !immersive; break;
        }
        return true;
    }
}
