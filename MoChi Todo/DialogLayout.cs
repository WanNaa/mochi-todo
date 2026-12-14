using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Forms;

namespace MoChiTodo;

internal static class DialogLayout
{
    internal static void LimitHeight(Window dialog)
    {
        dialog.MaxHeight = Math.Max(1, SystemParameters.WorkArea.Height - 24);
        dialog.SourceInitialized += (_, _) =>
        {
            if (dialog.Owner is not { } owner || PresentationSource.FromVisual(owner) is not HwndSource source) return;
            var area = Screen.FromHandle(source.Handle).WorkingArea;
            dialog.MaxHeight = Math.Max(1, area.Height / VisualTreeHelper.GetDpi(owner).DpiScaleY - 24);
        };
    }

    internal static void SetScrollableContent(Window dialog, UIElement content)
    {
        LimitHeight(dialog);
        dialog.Content = new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
    }
}
