using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MoChiTodo;

public sealed partial class SettingsDialog
{
    private void RenderMedia()
    {
        Heading("图片与一言");
        GroupHeading("图片播放");
        if (playlists is null)
        {
            content.Children.Add(Description("播放列表暂时不可用。"));
        }
        else
        {
            var advance = Check("自动切换图片", playlists.State.AutoAdvance);
            advance.Checked += (_, _) => ChangePlaylist(s => s.AutoAdvance = true);
            advance.Unchecked += (_, _) => ChangePlaylist(s => s.AutoAdvance = false);
            content.Children.Add(advance);
            var imageInterval = ImageIntervalPicker.Create(this, playlists, playlists.State.ActiveKey);
            imageInterval.Width = 150;
            imageInterval.Height = 29;
            content.Children.Add(Row("切换间隔", imageInterval));
            var list = new ComboBox { Height = 29, Width = 150, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
            list.Items.Add(new ComboBoxItem { Content = "在线更新", Tag = ImagePlaylistStore.Online });
            foreach (var artist in playlists.Artists)
                list.Items.Add(new ComboBoxItem { Content = artist.Name, Tag = artist.Key });
            list.Items.Add(new ComboBoxItem { Content = "收藏精选", Tag = ImagePlaylistStore.Favorites });
            foreach (var item in playlists.State.CustomLists)
                list.Items.Add(new ComboBoxItem { Content = item.Name, Tag = item.Id.ToString("N") });
            list.SelectedItem = list.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => (string)item.Tag == playlists.State.ActiveKey);
            list.SelectionChanged += (_, _) =>
            {
                if (!rendering && list.SelectedItem is ComboBoxItem item)
                {
                    try
                    {
                        bool wasWboss = playlists.State.ActiveKey == WbossCoverSource.Key;
                        playlists.Select((string)item.Tag);
                        if (wasWboss || playlists.State.ActiveKey == WbossCoverSource.Key)
                            ShowSection(selectedSection);
                    }
                    catch (Exception ex)
                    {
                        Error($"播放列表切换失败：{ex.Message}");
                        ShowSection(selectedSection);
                    }
                }
            };
            content.Children.Add(Row("当前播放列表", list));
            var manage = Button("管理播放列表…", "#F6F0FB", "#725D80");
            manage.HorizontalAlignment = HorizontalAlignment.Left;
            manage.Margin = new Thickness(0, 0, 0, 8);
            manage.IsEnabled = history is not null;
            manage.Click += (_, _) =>
            {
                if (history is null) return;
                new ImagePlaylistDialog(playlists, history, getPreferences, main, settings.State.CustomImageSources) { Owner = this }.ShowDialog();
                ShowSection(selectedSection);
            };
            content.Children.Add(manage);
        }

        var add = Button("＋ 添加图源", "#E7A8C8", "#FFFFFF");
        add.Click += (_, _) => EditSource(null);
        GroupHeading("在线图源", add);
        FillSources(content);
        if(main!=null)
        {
            var more=Button("图源偏好与离线图片…", "#F6F0FB", "#725D80");
            more.HorizontalAlignment=HorizontalAlignment.Left;
            more.Click+=(_,_)=>main.SourceOptions(this);
            content.Children.Add(more);
        }

        GroupHeading("每日一言");
        var quote = Check("自动更新一言", settings.State.QuoteAutoUpdate);
        var interval = IntervalChoice(settings.State.QuoteIntervalMinutes,
            minutes => ChangeSettings(s => s.QuoteIntervalMinutes = minutes));
        interval.IsEnabled = settings.State.QuoteAutoUpdate;
        quote.Click += (_, _) =>
        {
            ChangeSettings(s => s.QuoteAutoUpdate = quote.IsChecked == true);
            interval.IsEnabled = settings.State.QuoteAutoUpdate;
        };
        content.Children.Add(quote);
        content.Children.Add(Row("更新间隔", interval));
    }

    private void FillSources(StackPanel rows)
    {
        ImageSourceChoices.AddOptions(settings.State, source =>
            SourceRow(rows, source.DisplayName, source.Key == "AniList" ? source.Name : source.Detail, source.Enabled,
                enabled => ChangeSettings(s => source.SetEnabled(s, enabled)), source.CustomId),
            screenshots =>
            {
                var group = ImageSourceChoices.ScreenshotGroup(this, screenshots, () => settings.State,
                    change => ChangeSettings(change));
                group.Margin = new Thickness(0, -3, 0, 12);
                rows.Children.Add(group);
            });
        var artists = ImageSourceChoices.ArtistGroup(this, ImageSourceChoices.ArtistOptions(playlists, settings.State),
            () => settings.State, change => ChangeSettings(change));
        artists.Margin = new Thickness(0, -3, 0, 12);
        rows.Children.Add(artists);
    }

    private void SourceRow(StackPanel rows, string name, string detail, bool enabled, Action<bool> toggle, Guid? id = null)
    {
        var grid = new Grid { Margin = new Thickness(0,0,0,12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = name, Margin = new Thickness(0,0,8,0),
            FontWeight = FontWeights.SemiBold, Foreground = Paint("#51465F"), TextTrimming = TextTrimming.CharacterEllipsis };
        var check = new CheckBox { Content = label, IsChecked = enabled, VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, ToolTip = name + " · " + detail };
        System.Windows.Automation.AutomationProperties.SetName(check, name);
        check.Click += (_, _) => toggle(check.IsChecked == true);
        grid.Children.Add(check);
        if (id is {} key)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var edit = Button("编辑", "#F6F0FB", "#725D80");
            var remove = Button("移除", "#F9E9F2", "#B6658B");
            edit.Padding = remove.Padding = new Thickness(8,5,8,5);
            remove.Margin = new Thickness(5,0,0,0);
            edit.Click += (_, _) => EditSource(key);
            remove.Click += (_, _) =>
            {
                if (MessageBox.Show(this, $"移除图源“{name}”？已经保存的图片仍可查看。", "移除图源",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                ChangeSettings(s => s.CustomImageSources.RemoveAll(v => v.Id == key)); ShowSection(2);
            };
            actions.Children.Add(edit); actions.Children.Add(remove); Grid.SetColumn(actions,1); grid.Children.Add(actions);
        }
        rows.Children.Add(grid);
    }

    private void EditSource(Guid? id)
    {
        var previous = settings.State.CustomImageSources.FirstOrDefault(s => s.Id == id);
        var editor = new ImageSourceDialog(previous, settings) { Owner = this };
        if (editor.ShowDialog() == true) ShowSection(2);
    }
}
