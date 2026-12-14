using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MoChiTodo;

internal static class ImageSourceChoices
{
    private static bool IsScreenshot(ImageSourceOption option) =>
        option.Key is "AnimeHistory" or "AnimationScreencaps" or "AnimeScreens4K";

    internal static void AddOptions(AppSettings state, Action<ImageSourceOption> add,
        Action<ImageSourceOption[]> addScreenshots)
    {
        var options = CustomImageFeed.Options(state).ToArray();
        foreach (var option in options.Where(s => s.CustomId is null && !IsScreenshot(s))
            .OrderBy(s => s.Key != PixivImageSource.Key))
            add(option);
        addScreenshots(options.Where(IsScreenshot).ToArray());
        foreach (var option in options.Where(s => s.CustomId is not null)) add(option);
    }

    internal static StackPanel ScreenshotGroup(FrameworkElement owner, ImageSourceOption[] sources,
        Func<AppSettings> read, Action<Action<AppSettings>> save, Style? checkStyle = null) =>
        SourceGroup(owner, "动画剧照", sources, read, save, checkStyle);

    internal static ImageSourceOption[] ArtistOptions(ImagePlaylistStore? playlists, AppSettings? state) =>
        (playlists?.Artists ?? ArtistImagePlaylist.Builtins).Select(artist =>
            new ImageSourceOption(artist.Key, artist.Name, artist.Name, state?.EnabledArtistSources.Contains(artist.Key) == true,
                Artist: true)).ToArray();

    internal static StackPanel ArtistGroup(FrameworkElement owner, ImageSourceOption[] sources,
        Func<AppSettings> read, Action<Action<AppSettings>> save, Style? checkStyle = null) =>
        SourceGroup(owner, ArtistImagePlaylist.GroupName, sources, read, save, checkStyle);

    private static StackPanel SourceGroup(FrameworkElement owner, string name, ImageSourceOption[] sources,
        Func<AppSettings> read, Action<Action<AppSettings>> save, Style? checkStyle)
    {
        var panel = new StackPanel();
        var header = new DockPanel { LastChildFill = false };
        var children = new StackPanel { Margin = new Thickness(18, 2, 0, 0), Visibility = Visibility.Collapsed };
        var all = Check(name, $"勾选或取消勾选{name}下的图源");
        all.Content = null;
        AutomationProperties.SetName(all, $"勾选{name}");
        var disclosure = new ToggleButton
        {
            Style = (Style)owner.FindResource("MoChiPlaylistDisclosure"),
            Content = name, Width = double.NaN, Height = double.NaN, MinHeight = 27, Margin = new Thickness(0),
            Focusable = true, VerticalAlignment = VerticalAlignment.Center
        };
        disclosure.Checked += (_, _) => UpdateDisclosure();
        disclosure.Unchecked += (_, _) => UpdateDisclosure();
        void UpdateDisclosure()
        {
            bool open = disclosure.IsChecked == true;
            children.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            disclosure.ToolTip = (open ? "收起" : "展开") + name;
            AutomationProperties.SetName(disclosure, (string)disclosure.ToolTip);
        }
        UpdateDisclosure();
        header.Children.Add(all);
        header.Children.Add(disclosure);
        panel.Children.Add(header);
        panel.Children.Add(children);

        bool updatingChecks = false;
        var choices = new CheckBox[sources.Length];
        for (int i = 0; i < sources.Length; i++)
        {
            var source = sources[i];
            var choice = Check(source.Name, source.Detail);
            void SaveChoice(object sender, RoutedEventArgs e)
            {
                if (updatingChecks) return;
                save(state => source.SetEnabled(state, choice.IsChecked == true));
                UpdateChecks();
            }
            choice.Checked += SaveChoice;
            choice.Unchecked += SaveChoice;
            children.Children.Add(choice);
            choices[i] = choice;
        }

        void SaveAll(object sender, RoutedEventArgs e)
        {
            if (updatingChecks) return;
            save(state =>
            {
                bool enable = sources.Any(source => !source.GroupEnabled(state));
                foreach (var source in sources) source.SetEnabled(state, enable);
            });
            UpdateChecks();
        }
        all.Checked += SaveAll;
        all.Unchecked += SaveAll;
        UpdateChecks();
        return panel;

        CheckBox Check(string name, string detail)
        {
            var check = new CheckBox
            {
                Content = name, ToolTip = detail, MinHeight = 27,
                VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            if (checkStyle is not null) check.Style = checkStyle;
            AutomationProperties.SetName(check, name);
            return check;
        }

        void UpdateChecks()
        {
            updatingChecks = true;
            var state = read();
            int enabled = 0;
            for (int i = 0; i < sources.Length; i++)
            {
                bool on = sources[i].GroupEnabled(state);
                choices[i].IsChecked = on;
                if (on) enabled++;
            }
            all.IsChecked = enabled == 0 ? false : enabled == sources.Length ? true : null;
            updatingChecks = false;
        }
    }
}
