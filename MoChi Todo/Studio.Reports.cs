using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MoChiTodo;

public partial class MainWindow
{
    private static DateOnly LocalDay(DateTimeOffset dt) => DateOnly.FromDateTime(dt.LocalDateTime);
    internal static int CompletionStreak(DateOnly today, DateOnly[] days)
    {
        var set = days.ToHashSet();
        int count = 0;
        if (!set.Contains(today)) today = today.AddDays(-1);
        while (set.Contains(today.AddDays(-count))) count++;
        return count;
    }
    private static string ArtistName(HistoryImage i)
    {
        var name = PixivImageSource.SplitCredit(i.DisplayTitle).LinkText;
        return i.DisplayTitle.Contains(" — ") ? name : "";
    }
    private void Reports()
    {
        var now = TodayDate;
        var monday = now.AddDays(-((int)now.DayOfWeek + 6) % 7);
        var start = new DateOnly(now.Year, 1, 1);
        var valid = tasks.Where(t => t.TrashedAt == null).ToArray();
        var done = valid.Where(t => t.Done && t.CompletedAt != null).OrderByDescending(t => t.CompletedAt).ToArray();
        DateOnly Date(TodoTask t) => LocalDay(t.CompletedAt!.Value);
        var days = done.Select(Date).ToArray();
        int streak = CompletionStreak(now, days);
        var week = done.Where(t => Date(t) >= monday && Date(t) <= now).ToArray();
        var weekly = Studio.Sessions.Where(x => LocalDay(x.At) >= monday).ToArray();
        var groups = weekly.GroupBy(x => x.List).OrderByDescending(g => g.Sum(x => x.Seconds)).Select(g => g.Key + "  " + StudioClock.Duration(g.Sum(x => x.Seconds)));
        var delayed = valid.Where(t => !t.Done && t.Postponements?.Count > 0).OrderByDescending(t => t.Postponements!.Count).Take(5).Select(t => $"{t.Text}（{t.Postponements!.Count} 次）").ToArray();
        var mean = week.Where(t => t.CreatedAt <= t.CompletedAt).Select(t => (t.CompletedAt!.Value - t.CreatedAt!.Value).TotalHours).DefaultIfEmpty().Average();
        var summary = $"{monday:M月d日} 至 {now:M月d日}    完成 {week.Length} 项    专注 {StudioClock.Duration(weekly.Sum(x => x.Seconds))}\n" +
            string.Join("\n", week.Select(t => "✓  " + t.Text)) +
            $"\n\n平均完成周期  {mean:0.#} 小时\n" + string.Join("\n", groups) +
            (delayed.Length > 0 ? "\n\n待跟进的延期任务\n" + string.Join("\n", delayed) : "");
        var dock = new DockPanel { Margin = new Thickness(18) };
        var window = ToolWindow("统计、周报与成就", dock, 850);
        DockTop(dock, Bar(Line($"今天 {days.Count(d => d == now)}    本周 {week.Length}    本月 {days.Count(d => d.Month == now.Month && d.Year == now.Year)}    连续 {streak} 天", 18),
            ToolButton("复制周报", () => { try { Clipboard.SetText(summary); } catch (Exception ex) { MessageBox.Show(ex.Message); } })));
        var body = new StackPanel();
        dock.Children.Add(Scroll(body));
        body.Children.Add(Line(now.Year + " 年完成记录", 18));
        var heat = new UniformGrid { Rows = 7, Columns = 54, Height = 105 };
        int first = ((int)start.DayOfWeek + 6) % 7;
        var counts = days.GroupBy(d => d).ToDictionary(g => g.Key, g => g.Count());
        for (int y = 0; y < 7; y++) for (int x = 0; x < 54; x++)
            {
                var d = start.AddDays(x * 7 + y - first);
                int count = counts.GetValueOrDefault(d);
                heat.Children.Add(new Border
                {
                    Margin = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Background = count > 0 ? Pink : Brush("#F4E2EE"),
                    Opacity = d.Year != now.Year || d > now ? 0 : count == 0 ? 1 : Math.Min(1, .35 + count * .15),
                    ToolTip = $"{d:yyyy-MM-dd}  完成 {count} 项"
                });
            }
        body.Children.Add(heat);
        body.Children.Add(Line("本周回顾", 18)); body.Children.Add(Line(summary));
        var fav = mediaPreferences.FavoriteAnime;
        var images = mediaHistory?.Images ?? [];
        var artists = images.Select(ArtistName).Where(x => x != "").Distinct().Count();
        var goals = new[]{("第一次喜欢",fav.Count,1),("千张收藏",fav.Count,1000),("坚持一个月",streak,30),
            ("百小时专注",Studio.Sessions.Sum(x=>x.Seconds)/3600,100),("遇见画师",artists,100)};
        if (goals.Any(g => g.Item2 >= g.Item3 && !Studio.Achieved.ContainsKey(g.Item1)))
            SaveStudio(s => { foreach (var (name, value, goal) in goals) if (value >= goal) s.Achieved.TryAdd(name, now); });
        body.Children.Add(Line("成就", 18));
        var badges = new WrapPanel();
        foreach (var (label, value, goal) in goals)
        {
            var badge = new StackPanel { Width = 135, Margin = new Thickness(5) };
            bool unlocked = Studio.Achieved.TryGetValue(label, out var earned);
            badge.Children.Add(Line(unlocked ? "★ " + label : label, 15));
            if (unlocked) badge.ToolTip = $"达成日期  {earned:yyyy-MM-dd}";
            badge.Children.Add(new ProgressBar { Maximum = goal, Value = unlocked ? goal : Math.Min(goal, value), Foreground = Pink, Height = 5 });
            badge.Children.Add(Line($"{value} / {goal}", 13)); badges.Children.Add(badge);
        }
        body.Children.Add(badges);
        var liked = fav.Where(x => LocalDay(x.SavedAt).Year == now.Year).ToArray();
        var names = liked.Select(f => images.FirstOrDefault(i => i.MediaId == f.MediaId && i.Title == f.Title))
            .OfType<HistoryImage>().Select(ArtistName).Where(x => x != "").GroupBy(x => x).OrderByDescending(g => g.Count()).Take(3).Select(g => $"{g.Key}（{g.Count()}）");
        var themes = Studio.Themes.Where(x => x.Key.Year == now.Year).GroupBy(x => x.Value).OrderByDescending(g => g.Count()).Select(g => ThemeManager.Presets.FirstOrDefault(p => p.Key == g.Key)?.Name + " " + g.Count() + " 天");
        body.Children.Add(Line("年度回顾", 18));
        body.Children.Add(Line($"完成 {days.Count(d => d.Year == now.Year)} 项    专注 {StudioClock.Duration(Studio.Sessions.Where(x => LocalDay(x.At).Year == now.Year).Sum(x => x.Seconds))}    收藏图片 {liked.Length} 张\n常收藏的画师    " + string.Join("、", names.DefaultIfEmpty("暂无记录")) + "\n每日主题    " + string.Join("、", themes.DefaultIfEmpty("暂无记录"))));
        window.ShowDialog();
    }

