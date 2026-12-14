# 构建和发布 Windows 版

## 日常开发

- `main` 保存稳定版本和配套文档，`dev` 保存下一版的开发进度。正式版使用 `v主版本.次版本.修订号` 标签。
- 在仓库根目录运行 `dotnet build "MoChi Todo/MoChi Todo.csproj" -c Release`。提交前检查改动列表，避免把本机数据、测试工程或发行包放进仓库。
- 在独立目录中使用示例数据检查新增待办、改期、图片审阅与备份恢复。确认改动后再合并到 `main`。

## 本地打包

在装有 .NET 8 SDK 的 Windows x64 设备上使用 PowerShell 7。

```powershell
./scripts/package.ps1
```

默认在 `artifacts/` 生成 ZIP 和 SHA-256 文件。程序版本读取自项目文件。已有同名包时请用 `-OutputDirectory` 指定新目录。压缩包包含可执行文件、使用说明和第三方声明。运行端需要 .NET 8 Desktop Runtime 与 ASP.NET Core Runtime。

## 正式发布

1. 确认项目版本号，更新首页的下载链接和更新日志，在稳定分支上验证构建结果。
2. 在已验证的提交上创建并推送与项目版本对应的标签，例如 `v1.8.0`。旧标签和已发布的附件保持不变。
3. Windows 工作流会构建分支提交，合并请求只做构建检查。推送版本标签后会生成带校验文件的发行草稿。检查草稿中的变更说明和下载包后再发布。
