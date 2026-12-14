using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Data;

namespace MoChiTodo;

internal sealed record CalendarDaySummary(string Badge, string Description);

public sealed class CalendarDayAgenda : IMultiValueConverter, INotifyPropertyChanged
{
    public ILookup<DateOnly, TodoTask>? Days { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(ILookup<DateOnly, TodoTask> days)
    {
        Days = days;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Days)));
    }

    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values[0] is not DateTime date || values[1] is not ILookup<DateOnly, TodoTask> calendar) return null;
        var day = calendar[DateOnly.FromDateTime(date)];
        int count = day.Count();
        if (count == 0) return null;
        var titles = day.OrderByDescending(t => t.Priority).ThenBy(t => t.ReminderAt).Take(3).Select(t => t.Text);
        string description = $"{date:yyyy-MM-dd} · {count} 条待办\n" + string.Join("\n", titles);
        if (count > 3) description += $"\n另有 {count - 3} 条";
        return new CalendarDaySummary(count > 99 ? "99+" : count.ToString(culture), description);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
