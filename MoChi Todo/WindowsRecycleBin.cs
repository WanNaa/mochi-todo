using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MoChiTodo;

internal static class WindowsRecycleBin
{
    // Unused entries preserve the Windows SDK vtable order.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(); void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage(); void SetProgressDialog(); void SetProperties(); void SetOwnerWindow();
        void ApplyPropertiesToItem(); void ApplyPropertiesToItems(); void RenameItem(); void RenameItems();
        void MoveItem(); void MoveItems(); void CopyItem(); void CopyItems();
        void DeleteItem([MarshalAs(UnmanagedType.Interface)] IShellItem item, IntPtr progressSink);
        void DeleteItems(); void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    internal static void MoveFile(string path)
    {
        const uint recycleOnDelete = 0x00080000, earlyFailure = 0x00100000;
        const uint silent = 0x4, noConfirmation = 0x10, noErrorUi = 0x400, noConnectedElements = 0x2000;
        var clsid = new Guid("3AD05575-8857-4850-9277-11B85BDB8E09");
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true)!)!;
        try
        {
            operation.SetOperationFlags(recycleOnDelete | earlyFailure | silent | noConfirmation | noErrorUi | noConnectedElements);
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItem).GUID, out var item);
            try
            {
                operation.DeleteItem(item, IntPtr.Zero);
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out bool aborted);
                if (aborted) throw new IOException("回收站未完成文件操作");
            }
            finally { Marshal.FinalReleaseComObject(item); }
        }
        finally { Marshal.FinalReleaseComObject(operation); }
    }
}
