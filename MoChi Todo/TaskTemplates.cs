using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MoChiTodo;

public sealed class TaskTemplate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Subtasks { get; set; } = [];
    public override string ToString() => Name;
}

public sealed class TaskTemplateStore
{
    private readonly string path;
    public List<TaskTemplate> Templates { get; private set; }

    public TaskTemplateStore(string? storageRoot = null)
    {
        string root = storageRoot ?? StoragePaths.Root;
        path = Path.Combine(root, "task-templates.json");
        Templates = File.Exists(path)
            ? JsonSerializer.Deserialize<List<TaskTemplate>>(File.ReadAllText(path))
                ?? throw new InvalidDataException("模板数据为空")
            : [];
        foreach (var template in Templates) template.Subtasks ??= [];
    }

    public void Change(Action<List<TaskTemplate>> change)
    {
        var before = JsonSerializer.Serialize(Templates);
        change(Templates);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(Templates));
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch
        {
            Templates = JsonSerializer.Deserialize<List<TaskTemplate>>(before)!;
            throw;
        }
    }
}

public sealed class TaskTemplateDialog : Window
{
    private readonly TaskTemplateStore store;
    private readonly ListBox list = new();
    private readonly TextBox name = new();
    private readonly TextBox title = new();
    private readonly TextBox subtasks = new();
    private Guid? selectedId;
    public TaskTemplate? SelectedTemplate { get; private set; }

