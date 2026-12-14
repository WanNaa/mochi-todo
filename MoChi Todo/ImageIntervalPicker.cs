using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MoChiTodo;

internal static class ImageIntervalPicker
{
    internal static ComboBox Create(Window owner, ImagePlaylistStore store, string key)
    {
        var choices = new[] { 30, 60, 120, 240, 480 }.Select(minutes =>
            (minutes == 30 ? "30 分钟" : $"{minutes / 60} 小时", minutes)).ToArray();
        return CreatePreset(owner, "图片切换间隔", choices, "自定义…", value => $"{value} 分钟",
            () => store.GetIntervalMinutes(key), value => store.SetIntervalMinutes(key, value), current =>
            {
                string? value = NameDialog.Ask(owner, "自定义图片切换间隔", current.ToString(CultureInfo.InvariantCulture),
                    "切换间隔（分钟，请填写正整数）", maxLength: 0,
                    validate: text => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0);
                return value is null ? null : int.Parse(value, CultureInfo.InvariantCulture);
            });
    }

    internal static ComboBox CreatePreset(Window owner, string name, (string Label, int Value)[] presets,
        string customLabel, Func<int, string> format, Func<int> current, Action<int> save, Func<int, int?> edit)
    {
        var box = new ComboBox
        {
            MinWidth = 112, Height = 30, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(box, name);
        foreach (var (label, value) in presets)
            box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        var custom = new ComboBoxItem { Content = customLabel };
        box.Items.Add(custom);
        ComboBoxItem? savedCustom = null;
        void SelectSavedValue()
        {
            int value = current();
            var match = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value));
            if (match != savedCustom && savedCustom is not null)
            {
                box.Items.Remove(savedCustom);
                savedCustom = null;
            }
            if (match is null)
            {
                savedCustom = new ComboBoxItem { Content = format(value), Tag = value };
                box.Items.Insert(box.Items.IndexOf(custom), savedCustom);
                match = savedCustom;
            }
            box.SelectedItem = match;
        }
        SelectSavedValue();
        bool editing = false;
        box.SelectionChanged += (_, _) =>
        {
            if (editing || box.SelectedItem is not ComboBoxItem choice) return;
            editing = true;
            try
            {
                if (choice.Tag is int preset) save(preset);
                else
                {
                    box.IsDropDownOpen = false;
                    if (edit(current()) is { } value) save(value);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"{name}保存失败：{ex.Message}", "MoChi Todo");
            }
            finally
            {
                SelectSavedValue();
                editing = false;
            }
        };
        return box;
    }
}