    private void Postcard()
    {
        var now = TodayDate;
        var random = new Random(now.DayNumber);
        var favorite = mediaPreferences.FavoriteAnime.Where(f => f.ImageData.Length > 0).OrderBy(f => f.Title).OrderBy(_ => random.Next()).FirstOrDefault();
        var quote = mediaPreferences.FavoriteQuotes.OrderBy(_ => random.Next()).FirstOrDefault();
        var panel = new StackPanel { Margin = new Thickness(16) };
        var design = new StackPanel();
        var card = new Border { Width = 640, Background = Brush("#FFF9FC"), Child = design, Padding = new Thickness(20) };
        var window = ToolWindow("每日明信片", Scroll(panel), 730);
        window.Height = Math.Min(820, SystemParameters.WorkArea.Height * .9);
        design.Children.Add(Line($"{DateTime.Today:yyyy年M月d日 dddd}     今天完成 {tasks.Count(t => t.Done && t.TrashedAt == null && t.CompletedAt is { } at && LocalDay(at) == now)} 件小事", 20));
        if (favorite != null)
        {
            try { design.Children.Add(new Image { Source = DecodeBanner(favorite.ImageData, 1800), Stretch = Stretch.Uniform, MaxHeight = 420, Margin = new Thickness(0, 10, 0, 10) }); }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
            var i = mediaHistory?.Images.FirstOrDefault(x => x.MediaId == favorite.MediaId && x.Title == favorite.Title);
            design.Children.Add(Line((i?.DisplayTitle ?? favorite.Title) + "  " + favorite.SourcePage, 13));
        }
        design.Children.Add(Line(quote?.Text ?? currentSaying?.Text ?? "今天也辛苦啦。", 20));
        design.Children.Add(Line(quote?.Source ?? currentSaying?.Source ?? "MoChi Todo", 14));
        panel.Children.Add(new Viewbox { Child = card, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
        void Save()
        {
            var file = new SaveFileDialog { FileName = $"MoChi-{now:yyyy-MM-dd}.png", Filter = "PNG 图片|*.png" };
            if (file.ShowDialog(window) != true) return;
            try
            {
                var bitmap = new RenderTargetBitmap((int)card.ActualWidth * 3, (int)Math.Ceiling(card.ActualHeight * 3), 288, 288, PixelFormats.Pbgra32);
                bitmap.Render(card); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(file.FileName); png.Save(stream);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "保存失败"); }
        }
        panel.Children.Add(Bar(ToolButton("保存明信片…", Save)));
        panel.Children.Add(Line("往年今日", 18));
        bool Past(DateTimeOffset at) => LocalDay(at) is var d && d.Year < now.Year && d.Month == now.Month && d.Day == now.Day;
        var past = tasks.Where(t => t.TrashedAt == null && t.CompletedAt is { } dt && Past(dt)).Select(t => $"{t.CompletedAt!.Value.LocalDateTime:yyyy}    ✓  {t.Text}").ToList();
        var pictures = mediaPreferences.FavoriteAnime.Where(f => Past(f.SavedAt)).ToArray();
        if (past.Count == 0 && pictures.Length == 0) panel.Children.Add(Line("往年这一天还没有完成记录或收藏。"));
        foreach (var t in past) panel.Children.Add(Line(t));
        foreach (var f in pictures) panel.Children.Add(ToolButton($"{f.SavedAt.LocalDateTime:yyyy}    {f.Title}", () => PlaylistImageViewer.ShowImages(window, pictures.Select(x => new HistoryImage { MediaId = x.MediaId, Title = x.Title, SourcePage = x.SourcePage }).ToArray(), Array.IndexOf(pictures, f), i => pictures[i].ImageData, this)));
        window.ShowDialog();
    }
}