    public TaskTemplateDialog(TaskTemplateStore store)
    {
        this.store = store;
        Title = "任务模板";
        Width = 690; Height = 470; MinWidth = 600; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Paint("#FFF9FC");

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TextBlock { Text = "任务模板 ✦", FontSize = UiTypography.FromPoints(17.75),
            FontWeight = FontWeights.SemiBold, Foreground = Paint("#51465F"),
            Margin = new Thickness(0, 0, 0, 13) });

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1); root.Children.Add(body);
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        list.BorderThickness = new Thickness(0);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not TaskTemplate selected) return;
            selectedId = selected.Id;
            name.Text = selected.Name;
            title.Text = selected.Title;
            subtasks.Text = string.Join(Environment.NewLine, selected.Subtasks);
        };
        left.Children.Add(list);
        var create = Button("＋ 新建模板", "#E7A8C8", ThemeManager.OnAccent());
        create.Margin = new Thickness(10);
        create.Click += (_, _) =>
        {
            list.SelectedItem = null; selectedId = null;
            name.Clear(); title.Clear(); subtasks.Clear(); name.Focus();
        };
        Grid.SetRow(create, 1); left.Children.Add(create);
        body.Children.Add(Card(left));

        var right = new DockPanel { Margin = new Thickness(16) };
        var fields = new StackPanel();
        DockPanel.SetDock(fields, Dock.Top);
        right.Children.Add(fields);
        fields.Children.Add(Label("模板名称"));
        name.MaxLength = 60; name.Height = 30; name.Margin = new Thickness(0, 4, 0, 11);
        fields.Children.Add(name);
        fields.Children.Add(Label("新任务标题"));
        title.MaxLength = 200; title.Height = 30; title.Margin = new Thickness(0, 4, 0, 11);
        fields.Children.Add(title);
        fields.Children.Add(Label("子任务（每行一项）"));
        subtasks.AcceptsReturn = true; subtasks.TextWrapping = TextWrapping.Wrap;
        subtasks.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        subtasks.MaxLength = 3000;
        subtasks.Margin = new Thickness(0, 4, 0, 0);
        right.Children.Add(subtasks);
        var rightCard = Card(right); Grid.SetColumn(rightCard, 2); body.Children.Add(rightCard);

        var actions = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 13, 0, 0) };
        var delete = Button("删除模板", "#FFF0F4", Paint("#B6658B"));
        delete.Click += (_, _) => Delete();
        var save = Button("保存", "#F6F0FB", Paint("#725D80"));
        save.Margin = new Thickness(8, 0, 0, 0);
        save.Click += (_, _) => Save();
        var use = Button("用此模板新建", "#E7A8C8", ThemeManager.OnAccent());
        use.Margin = new Thickness(8, 0, 0, 0);
        use.Click += (_, _) =>
        {
            if (!Save()) return;
            SelectedTemplate = store.Templates.First(item => item.Id == selectedId);
            DialogResult = true;
        };
        actions.Children.Add(delete); actions.Children.Add(save); actions.Children.Add(use);
        Grid.SetRow(actions, 2); root.Children.Add(actions);
        Content = root;
        Render();
    }

    private bool Save()
    {
        string templateName = name.Text.Trim(), taskTitle = title.Text.Trim();
        if (templateName.Length == 0 || taskTitle.Length == 0)
        {
            MessageBox.Show("请填写模板名称和新任务标题。", "MoChi Todo");
            return false;
        }
        var children = subtasks.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim()).Where(item => item.Length > 0)
            .Select(item => item[..Math.Min(item.Length, 120)]).Take(30).ToList();
        Guid id = selectedId ?? Guid.NewGuid();
        try
        {
            store.Change(items =>
            {
                var existing = items.FirstOrDefault(item => item.Id == id);
                if (existing is null) items.Add(new TaskTemplate
                { Id = id, Name = templateName, Title = taskTitle, Subtasks = children });
                else { existing.Name = templateName; existing.Title = taskTitle; existing.Subtasks = children; }
            });
            selectedId = id;
            Render();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"模板保存失败：{ex.Message}", "MoChi Todo");
            return false;
        }
    }

    private void Delete()
    {
        if (selectedId is not { } id) return;
        if (MessageBox.Show("删除这个模板？已有任务不会改变。", "确认删除",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { store.Change(items => items.RemoveAll(item => item.Id == id)); }
        catch (Exception ex) { MessageBox.Show($"模板删除失败：{ex.Message}", "MoChi Todo"); return; }
        selectedId = null; name.Clear(); title.Clear(); subtasks.Clear(); Render();
    }

    private void Render()
    {
        list.Items.Clear();
        foreach (var template in store.Templates) list.Items.Add(template);
        list.SelectedItem = store.Templates.FirstOrDefault(item => item.Id == selectedId);
        if (list.SelectedItem is null && store.Templates.Count > 0 && selectedId is null)
            list.SelectedIndex = 0;
    }

    private static TextBlock Label(string text) => new() { Text = text,
        Foreground = Paint("#725D80"), FontWeight = FontWeights.SemiBold };
    private static Border Card(UIElement child) => new() { Child = child,
        Background = Paint("#FFFFFF"), BorderBrush = Paint("#EEE3EF"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16) };
    private static Button Button(string text, string background, Brush foreground)
    {
        var button = new Button
        {
            Content = text, Height = 32, Padding = new Thickness(12, 0, 12, 0),
            BorderThickness = new Thickness(0), Background = Paint(background),
            Foreground = foreground, Cursor = Cursors.Hand
        };
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "Body";
        border.SetValue(Border.BackgroundProperty,
            new TemplateBindingExtension(System.Windows.Controls.Button.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.PaddingProperty,
            new TemplateBindingExtension(System.Windows.Controls.Button.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        var hover = new Trigger { Property = System.Windows.Controls.Button.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88, "Body"));
        template.Triggers.Add(hover);
        var pressed = new Trigger { Property = System.Windows.Controls.Button.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.72, "Body"));
        template.Triggers.Add(pressed);
        var focus = new Trigger { Property = System.Windows.Controls.Button.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Paint("#C77AA3"), "Body"));
        focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1), "Body"));
        template.Triggers.Add(focus);
        button.Template = template;
        return button;
    }
    private static SolidColorBrush Paint(string hex) =>
        ThemeManager.Brush(hex);
}
