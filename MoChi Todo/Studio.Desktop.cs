using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MoChiTodo;

public partial class MainWindow
{
    private readonly Stopwatch clock = new();
    private Guid? focusTarget;
    private string focusTitle = "", focusList = "";
    private int focusMinutes, restMinutes;
    private bool resting;
    private Window? focusWindow, mini, pet;
    private TextBlock? timerLabel, miniLabel;
    private StackPanel? miniList;
    private Button? pause;
    private DateTime lastActive = DateTime.Now;
    private string petStatus = "";
    private readonly TranslateTransform bounce = new();

    private void StartFocus(TodoTask? selected)
    {
        if (focusTarget != null) { ShowFocus(); return; }
        var items = tasks.Where(t => !t.Done && t.TrashedAt == null && t.ArchivedAt == null).ToArray();
        var panel = new StackPanel();
        var pick = Options(items.Select(t => t.Text).Prepend("自由专注").ToArray());
        pick.SelectedIndex = selected == null ? 0 : Array.IndexOf(items, selected) + 1;
        var duration = Options("25", "45", "60", "90"); duration.IsEditable = true;
        var rest = Options("5", "10", "15", "0"); rest.IsEditable = true;
        Field(panel, "专注任务", pick); Field(panel, "专注分钟数（1–360）", duration); Field(panel, "结束后休息（0–60 分钟）", rest);
        while (Form("专注计时", panel))
        {
            if (!int.TryParse(duration.Text, out focusMinutes) || focusMinutes is < 1 or > 360 ||
                !int.TryParse(rest.Text, out restMinutes) || restMinutes is < 0 or > 60)
            { MessageBox.Show("请在范围内输入整数分钟。"); continue; }
            var t = pick.SelectedIndex > 0 ? items[pick.SelectedIndex - 1] : null;
            if (t != null && WaitingOn(t) != null) { MessageBox.Show("请先完成前置任务。"); continue; }
            focusTarget = t?.Id ?? Guid.Empty; focusTitle = t?.Text ?? "自由专注"; focusList = t?.ListName ?? "收件箱";
            resting = false; offsetSeconds = 0; focusId=Guid.NewGuid(); clock.Restart(); CheckpointFocus(); ShowFocus(); break;
        }
    }
    private void ShowFocus()
    {
        if (focusWindow != null) { focusWindow.WindowState = WindowState.Normal; focusWindow.Activate(); return; }
        var body = new StackPanel { Margin = new Thickness(18), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 520 };
        var cover = mediaPreferences.FavoriteAnime.OrderBy(_ => Random.Shared.Next()).FirstOrDefault();
        if (cover != null && !presenting) try { body.Children.Add(new Image { Source = DecodeBanner(cover.ImageData, 960), Height = 165, Stretch = Stretch.Uniform }); } catch (Exception) { }
        var heading = Line(focusTitle, 19); heading.TextAlignment = TextAlignment.Center; body.Children.Add(heading);
        timerLabel = Line("", 42); timerLabel.TextAlignment = TextAlignment.Center; body.Children.Add(timerLabel);
        var quote = mediaPreferences.FavoriteQuotes.OrderBy(_ => Random.Shared.Next()).FirstOrDefault();
        if (quote != null && !presenting) body.Children.Add(Line(quote.Text));
        pause = ToolButton("暂停", () => { if (clock.IsRunning) clock.Stop(); else clock.Start(); CheckpointFocus(); TickFocus(); });
        var buttons = Bar(pause, ToolButton("结束", () => StopFocus()), ToolButton("收起", () => focusWindow?.Close()));
        buttons.HorizontalAlignment = HorizontalAlignment.Center; body.Children.Add(buttons);
        var win = ToolWindow("专注", Scroll(body), 515);
        win.Height = Math.Min(480, SystemParameters.WorkArea.Height * .88);
        win.Closed += (_, _) => { focusWindow = null; timerLabel = null; pause = null; };
        focusWindow = win; TickFocus(); if (focusWindow == win) win.Show();
    }
    private void CommitFocus()
    {
        int seconds = Math.Min((int)clock.Elapsed.TotalSeconds + offsetSeconds, focusMinutes * 60);
        if (!resting && seconds > 0 && focusTarget is { } id)
            SaveStudio(s => { if (!s.Sessions.Any(x=>x.Run==focusId)) s.Sessions.Add(new FocusEntry(id, focusList, DateTimeOffset.Now, seconds){ Run=focusId }); });
        offsetSeconds=0; LocalState.Clear("focus");
    }
    private void StopFocus(bool refresh = true)
    {
        if (focusTarget == null) return;
        clock.Stop(); CommitFocus(); clock.Reset(); focusTarget = null; resting = false;
        focusWindow?.Close();
        if (refresh) { Refresh(); RefreshMini(); }
    }
    private void TickFocus()
    {
        DrawPet();
        if (focusTarget == null) { if (miniLabel != null) miniLabel.Text = "MoChi Todo"; return; }
        int left = (resting ? restMinutes : focusMinutes) * 60 - (int)clock.Elapsed.TotalSeconds - offsetSeconds;
        if (left <= 0)
        {
            if (!presenting && appSettings?.State.IsQuiet(DateTime.Now) != true)
                NotifyStudio(resting ? "休息结束" : "专注完成", resting ? "准备好开始下一轮了吗？" : $"已专注 {focusMinutes} 分钟");
            if (resting || restMinutes == 0) { StopFocus(); return; }
            CommitFocus(); resting = true; clock.Restart(); left = restMinutes * 60; Refresh(); PetJump();
        }
        string label = (resting ? "休息  " : "") + $"{left / 60:00}:{left % 60:00}";
        if (timerLabel != null) timerLabel.Text = label;
        if (miniLabel != null) miniLabel.Text = label + (clock.IsRunning ? "" : "  已暂停");
        if (pause != null) pause.Content = clock.IsRunning ? "暂停" : "继续";
    }
    private Window Floating(string name, double width, double height)
    {
        var w = new Window
        {
            Title = name, Tag = name,
            Width = width,
            Height = height,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = Studio.Pin,
            ShowActivated = false,
            ShowInTaskbar = false,
            Foreground = Ink
        };
        var area = SystemParameters.WorkArea;
        var point = Studio.Places.GetValueOrDefault(name, new Point(area.Right - width - 20, area.Bottom - height - 20));
        w.Left = point.X; w.Top = point.Y;
        w.SourceInitialized += (_,_)=>ClampToScreen(w);
        Point down = default;
        w.MouseLeftButtonDown += (_, e) =>
        {
            down = e.GetPosition(w);
            if (e.ClickCount==2 && w != mini && Studio.PetQuick) { e.Handled = true; OpenQuickAdd(); }
        };
        w.MouseMove += (_, e) =>
        {
            if (e.Handled || e.LeftButton != MouseButtonState.Pressed || Mouse.Captured != null ||
                (e.GetPosition(w)-down).Length < 5) return;
            down = e.GetPosition(w);
            w.BeginAnimation(Window.LeftProperty,null);
            w.DragMove();
            if(w!=mini && !Studio.PetSnap)
            {
                ClampToScreen(w);
                SaveStudio(s => s.Places[name] = new Point(w.Left, w.Top));
                return;
            }
            var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(w).Handle).WorkingArea;
            var start = w.PointFromScreen(new Point(screen.Left, screen.Top));
            var end = w.PointFromScreen(new Point(screen.Right, screen.Bottom));
            if (Math.Abs(start.X) < 22) w.Left += start.X; else if (Math.Abs(end.X - w.Width) < 22) w.Left += end.X - w.Width;
            if (Math.Abs(start.Y) < 22) w.Top += start.Y; else if (Math.Abs(end.Y - w.Height) < 22) w.Top += end.Y - w.Height;
            SaveStudio(s => s.Places[name] = new Point(w.Left, w.Top));
        };
        return w;
    }
    private void ToggleMini()
    {
        SaveStudio(s => s.Mini = mini == null);
        if (mini == null) ShowMini(); else mini.Close();
    }
    private void ShowMini()
    {
        if (mini != null) return;
        var win = mini = Floating("待办小窗", 296, 290);
        win.Opacity = Math.Clamp(Studio.Opacity, .45, 1);
        var dock = new DockPanel();
        miniLabel = Line("MoChi Todo", 15);
        var head = Bar(miniLabel, ToolButton("＋", OpenQuickAdd), ToolButton("专注", () => StartFocus(null)), ToolButton("×", ToggleMini));
        DockTop(dock, head);
        miniList = new StackPanel(); var scroll = Scroll(miniList); dock.Children.Add(scroll);
        win.Content = new Border { Child = dock, Background = Brush("#FFF9FC"), BorderBrush = Pink, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(9, 4, 9, 6) };
        void Resize(bool expanded)
        {
            if (!win.IsVisible) return;
            var area = MonitorArea(win);
            var h = expanded ? 290 : Math.Max(56, head.ActualHeight + 18);
            scroll.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (win.Top + h > area.Bottom && win.Top < area.Bottom && win.Top >= area.Top) win.Top = area.Bottom - h;
            win.Height = h;
        }
        win.MouseEnter += (_, _) => { Resize(true); RefreshMini(); };
        win.MouseLeave += (_, _) => { if (Studio.Fold) Resize(false); };
        win.Closed += (_, _) => { mini = null; miniList = null; miniLabel = null; };
        win.Show(); RefreshMini(); Resize(!Studio.Fold);
        if(presenting)win.Hide();
    }
    private void RefreshMini()
    {
        if (miniList == null) return;
        miniList.Children.Clear();
        foreach (var t in tasks.Where(t => !t.Done && t.ArchivedAt == null && t.TrashedAt == null && (!Studio.OnlyFocus || t.FocusDate == TodayDate)))
        {
            var row = new DockPanel();
            var check = Tick("", false);
            check.Click += (_, _) => { ToggleCompleted(t); RefreshMini(); }; row.Children.Add(check);
            var button = ToolButton("▶", () => StartFocus(t)); DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
            row.Children.Add(Line(t.Text, 14)); miniList.Children.Add(row);
        }
        if (miniList.Children.Count == 0) miniList.Children.Add(Line(Studio.OnlyFocus ? "今天还没有聚焦任务" : "待办都完成了"));
    }
    private void PetJump()
    {
        lastActive = DateTime.Now;
        if (pet == null || Studio.Motion==0 || !Studio.PetReacts) return;
        foreach(var p in companions.Values)p?.Gesture(PetMotion.Jump);
        if (shownPet?.IsPortrait == true) return;
        if (petPlayer != null) { petPlayer.Gesture(PetMotion.Jump); return; }
        bounce.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -19, TimeSpan.FromMilliseconds(200)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }
    private void DrawPet()
    {
        if (pet == null) return;
        string state = resting ? "休息啦" : focusTarget != null ? "专注中" : DateTime.Now - lastActive > TimeSpan.FromMinutes(5) ? "z Z" : "";
        if (petBadge != null)
        {
            UpdatePetStatus(!resting && focusTarget != null && !clock.IsRunning ? "已暂停" : state);
            return;
        }
        if(bubbleUntil>DateTime.Now)state=bubbleText;
        if (state == petStatus && pet.Content != null) return;
        petStatus = state;
        var c = new Canvas { RenderTransform = bounce, LayoutTransform = new ScaleTransform(Studio.PetSize / 100d, Studio.PetSize / 100d) }; pet.Content = c;
        void Place(UIElement el, double x, double y) { Canvas.SetLeft(el, x); Canvas.SetTop(el, y); c.Children.Add(el); }
        void Dot(double x, double y, double w, double h, Brush fill) => Place(new Ellipse { Fill = fill, Width = w, Height = h }, x, y);
        var dark = new SolidColorBrush(Color.FromRgb(73, 45, 65));
        Brush[] fills = [Brushes.LavenderBlush, Brushes.Honeydew, Brushes.LemonChiffon, Brushes.Lavender];
        Dot(12, 39, 92, 72, dark); Dot(14, 41, 88, 68, fills[Math.Clamp(Studio.PetColor, 0, 3)]);
        Dot(23, 82, 14, 7, Brushes.LightPink); Dot(79, 82, 14, 7, Brushes.LightPink);
        foreach (int x in new[] { 35, 75 }) Dot(x, 71, 6, state == "z Z" || Studio.Expression == 1 ? 2 : 9, dark);
        Place(new Path { Data = Geometry.Parse(Studio.Expression == 2 ? "M0,0 Q6,-6 12,0" : "M0,0 Q6,8 12,0"), Stroke = dark, StrokeThickness = 2 }, 52, 84);
        if (focusTarget != null || Studio.Accessory == 2)
        {
            Place(new Path { Data = Geometry.Parse("M0,38 C0,-12 94,-12 94,38"), Stroke = dark, StrokeThickness = 4 }, 11, 35);
            Dot(4, 65, 14, 25, dark); Dot(98, 65, 14, 25, dark);
        }
        else if (Studio.Accessory == 1) { Dot(48, 32, 20, 16, Brushes.Coral); Dot(57, 25, 14, 9, Brushes.SeaGreen); }
        if (state != "") Place(new Border { CornerRadius = new CornerRadius(8), Background = Brush("#FFF9FC"), Child = Line(state, 12) }, 34, 8);
    }
}
