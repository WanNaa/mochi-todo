using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MoChiTodo;

public sealed class EditDialog : Window
{
    private readonly TextBox input;
    private readonly DatePicker plannedDateInput;
    private readonly ComboBox repeatInput;
    private readonly TextBox repeatDaysInput;
    private readonly TextBox noteInput;
    private readonly TextBox referenceInput;
    public string ResultText => input.Text.Trim();
    public DateOnly? ResultPlannedDate => plannedDateInput.SelectedDate is DateTime date
        ? DateOnly.FromDateTime(date)
        : ResultRepeatKind == "none" ? null : DateOnly.FromDateTime(DateTime.Today);
    public string ResultRepeatKind => (repeatInput.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
    public int ResultRepeatEveryDays => ResultRepeatKind == "custom" &&
        int.TryParse(repeatDaysInput.Text, out int days) ? days : 1;
    public string ResultNote => noteInput.Text.Trim();
    public string ResultReference => referenceInput.Text.Trim();

    public EditDialog(string text, DateOnly? plannedDate, string repeatKind, int repeatDays,
        string note, string reference)
    {
        Title = "编辑待办";
        Width = 430;
        SizeToContent = SizeToContent.Height;
        DialogLayout.LimitHeight(this);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemeManager.Brush("#FFF9FC");

        var layout = new Grid { Margin = new Thickness(24, 20, 24, 18) };
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var panel = new StackPanel();
        layout.Children.Add(new ScrollViewer
        {
            Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        });
        panel.Children.Add(new TextBlock
        {
            Text = "修改这件小事 ✎",
            FontSize = UiTypography.FromPoints(14.75),
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeManager.Brush("#443A56"),
            Margin = new Thickness(0, 0, 0, 15)
        });
        input = new TextBox
        {
            Text = text,
            MaxLength = 200,
            FontSize = UiTypography.FromPoints(12.5),
            Padding = new Thickness(10, 8, 10, 8),
            BorderBrush = ThemeManager.Brush("#EACFE2"),
            BorderThickness = new Thickness(1)
        };
        panel.Children.Add(input);
        var planRow = new StackPanel { Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 14, 0, 0) };
        plannedDateInput = new DatePicker
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            SelectedDateFormat = DatePickerFormat.Short,
            SelectedDate = plannedDate?.ToDateTime(TimeOnly.MinValue)
        };
        planRow.Children.Add(new Border
        {
            Width = 155, Height = 30, Background = ThemeManager.Brush("#FFFFFF"),
            BorderBrush = ThemeManager.Brush("#E9DDEB"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            ClipToBounds = true, Child = plannedDateInput
        });
        var clearDate = MakeButton("清除日期", Color.FromRgb(245, 237, 247), Color.FromRgb(88, 75, 99));
        clearDate.Width = 80;
        clearDate.Margin = new Thickness(8, 0, 0, 0);
        clearDate.Click += (_, _) => plannedDateInput.SelectedDate = null;
        planRow.Children.Add(clearDate);
        panel.Children.Add(planRow);

        var repeatRow = new StackPanel { Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 12, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        repeatRow.Children.Add(new TextBlock { Text = "重复", VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeManager.Brush("#584B63"),
            Margin = new Thickness(0, 0, 11, 0) });
        repeatInput = new ComboBox { Width = 142, Height = 29, VerticalContentAlignment = VerticalAlignment.Center };
        foreach (var (label, kind) in new[]
        {
            ("不重复", "none"), ("每天", "daily"), ("工作日", "weekdays"),
            ("每周", "weekly"), ("每月", "monthly"), ("每 N 天", "custom")
        }) repeatInput.Items.Add(new ComboBoxItem { Content = label, Tag = kind });
        repeatInput.SelectedItem = repeatInput.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => (string)item.Tag == repeatKind) ?? repeatInput.Items[0];
        repeatRow.Children.Add(repeatInput);
        repeatDaysInput = new TextBox { Width = 50, Height = 29, MaxLength = 3,
            Text = Math.Clamp(repeatDays, 1, 365).ToString(), Margin = new Thickness(8, 0, 0, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(2, 0, 2, 0), TextAlignment = TextAlignment.Center,
            ToolTip = "自定义重复间隔：1–365 天",
            Visibility = repeatKind == "custom" ? Visibility.Visible : Visibility.Collapsed };
        repeatInput.SelectionChanged += (_, _) => repeatDaysInput.Visibility =
            ResultRepeatKind == "custom" ? Visibility.Visible : Visibility.Collapsed;
        repeatRow.Children.Add(repeatDaysInput);
        panel.Children.Add(repeatRow);

        panel.Children.Add(new TextBlock { Text = "备注", Margin = new Thickness(0, 12, 0, 5),
            Foreground = ThemeManager.Brush("#584B63") });
        noteInput = new TextBox
        {
            Text = note, MaxLength = 2000, Height = 76, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(9, 6, 9, 6),
            BorderBrush = ThemeManager.Brush("#EACFE2")
        };
        panel.Children.Add(noteInput);
        panel.Children.Add(new TextBlock { Text = "链接或本地文件路径", Margin = new Thickness(0, 10, 0, 5),
            Foreground = ThemeManager.Brush("#584B63") });
        referenceInput = new TextBox
        {
            Text = reference, MaxLength = 1000, Height = 30,
            Padding = new Thickness(9, 0, 9, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderBrush = ThemeManager.Brush("#EACFE2")
        };
        panel.Children.Add(referenceInput);

        var actions = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 15, 0, 0) };
        var cancel = MakeButton("取消", Color.FromRgb(245, 237, 247), Color.FromRgb(88, 75, 99));
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        cancel.Click += (_, _) => DialogResult = false;
        var save = MakeButton("保存", Color.FromRgb(231, 168, 200), Colors.White);
        save.IsDefault = true;
        save.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        input.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        save.Click += (_, _) => Save();
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        Grid.SetRow(actions, 1);
        layout.Children.Add(actions);
        Content = layout;
        Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
    }

    private void Save()
    {
        if (ResultText.Length == 0) { input.Focus(); return; }
        if (ResultRepeatKind == "custom" &&
            (!int.TryParse(repeatDaysInput.Text, out int days) || days is < 1 or > 365))
        {
            MessageBox.Show(this, "自定义重复间隔请输入 1–365 天。", "MoChi Todo");
            repeatDaysInput.Focus();
            return;
        }
        DialogResult = true;
    }

    private static Button MakeButton(string title, Color background, Color foreground)
    {
        return new Button { Content = title, MinWidth = 70, MinHeight = 32, Padding = new Thickness(10, 4, 10, 4),
            Background = ThemeManager.Brush(background),
            Foreground = foreground == Colors.White ? ThemeManager.OnAccent() : ThemeManager.Brush(foreground),
            Style = (Style)Application.Current.FindResource("MoChiDialogButton") };
    }
}
