using System;
using System.Runtime.InteropServices;

namespace MoChiTodo;

internal sealed class QuickAddRegistration
{
    private readonly int baseId;
    public QuickAddRegistration(int firstId = 1945) { baseId = Id = firstId; }
    public int Id { get; private set; }
    public bool Active { get; private set; }
    private uint modifiers, code;

    public bool Set(IntPtr handle, bool enabled, uint nextModifiers, uint nextCode)
    {
        if (enabled && Active && modifiers == nextModifiers && code == nextCode) return true;
        int nextId = Id == baseId ? baseId + 1 : baseId;
        // Reserve the replacement first. A rejected shortcut leaves the working registration intact.
        if (enabled && !RegisterHotKey(handle, nextId, nextModifiers | 0x4000, nextCode)) return false;
        if (Active) UnregisterHotKey(handle, Id);
        (Active, Id, modifiers, code) = (enabled, nextId, nextModifiers, nextCode);
        return true;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint code);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
