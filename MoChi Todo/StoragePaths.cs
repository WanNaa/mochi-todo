using System;
using System.IO;

namespace MoChiTodo;

public static class StoragePaths
{
    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "data");
}
