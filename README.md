# MoChi Todo

MoChi Todo 是一款 Windows 待办应用，提供任务清单、计划与提醒、图片浏览和收藏。

当前版本是 **1.7.1**。[查看 Windows 下载](../../releases/latest) · [使用说明](MoChi%20Todo/使用说明.md)

## 运行

Windows x64 版使用 .NET 8 Desktop Runtime 与 ASP.NET Core Runtime。解压发行包后运行 `MoChi Todo.exe`。应用在程序旁的 `data/` 保存本机数据。

## 构建与测试

在 Windows 上使用 .NET 8 SDK。

```powershell
dotnet build "MoChi Todo/MoChi Todo.csproj" -c Release
dotnet run --project "MoChi Todo.Smoke/MoChi Todo.Smoke.csproj" -c Release
```

`MoChi Todo/` 是 WPF 应用源码，`MoChi Todo.Smoke/` 是应用功能测试。`licenses/` 收录随程序分发的第三方声明。
