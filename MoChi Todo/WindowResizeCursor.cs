using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace MoChiTodo;

internal sealed class WindowResizeCursor
{
    private const int WmSetCursor = 0x0020, WmSizing = 0x0214;
    private const int WmEnterSizeMove = 0x0231, WmExitSizeMove = 0x0232;
    private const int HtLeft = 10, WmszLeft = 1;
    private static readonly ConditionalWeakTable<HwndSource, WindowResizeCursor> Attached = new();
    private bool firstSizingMessage;
    private int visibilityIncrements;

    internal static void Register() =>
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window { ResizeMode: ResizeMode.CanResize or ResizeMode.CanResizeWithGrip } window &&
                    PresentationSource.FromVisual(window) is HwndSource source)
                    Attached.GetValue(source, static s => new WindowResizeCursor(s));
            }));

    private WindowResizeCursor(HwndSource source)
    {
        source.AddHook(ProcessMessage);
        source.Disposed += (_, _) => EndResize();
    }

    private IntPtr ProcessMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmEnterSizeMove) firstSizingMessage = true;
        else if (message == WmExitSizeMove) EndResize();
        else if (message == WmSetCursor && wParam == hwnd)
        {
            // HTLEFT..HTBOTTOMRIGHT have the same ordering as WMSZ_LEFT..WMSZ_BOTTOMRIGHT.
            int hit = (short)(lParam.ToInt64() & 0xffff);
            if (CursorForEdge(hit - HtLeft + WmszLeft) is { } cursor)
            {
                Forms.Cursor.Current = cursor;
                handled = true;
                return new IntPtr(1);
            }
        }
        else if (message == WmSizing && CursorForEdge((int)wParam) is { } sizingCursor)
        {
            Forms.Cursor.Current = sizingCursor;
            if (firstSizingMessage)
            {
                firstSizingMessage = false;
                // A text editor can enter the native resize loop with its pointer still hidden.
                // Only borrow visibility for the drag; balance every increment when the loop exits.
                int count = ShowCursor(true);
                if (count > 0) ShowCursor(false);
                else
                {
                    visibilityIncrements++;
                    while (count < 0)
                    {
                        count = ShowCursor(true);
                        visibilityIncrements++;
                    }
                }
            }
        }
        return IntPtr.Zero;
    }

    private static Forms.Cursor? CursorForEdge(int edge) => edge switch
    {
        1 or 2 => Forms.Cursors.SizeWE,
        3 or 6 => Forms.Cursors.SizeNS,
        4 or 8 => Forms.Cursors.SizeNWSE,
        5 or 7 => Forms.Cursors.SizeNESW,
        _ => null
    };

    private void EndResize()
    {
        firstSizingMessage = false;
        while (visibilityIncrements > 0)
        {
            ShowCursor(false);
            visibilityIncrements--;
        }
    }

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool show);
}
