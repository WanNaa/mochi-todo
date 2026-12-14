using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace MoChiTodo;

internal static class StudioKeys
{
    internal static readonly (string Id, string Label, string Default)[] Actions = [
        ("like","喜欢","F"),("block","不喜欢","D"),("undo","撤销不喜欢","Z"),("refresh","刷新","R"),
        ("mark","图片书签","B"),("back","浏览后退","Alt+Left"),("forward","浏览前进","Alt+Right"),
        ("full","全屏","F11"),("save","另存为","Ctrl+S"),("search","全局搜索","Ctrl+K")];
    internal static string Gesture(Key key, ModifierKeys m) =>
        (m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") +
        (m.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (m.HasFlag(ModifierKeys.Windows) ? "Win+" : "") + key;
    internal static string Read(KeyEventArgs e) => Gesture(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
    internal static bool Match(StudioOptions s, string id, KeyEventArgs e) => Read(e) == s.Keys.GetValueOrDefault(id, Actions.First(a => a.Id == id).Default);
    internal static bool Reserved(string key) => key is "Left" or "Right" or "Home" or "End" or "Escape" or "Enter" or "Return" or "Space" or "Tab" or "Alt+F4" or "Ctrl+F" or "Ctrl+N" or "Ctrl+Y" or "Ctrl+Z" or "Ctrl+D0" or "Ctrl+D1" or "Ctrl+OemPlus" or "Ctrl+OemMinus" or "Ctrl+Add" or "Ctrl+Subtract" or "Ctrl+NumPad0" or "Ctrl+NumPad1" || key.Contains("Win+");
}

public partial class MainWindow
{
    private readonly QuickAddRegistration searchHotkey = new(1960);
    private bool RegisterSearch(bool enabled, string gesture)
    {
        if (hotkeySource is not { IsDisposed: false } src) return !enabled;
        if (!enabled) return searchHotkey.Set(src.Handle, false, 0, 0);
        var parts = gesture.Split('+');
        if (!Enum.TryParse<Key>(parts[^1], out var key) || !Enum.IsDefined(key) || parts.Length < 2) return false;
        uint mods = (parts.Contains("Ctrl") ? 2u : 0u) | (parts.Contains("Alt") ? 1u : 0u) | (parts.Contains("Shift") ? 4u : 0u);
        return mods != 0 && searchHotkey.Set(src.Handle, true, mods, (uint)KeyInterop.VirtualKeyFromKey(key));
    }
    private Canvas? particles;
    private string? sceneId;
    private void StudioSettings() => EditViewerKeys(this);
    internal void EditViewerKeys(Window owner)
    {
        var panel = new StackPanel();
        var pin = Tick("小窗置顶", Studio.Pin); var fold = Tick("悬停展开", Studio.Fold); var only = Tick("只看聚焦", Studio.OnlyFocus);
        panel.Children.Add(Bar(pin, fold, only));
        var opacity = new Slider { Minimum = .45, Maximum = 1, Value = Studio.Opacity, TickFrequency = .05, IsSnapToTickEnabled = true };
        Field(panel, "小窗不透明度", opacity);
        var color = Options("樱粉", "薄荷", "奶黄", "香芋"); color.SelectedIndex = Studio.PetColor;
        var face = Options("微笑", "眯眼", "委屈"); face.SelectedIndex = Studio.Expression;
        var hat = Options("无", "小苹果", "耳机"); hat.SelectedIndex = Studio.Accessory;
        var pets = PetPackage.Discover();
        var selectedPet = PetPackage.Selected(pets, Studio);
        var picker = Options(pets.Select(p => p.Name).ToArray());
        picker.SelectedIndex = Array.IndexOf(pets, selectedPet);
        picker.Width = 175;
        var enabled = Tick("显示桌宠", Studio.Pet);
        Field(panel, "桌宠", Bar(picker, enabled));
        var extras = new StackPanel { Visibility = !selectedPet.HasArtwork ? Visibility.Visible : Visibility.Collapsed };
        Field(extras, "团子颜色", color); Field(extras, "表情", face); Field(extras, "配饰", hat);
        panel.Children.Add(extras);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            selectedPet = pets[picker.SelectedIndex];
            extras.Visibility = !selectedPet.HasArtwork ? Visibility.Visible : Visibility.Collapsed;
            enabled.IsChecked = true;
        };
        var effect = Options("关闭", "花瓣", "萤火虫", "落雪", "随季节"); effect.SelectedIndex = Studio.Effect;
        Field(panel, "飘落效果", effect);
        var season = Tick("按季节切换主题", Studio.Seasons);
        panel.Children.Add(season);
        var options = new Dictionary<string, string> { { "", "保持不变" }, { ImagePlaylistStore.Online, "在线更新" }, { ImagePlaylistStore.Favorites, "收藏精选" } };
        if (imagePlaylists is { } lists)
        {
            foreach (var a in lists.Artists) options[a.Key] = a.Name;
            foreach (var l in lists.State.CustomLists) options[l.Id.ToString("N")] = l.Name;
        }
        var presets = ThemeManager.Presets;
        var rows = new List<(CheckBox Check, ComboBox Hour, ComboBox Theme, ComboBox Playlist)>();
        panel.Children.Add(Line("定时切换", 17));
        for (int i = 0; i < 4; i++)
        {
            var rule = Studio.Scenes.ElementAtOrDefault(i);
            var check = Tick("", rule != null); var hour = Options(Enumerable.Range(0, 24).Select(n => $"{n:00}:00").ToArray());
            hour.SelectedIndex = rule?.Hour ?? new[] { 6, 12, 18, 22 }[i]; hour.Width = 86;
            var theme = Options(presets.Select(t => t.Name).Prepend("默认主题").ToArray());
            theme.SelectedIndex = rule == null ? new[] { 1, 6, 7, 9 }[i] : 1 + Array.FindIndex(presets, p => p.Key == rule.Theme); theme.Width = 132;
            var list = Options(options.Values.ToArray()); list.SelectedIndex = Math.Max(0, options.Keys.ToList().IndexOf(rule?.Playlist ?? "")); list.Width = 130;
            rows.Add((check, hour, theme, list)); panel.Children.Add(Bar(check, hour, theme, list));
        }
        var systemSearch = Tick("在其他应用中也能唤起全局搜索", Studio.SystemSearch);
        panel.Children.Add(systemSearch);
        var keys = StudioKeys.Actions.ToDictionary(x => x.Id, x => Studio.Keys.GetValueOrDefault(x.Id, x.Default));
        var labels = new Dictionary<string, Button>();
        var warn = Line(""); warn.Foreground = Pink;
        panel.Children.Add(Line("快捷键", 17)); panel.Children.Add(warn);
        foreach (var action in StudioKeys.Actions)
        {
            var button = ToolButton(keys[action.Id], () => { }); labels[action.Id] = button;
            button.Click += (_, _) => { button.Focus(); button.Content = "按下组合键…"; };
            button.LostKeyboardFocus += (_, _) => button.Content = keys[action.Id];
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Tab) return;
                e.Handled = true;
                if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin || e.SystemKey is Key.LeftAlt or Key.RightAlt) return;
                var gesture = StudioKeys.Read(e);
                bool conflict = appSettings?.State is { } s && s.QuickAddHotkey && StudioKeys.Gesture(KeyInterop.KeyFromVirtualKey((int)s.HotkeyCode), (ModifierKeys)s.HotkeyModifiers) == gesture;
                if (gesture == "Ctrl+Shift+P" || (StudioKeys.Reserved(gesture) && !(gesture == "Space" && action.Id=="like")) || conflict || keys.Any(x => x.Key != action.Id && x.Value == gesture) || (action.Id == "search" && Keyboard.Modifiers == ModifierKeys.None))
                    warn.Text = "按键已占用或保留。搜索需使用组合键。可试 Ctrl+Shift+K。";
                else { keys[action.Id] = gesture; warn.Text = ""; }
                button.Content = keys[action.Id];
            };
            var title = Line(action.Label); title.Width = 130; panel.Children.Add(Bar(title, button));
        }
        panel.Children.Add(ToolButton("恢复默认快捷键", () => { foreach (var a in StudioKeys.Actions) labels[a.Id].Content = keys[a.Id] = a.Default; }));
        while (Form("桌面、主题与快捷键", panel, owner))
        {
            var scenes = rows.Where(r => r.Check.IsChecked == true).Select(r => new Scene(r.Hour.SelectedIndex, r.Theme.SelectedIndex > 0 ? presets[r.Theme.SelectedIndex - 1].Key : "", options.Keys.ElementAt(r.Playlist.SelectedIndex))).OrderBy(x => x.Hour).ToList();
            if (scenes.DistinctBy(x => x.Hour).Count() != scenes.Count) { MessageBox.Show("定时切换的时间重复了。"); continue; }
            if (!RegisterSearch(systemSearch.IsChecked == true, keys["search"]))
            { MessageBox.Show("搜索快捷键已被其他程序占用，可改用 Ctrl+Shift+K。"); continue; }
            SaveStudio(s =>
            {
                s.SystemSearch = systemSearch.IsChecked == true;
                s.Opacity = opacity.Value; s.Pin = pin.IsChecked == true; s.Fold = fold.IsChecked == true; s.OnlyFocus = only.IsChecked == true;
                s.PetId = selectedPet.Id; s.Pet = enabled.IsChecked == true;
                s.Expression = face.SelectedIndex; s.Accessory = hat.SelectedIndex; s.PetColor = color.SelectedIndex;
                s.Keys = keys; s.Effect = effect.SelectedIndex; s.Seasons = season.IsChecked == true; s.Scenes = scenes;
            });
            if (mini != null) { mini.Close(); ShowMini(); }
            if (!Studio.Pet) pet?.Close();
            else if (pet == null) ShowPet();
            else { pet.Topmost = Studio.PetPin; ApplyPet(selectedPet); }
            sceneId = null; ApplyScene(); break;
        }
    }
    private async void ApplyScene()
    {
        if (appSettings == null) return;
        var now = DateTime.Now;
        int season = now.Month % 12 / 3;
        var scene = Studio.Scenes.LastOrDefault(x => x.Hour <= now.Hour) ?? Studio.Scenes.LastOrDefault();
        var theme = scene?.Theme is { Length: > 0 } key ? key : Studio.Seasons ? new[] { "nord", "sakura", "sea", "amber" }[season] : appSettings.State.ThemeKey;
        string id = $"{now:yyyyMMdd}/{scene}/{theme}/{Studio.Effect}/{appSettings.State.Brightness}";
        if (sceneId != id || ThemeManager.Active.Key != theme)
        {
            sceneId = id;
            ThemeManager.Apply(theme, appSettings.State.Brightness);
            ShowParticles(Studio.Effect == 4 ? new[] { 3, 1, 2, 1 }[season] : Studio.Effect);
            if (scene?.Playlist is { Length: > 0 } target && imagePlaylists is { } store && store.State.ActiveKey != target &&
               (target is ImagePlaylistStore.Online or ImagePlaylistStore.Favorites || store.IsArtist(target) || store.State.CustomLists.Any(x => x.Id.ToString("N") == target)))
            {
                var old = store.State.ActiveKey; bool auto = store.State.AutoAdvance; var interval = store.ActiveIntervalMinutes;
                try { store.Select(target); await ReconcilePlaylistChangesAsync(old, auto, interval); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
        }
        if (Studio.Themes.GetValueOrDefault(TodayDate) != ThemeManager.Active.Key) SaveStudio(s => s.Themes[TodayDate] = ThemeManager.Active.Key);
    }
    private void ShowParticles(int type)
    {
        if (Content is not Panel panel) return;
        if (particles != null) { panel.Children.Remove(particles); particles = null; }
        if (type == 0 || Studio.Motion == 0 || presenting || suspended || WindowState == WindowState.Minimized || !IsVisible) return;
        particles = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        Panel.SetZIndex(particles, 99); Grid.SetRowSpan(particles, 30); Grid.SetColumnSpan(particles, 30); panel.Children.Add(particles);
        for (int i = 0; i < (Studio.Motion == 1 ? 6 : 17); i++)
        {
            var dot = new Ellipse { Width = type == 1 ? 10 : 5, Height = 5, Fill = type == 1 ? Brushes.HotPink : type == 2 ? Brushes.Gold : Brushes.White, Opacity = .43, RenderTransform = new RotateTransform(34) };
            particles.Children.Add(dot);
            double x = Random.Shared.NextDouble() * Math.Max(360, ActualWidth);
            var duration = TimeSpan.FromSeconds(9 + Random.Shared.Next(10));
            dot.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(x, x + 45, duration / 3) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            double h = Math.Max(720, SystemParameters.WorkArea.Height);
            dot.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(type == 2 ? h : -10, type == 2 ? -10 : h, duration) { BeginTime = TimeSpan.FromSeconds(-i), RepeatBehavior = RepeatBehavior.Forever });
        }
    }
}
